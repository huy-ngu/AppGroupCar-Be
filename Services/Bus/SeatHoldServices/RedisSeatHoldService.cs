using AppGroupCar.Exceptions;
using StackExchange.Redis;
using System.Text.Json;

namespace AppGroupCar.Services.Bus.SeatHoldServices
{
    public class RedisSeatHoldService : ISeatHoldService
    {
        private const int SeatHoldTtlSeconds = 900;      // 15 minutes
        private const int SessionTtlSeconds = 960;       // 16 minutes (+60s buffer for expiration worker)
        private const int PaymentLockTtlSeconds = 30;    // 30 seconds payment consumption lock
        private const int ExpiredBatchSize = 100;
        private const string ExpiryZSetKey = "bus:hold:expiry";
        private const string RedisUnavailableMessage = "Hệ thống giữ chỗ tạm thời gián đoạn, vui lòng thử lại sau.";

        /// <summary>
        /// Atomic multi-seat acquire + optional atomic release of the user's previous hold on the same showtime.
        /// KEYS[1] = userShowtimeKey
        /// KEYS[2] = newSessionKey
        /// KEYS[3] = userSetKey
        /// KEYS[4] = expiryZSetKey
        /// KEYS[5 .. 4 + N] = newSeatKeys[1..N]
        /// If expectedOldHoldId ~= '':
        ///   KEYS[4 + N + 1] = oldSessionKey
        ///   KEYS[4 + N + 2] = oldPayLockKey
        ///   KEYS[4 + N + 3 .. 4 + N + 2 + M] = oldSeatKeys[1..M]
        ///
        /// Return array:
        ///   { -1 }                 -> concurrent modification on userShowtimeKey, caller should retry
        ///   { -2 }                 -> previous hold is currently locked for payment
        ///   { 0, idx1, idx2, ... } -> conflict on 1-based indices into newSeatKeys (no changes written)
        ///   { 1, oldIdx1, ... }    -> succeeded; 1-based indices of old seats that were released
        /// </summary>
        private const string AcquireHoldLuaScript = @"
local userShowtimeKey = KEYS[1]
local newSessionKey = KEYS[2]
local userSetKey = KEYS[3]
local expiryZSetKey = KEYS[4]

local newHoldId = ARGV[1]
local newSessionJson = ARGV[2]
local seatTtl = tonumber(ARGV[3])
local sessionTtl = tonumber(ARGV[4])
local expireAtMs = tonumber(ARGV[5])
local newSeatCount = tonumber(ARGV[6])
local expectedOldHoldId = ARGV[7]
local oldSeatCount = tonumber(ARGV[8])

local currentUserHoldId = redis.call('GET', userShowtimeKey)
if not currentUserHoldId then
    currentUserHoldId = ''
end
if currentUserHoldId ~= expectedOldHoldId then
    return { -1 }
end

if expectedOldHoldId ~= '' then
    local oldPayLockKey = KEYS[4 + newSeatCount + 2]
    if redis.call('EXISTS', oldPayLockKey) == 1 then
        return { -2 }
    end
end

local conflicts = {}
for i = 1, newSeatCount do
    local seatKey = KEYS[4 + i]
    local holder = redis.call('GET', seatKey)
    if holder and holder ~= newHoldId and (expectedOldHoldId == '' or holder ~= expectedOldHoldId) then
        table.insert(conflicts, i)
    end
end

if #conflicts > 0 then
    local res = { 0 }
    for i = 1, #conflicts do
        table.insert(res, conflicts[i])
    end
    return res
end

local newSeatKeySet = {}
for i = 1, newSeatCount do
    newSeatKeySet[KEYS[4 + i]] = true
end

local releasedOldIndices = {}
if expectedOldHoldId ~= '' then
    local oldSessionKey = KEYS[4 + newSeatCount + 1]
    redis.call('DEL', oldSessionKey)
    redis.call('ZREM', expiryZSetKey, expectedOldHoldId)
    redis.call('SREM', userSetKey, expectedOldHoldId)

    for j = 1, oldSeatCount do
        local oldSeatKey = KEYS[4 + newSeatCount + 2 + j]
        local holder = redis.call('GET', oldSeatKey)
        if holder == expectedOldHoldId then
            if not newSeatKeySet[oldSeatKey] then
                redis.call('DEL', oldSeatKey)
                table.insert(releasedOldIndices, j)
            end
        end
    end
end

for i = 1, newSeatCount do
    local seatKey = KEYS[4 + i]
    redis.call('SET', seatKey, newHoldId, 'EX', seatTtl)
end

redis.call('SET', newSessionKey, newSessionJson, 'EX', sessionTtl)
redis.call('SET', userShowtimeKey, newHoldId, 'EX', seatTtl)
redis.call('SADD', userSetKey, newHoldId)
redis.call('EXPIRE', userSetKey, sessionTtl)
redis.call('ZADD', expiryZSetKey, expireAtMs, newHoldId)

local okRes = { 1 }
for k = 1, #releasedOldIndices do
    table.insert(okRes, releasedOldIndices[k])
end
return okRes
";

        /// <summary>
        /// Atomic release of a specific holdId.
        /// KEYS[1] = sessionKey
        /// KEYS[2] = expiryZSetKey
        /// KEYS[3] = userSetKey
        /// KEYS[4] = userShowtimeKey
        /// KEYS[5..N] = seatKeys
        /// ARGV[1] = holdId
        /// </summary>
        private const string ReleaseHoldLuaScript = @"
local sessionKey = KEYS[1]
local expiryKey = KEYS[2]
local userSetKey = KEYS[3]
local userShowtimeKey = KEYS[4]
local holdId = ARGV[1]

local existed = redis.call('DEL', sessionKey)
redis.call('ZREM', expiryKey, holdId)
redis.call('SREM', userSetKey, holdId)

if redis.call('GET', userShowtimeKey) == holdId then
    redis.call('DEL', userShowtimeKey)
end

for i = 5, #KEYS do
    if redis.call('GET', KEYS[i]) == holdId then
        redis.call('DEL', KEYS[i])
    end
end

return existed
";

        /// <summary>
        /// Atomic cleanup for an expired holdId after it has been ZREM-claimed from bus:hold:expiry.
        /// KEYS[1] = sessionKey
        /// KEYS[2] = userSetKey
        /// KEYS[3] = userShowtimeKey
        /// KEYS[4..N] = seatKeys
        /// ARGV[1] = holdId
        /// Returns 1-based indices of seats that are now unheld (either deleted for holdId or already TTL-expired).
        /// </summary>
        private const string ExpireHoldCleanupLuaScript = @"
local sessionKey = KEYS[1]
local userSetKey = KEYS[2]
local userShowtimeKey = KEYS[3]
local holdId = ARGV[1]

redis.call('DEL', sessionKey)
redis.call('SREM', userSetKey, holdId)

if redis.call('GET', userShowtimeKey) == holdId then
    redis.call('DEL', userShowtimeKey)
end

local releasedIndices = {}
for i = 4, #KEYS do
    local seatIdx = i - 3
    local cur = redis.call('GET', KEYS[i])
    if not cur then
        table.insert(releasedIndices, seatIdx)
    elseif cur == holdId then
        redis.call('DEL', KEYS[i])
        table.insert(releasedIndices, seatIdx)
    end
end

return releasedIndices
";

        private readonly IConnectionMultiplexer _redis;
        private readonly ILogger<RedisSeatHoldService> _logger;
        private readonly JsonSerializerOptions _jsonOptions;

        public RedisSeatHoldService(IConnectionMultiplexer redis, ILogger<RedisSeatHoldService> logger)
        {
            _redis = redis;
            _logger = logger;
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };
        }

        public async Task<AcquireSeatHoldResult> AcquireHoldAsync(SeatHoldSession newSession)
        {
            ArgumentNullException.ThrowIfNull(newSession);

            if (newSession.HoldId == Guid.Empty)
            {
                newSession.HoldId = Guid.NewGuid();
            }

            newSession.CreatedAtUtc = newSession.CreatedAtUtc == default
                ? DateTime.UtcNow
                : EnsureUtc(newSession.CreatedAtUtc);

            newSession.ExpireAtUtc = newSession.ExpireAtUtc == default
                ? newSession.CreatedAtUtc.AddSeconds(SeatHoldTtlSeconds)
                : EnsureUtc(newSession.ExpireAtUtc);

            // Deduplicate seats by normalized seat number while preserving original SeatNumber strings
            var uniqueSeats = new List<HeldSeatItem>();
            var seenNormSeats = new HashSet<string>(StringComparer.Ordinal);
            foreach (var seat in newSession.Seats)
            {
                var norm = NormalizeSeat(seat.SeatNumber);
                if (!string.IsNullOrEmpty(norm) && seenNormSeats.Add(norm))
                {
                    uniqueSeats.Add(seat);
                }
            }
            newSession.Seats = uniqueSeats;

            if (uniqueSeats.Count == 0)
            {
                return new AcquireSeatHoldResult { Succeeded = false };
            }

            try
            {
                var db = GetConnectedDatabaseOrThrow();
                var userShowtimeKey = UserShowtimeKey(newSession.UserId, newSession.ShowtimeId);
                var newSessionKey = SessionKey(newSession.HoldId);
                var userSetKey = UserSetKey(newSession.UserId);
                var newHoldIdStr = newSession.HoldId.ToString();
                var newSessionJson = JsonSerializer.Serialize(newSession, _jsonOptions);
                var expireAtUnixMs = new DateTimeOffset(newSession.ExpireAtUtc).ToUnixTimeMilliseconds();

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    var existingHoldVal = await db.StringGetAsync(userShowtimeKey);
                    string expectedOldHoldId = string.Empty;
                    var oldSeats = new List<HeldSeatItem>();

                    if (existingHoldVal.HasValue && !existingHoldVal.IsNullOrEmpty)
                    {
                        var candidateOldId = existingHoldVal.ToString();
                        if (!string.Equals(candidateOldId, newHoldIdStr, StringComparison.OrdinalIgnoreCase))
                        {
                            expectedOldHoldId = candidateOldId;
                            var oldSessionVal = await db.StringGetAsync(SessionKey(expectedOldHoldId));
                            if (oldSessionVal.HasValue && !oldSessionVal.IsNullOrEmpty)
                            {
                                var oldSession = JsonSerializer.Deserialize<SeatHoldSession>(oldSessionVal.ToString(), _jsonOptions);
                                if (oldSession?.Seats != null)
                                {
                                    var seenOld = new HashSet<string>(StringComparer.Ordinal);
                                    foreach (var oldSeat in oldSession.Seats)
                                    {
                                        var normOld = NormalizeSeat(oldSeat.SeatNumber);
                                        if (!string.IsNullOrEmpty(normOld) && seenOld.Add(normOld))
                                        {
                                            oldSeats.Add(oldSeat);
                                        }
                                    }
                                }
                            }
                        }
                    }

                    bool hasOldHold = !string.IsNullOrEmpty(expectedOldHoldId);
                    int keyCount = 4 + uniqueSeats.Count + (hasOldHold ? 2 + oldSeats.Count : 0);
                    var keys = new RedisKey[keyCount];
                    keys[0] = userShowtimeKey;
                    keys[1] = newSessionKey;
                    keys[2] = userSetKey;
                    keys[3] = ExpiryZSetKey;

                    for (int i = 0; i < uniqueSeats.Count; i++)
                    {
                        keys[4 + i] = SeatKey(newSession.ShowtimeId, NormalizeSeat(uniqueSeats[i].SeatNumber));
                    }

                    if (hasOldHold)
                    {
                        int offset = 4 + uniqueSeats.Count;
                        keys[offset] = SessionKey(expectedOldHoldId);
                        keys[offset + 1] = PayLockKey(expectedOldHoldId);
                        for (int j = 0; j < oldSeats.Count; j++)
                        {
                            keys[offset + 2 + j] = SeatKey(newSession.ShowtimeId, NormalizeSeat(oldSeats[j].SeatNumber));
                        }
                    }

                    var argv = new RedisValue[]
                    {
                        newHoldIdStr,
                        newSessionJson,
                        SeatHoldTtlSeconds,
                        SessionTtlSeconds,
                        expireAtUnixMs,
                        uniqueSeats.Count,
                        expectedOldHoldId,
                        oldSeats.Count
                    };

                    var luaResult = await db.ScriptEvaluateAsync(AcquireHoldLuaScript, keys, argv);
                    var resultArray = (RedisResult[]?)luaResult;
                    if (resultArray == null || resultArray.Length == 0)
                    {
                        throw new AppException(503, RedisUnavailableMessage);
                    }

                    int statusCode = (int)resultArray[0];

                    if (statusCode == -1)
                    {
                        // Concurrent user_showtime update; retry reading current user_showtime
                        continue;
                    }

                    if (statusCode == -2)
                    {
                        throw new AppException(409, "Phiên giữ chỗ hiện tại đang được xử lý thanh toán, vui lòng đợi.");
                    }

                    if (statusCode == 0)
                    {
                        var conflicts = new List<string>(resultArray.Length - 1);
                        for (int k = 1; k < resultArray.Length; k++)
                        {
                            int conflictSeatIdx = (int)resultArray[k] - 1;
                            if (conflictSeatIdx >= 0 && conflictSeatIdx < uniqueSeats.Count)
                            {
                                conflicts.Add(uniqueSeats[conflictSeatIdx].SeatNumber);
                            }
                        }

                        return new AcquireSeatHoldResult
                        {
                            Succeeded = false,
                            ConflictingSeats = conflicts
                        };
                    }

                    // statusCode == 1 -> succeeded
                    var releasedPreviousSeats = new List<string>(resultArray.Length - 1);
                    for (int k = 1; k < resultArray.Length; k++)
                    {
                        int releasedOldIdx = (int)resultArray[k] - 1;
                        if (releasedOldIdx >= 0 && releasedOldIdx < oldSeats.Count)
                        {
                            releasedPreviousSeats.Add(oldSeats[releasedOldIdx].SeatNumber);
                        }
                    }

                    return new AcquireSeatHoldResult
                    {
                        Succeeded = true,
                        ReleasedPreviousSeats = releasedPreviousSeats,
                        Session = newSession
                    };
                }

                throw new AppException(409, "Yêu cầu giữ chỗ đang được xử lý đồng thời, vui lòng thử lại.");
            }
            catch (AppException)
            {
                throw;
            }
            catch (RedisException ex)
            {
                _logger.LogError(ex, "Redis error in AcquireHoldAsync for showtime {ShowtimeId}, user {UserId}", newSession.ShowtimeId, newSession.UserId);
                throw new AppException(503, RedisUnavailableMessage);
            }
        }

        public async Task<SeatHoldSession?> GetActiveHoldAsync(Guid holdId)
        {
            try
            {
                var db = GetConnectedDatabaseOrThrow();
                var value = await db.StringGetAsync(SessionKey(holdId));
                if (!value.HasValue || value.IsNullOrEmpty)
                {
                    return null;
                }

                var session = JsonSerializer.Deserialize<SeatHoldSession>(value.ToString(), _jsonOptions);
                if (session == null)
                {
                    return null;
                }

                session.CreatedAtUtc = EnsureUtc(session.CreatedAtUtc);
                session.ExpireAtUtc = EnsureUtc(session.ExpireAtUtc);

                if (session.ExpireAtUtc <= DateTime.UtcNow)
                {
                    return null;
                }

                return session;
            }
            catch (AppException)
            {
                throw;
            }
            catch (RedisException ex)
            {
                _logger.LogError(ex, "Redis error in GetActiveHoldAsync for holdId {HoldId}", holdId);
                throw new AppException(503, RedisUnavailableMessage);
            }
        }

        public async Task<List<SeatHoldSession>> GetActiveHoldsByUserAsync(Guid userId)
        {
            try
            {
                if (!_redis.IsConnected)
                {
                    _logger.LogWarning("Redis is disconnected in GetActiveHoldsByUserAsync for user {UserId}; returning empty list.", userId);
                    return new List<SeatHoldSession>();
                }

                var db = _redis.GetDatabase();
                var userSetKey = UserSetKey(userId);
                var members = await db.SetMembersAsync(userSetKey);
                if (members.Length == 0)
                {
                    return new List<SeatHoldSession>();
                }

                var sessionKeys = new RedisKey[members.Length];
                for (int i = 0; i < members.Length; i++)
                {
                    sessionKeys[i] = SessionKey(members[i].ToString());
                }

                var sessionValues = await db.StringGetAsync(sessionKeys);
                var nowUtc = DateTime.UtcNow;
                var activeSessions = new List<SeatHoldSession>();
                var staleMembers = new List<RedisValue>();

                for (int i = 0; i < members.Length; i++)
                {
                    var val = sessionValues[i];
                    if (!val.HasValue || val.IsNullOrEmpty)
                    {
                        staleMembers.Add(members[i]);
                        continue;
                    }

                    var session = JsonSerializer.Deserialize<SeatHoldSession>(val.ToString(), _jsonOptions);
                    if (session == null)
                    {
                        staleMembers.Add(members[i]);
                        continue;
                    }

                    session.CreatedAtUtc = EnsureUtc(session.CreatedAtUtc);
                    session.ExpireAtUtc = EnsureUtc(session.ExpireAtUtc);

                    if (session.ExpireAtUtc <= nowUtc)
                    {
                        staleMembers.Add(members[i]);
                        continue;
                    }

                    activeSessions.Add(session);
                }

                if (staleMembers.Count > 0)
                {
                    await db.SetRemoveAsync(userSetKey, staleMembers.ToArray());
                }

                return activeSessions
                    .OrderByDescending(s => s.CreatedAtUtc)
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error in GetActiveHoldsByUserAsync for user {UserId}; returning empty list.", userId);
                return new List<SeatHoldSession>();
            }
        }

        public async Task<HashSet<string>> GetHeldSeatNumbersAsync(Guid showtimeId, IEnumerable<string> seatNumbers)
        {
            var heldSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (seatNumbers == null)
            {
                return heldSet;
            }

            var normalizedSeats = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rawSeat in seatNumbers)
            {
                var norm = NormalizeSeat(rawSeat);
                if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                {
                    normalizedSeats.Add(norm);
                }
            }

            if (normalizedSeats.Count == 0)
            {
                return heldSet;
            }

            try
            {
                if (!_redis.IsConnected)
                {
                    _logger.LogWarning("Redis is disconnected in GetHeldSeatNumbersAsync for showtime {ShowtimeId}; returning empty set.", showtimeId);
                    return heldSet;
                }

                var db = _redis.GetDatabase();
                var keys = new RedisKey[normalizedSeats.Count];
                for (int i = 0; i < normalizedSeats.Count; i++)
                {
                    keys[i] = SeatKey(showtimeId, normalizedSeats[i]);
                }

                var values = await db.StringGetAsync(keys);
                for (int i = 0; i < values.Length; i++)
                {
                    if (values[i].HasValue && !values[i].IsNullOrEmpty)
                    {
                        heldSet.Add(normalizedSeats[i]);
                    }
                }

                return heldSet;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error in GetHeldSeatNumbersAsync for showtime {ShowtimeId}; returning empty set.", showtimeId);
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        public async Task<SeatHoldSession?> ReleaseHoldAsync(Guid holdId)
        {
            try
            {
                var db = GetConnectedDatabaseOrThrow();
                var holdIdStr = holdId.ToString();
                var sessionKey = SessionKey(holdIdStr);

                var sessionVal = await db.StringGetAsync(sessionKey);
                if (!sessionVal.HasValue || sessionVal.IsNullOrEmpty)
                {
                    await db.SortedSetRemoveAsync(ExpiryZSetKey, holdIdStr);
                    return null;
                }

                var session = JsonSerializer.Deserialize<SeatHoldSession>(sessionVal.ToString(), _jsonOptions);
                if (session == null)
                {
                    await db.KeyDeleteAsync(sessionKey);
                    await db.SortedSetRemoveAsync(ExpiryZSetKey, holdIdStr);
                    return null;
                }

                session.CreatedAtUtc = EnsureUtc(session.CreatedAtUtc);
                session.ExpireAtUtc = EnsureUtc(session.ExpireAtUtc);

                var seatKeys = session.Seats
                    .Select(s => NormalizeSeat(s.SeatNumber))
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Distinct(StringComparer.Ordinal)
                    .Select(n => (RedisKey)SeatKey(session.ShowtimeId, n))
                    .ToList();

                var keys = new RedisKey[4 + seatKeys.Count];
                keys[0] = sessionKey;
                keys[1] = ExpiryZSetKey;
                keys[2] = UserSetKey(session.UserId);
                keys[3] = UserShowtimeKey(session.UserId, session.ShowtimeId);
                for (int i = 0; i < seatKeys.Count; i++)
                {
                    keys[4 + i] = seatKeys[i];
                }

                var deleted = await db.ScriptEvaluateAsync(ReleaseHoldLuaScript, keys, new RedisValue[] { holdIdStr });
                return (int)deleted > 0 ? session : null;
            }
            catch (AppException)
            {
                throw;
            }
            catch (RedisException ex)
            {
                _logger.LogError(ex, "Redis error in ReleaseHoldAsync for holdId {HoldId}", holdId);
                throw new AppException(503, RedisUnavailableMessage);
            }
        }

        public async Task<bool> TryLockForPaymentAsync(Guid holdId)
        {
            try
            {
                var db = GetConnectedDatabaseOrThrow();
                return await db.StringSetAsync(
                    PayLockKey(holdId),
                    "1",
                    TimeSpan.FromSeconds(PaymentLockTtlSeconds),
                    When.NotExists);
            }
            catch (AppException)
            {
                throw;
            }
            catch (RedisException ex)
            {
                _logger.LogError(ex, "Redis error in TryLockForPaymentAsync for holdId {HoldId}", holdId);
                throw new AppException(503, RedisUnavailableMessage);
            }
        }

        public async Task UnlockPaymentAsync(Guid holdId)
        {
            try
            {
                if (!_redis.IsConnected)
                {
                    _logger.LogWarning("Redis is disconnected in UnlockPaymentAsync for holdId {HoldId}; lock will expire via TTL.", holdId);
                    return;
                }

                var db = _redis.GetDatabase();
                await db.KeyDeleteAsync(PayLockKey(holdId));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to unlock payment lock for holdId {HoldId}; lock will expire via TTL.", holdId);
            }
        }

        public async Task<List<(Guid ShowtimeId, List<string> ReleasedSeats)>> ProcessExpiredHoldsAsync()
        {
            var releasedByShowtime = new Dictionary<Guid, List<string>>();
            var releasedSeenByShowtime = new Dictionary<Guid, HashSet<string>>();

            try
            {
                if (!_redis.IsConnected)
                {
                    _logger.LogWarning("Redis is disconnected in ProcessExpiredHoldsAsync; skipping tick.");
                    return new List<(Guid ShowtimeId, List<string> ReleasedSeats)>();
                }

                var db = _redis.GetDatabase();
                var nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                var expiredMembers = await db.SortedSetRangeByScoreAsync(
                    ExpiryZSetKey,
                    double.NegativeInfinity,
                    nowUnixMs,
                    Exclude.None,
                    Order.Ascending,
                    0,
                    ExpiredBatchSize);

                if (expiredMembers.Length == 0)
                {
                    return new List<(Guid ShowtimeId, List<string> ReleasedSeats)>();
                }

                foreach (var member in expiredMembers)
                {
                    var holdIdStr = member.ToString();
                    if (!Guid.TryParse(holdIdStr, out var holdId))
                    {
                        await db.SortedSetRemoveAsync(ExpiryZSetKey, member);
                        continue;
                    }

                    // If payment is actively committing right now, wait for ConfirmPaymentAsync or 30s lock TTL
                    if (await db.KeyExistsAsync(PayLockKey(holdId)))
                    {
                        continue;
                    }

                    // Atomically claim expiration handling across instances
                    bool claimed = await db.SortedSetRemoveAsync(ExpiryZSetKey, member);
                    if (!claimed)
                    {
                        continue;
                    }

                    var sessionKey = SessionKey(holdIdStr);
                    var sessionVal = await db.StringGetAsync(sessionKey);
                    if (!sessionVal.HasValue || sessionVal.IsNullOrEmpty)
                    {
                        continue;
                    }

                    var session = JsonSerializer.Deserialize<SeatHoldSession>(sessionVal.ToString(), _jsonOptions);
                    if (session == null)
                    {
                        await db.KeyDeleteAsync(sessionKey);
                        continue;
                    }

                    var seatItems = new List<HeldSeatItem>();
                    var seenNorm = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var seat in session.Seats)
                    {
                        var norm = NormalizeSeat(seat.SeatNumber);
                        if (!string.IsNullOrEmpty(norm) && seenNorm.Add(norm))
                        {
                            seatItems.Add(seat);
                        }
                    }

                    var keys = new RedisKey[3 + seatItems.Count];
                    keys[0] = sessionKey;
                    keys[1] = UserSetKey(session.UserId);
                    keys[2] = UserShowtimeKey(session.UserId, session.ShowtimeId);
                    for (int i = 0; i < seatItems.Count; i++)
                    {
                        keys[3 + i] = SeatKey(session.ShowtimeId, NormalizeSeat(seatItems[i].SeatNumber));
                    }

                    var luaRes = await db.ScriptEvaluateAsync(ExpireHoldCleanupLuaScript, keys, new RedisValue[] { holdIdStr });
                    if (luaRes.IsNull)
                    {
                        continue;
                    }

                    var idxArray = (RedisResult[]?)luaRes;
                    if (idxArray == null || idxArray.Length == 0)
                    {
                        continue;
                    }

                    if (!releasedByShowtime.TryGetValue(session.ShowtimeId, out var seatList))
                    {
                        seatList = new List<string>();
                        releasedByShowtime[session.ShowtimeId] = seatList;
                        releasedSeenByShowtime[session.ShowtimeId] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    }

                    var seenForShowtime = releasedSeenByShowtime[session.ShowtimeId];
                    foreach (var idxResult in idxArray)
                    {
                        int idx = (int)idxResult - 1;
                        if (idx >= 0 && idx < seatItems.Count)
                        {
                            var seatNo = seatItems[idx].SeatNumber;
                            if (seenForShowtime.Add(seatNo))
                            {
                                seatList.Add(seatNo);
                            }
                        }
                    }
                }

                return releasedByShowtime
                    .Where(kvp => kvp.Value.Count > 0)
                    .Select(kvp => (kvp.Key, kvp.Value))
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error in ProcessExpiredHoldsAsync; skipping tick.");
                return new List<(Guid ShowtimeId, List<string> ReleasedSeats)>();
            }
        }

        private IDatabase GetConnectedDatabaseOrThrow()
        {
            if (!_redis.IsConnected)
            {
                _logger.LogError("Redis connection is unavailable during critical seat hold operation.");
                throw new AppException(503, RedisUnavailableMessage);
            }

            return _redis.GetDatabase();
        }

        private static string NormalizeSeat(string? seatNumber) =>
            (seatNumber ?? string.Empty).Trim().ToUpperInvariant();

        private static string SeatKey(Guid showtimeId, string normalizedSeatNumber) =>
            $"bus:hold:seat:{showtimeId}:{normalizedSeatNumber}";

        private static string SessionKey(Guid holdId) =>
            $"bus:hold:session:{holdId}";

        private static string SessionKey(string holdId) =>
            $"bus:hold:session:{holdId}";

        private static string UserShowtimeKey(Guid userId, Guid showtimeId) =>
            $"bus:hold:user_showtime:{userId}:{showtimeId}";

        private static string UserSetKey(Guid userId) =>
            $"bus:hold:user:{userId}";

        private static string PayLockKey(Guid holdId) =>
            $"bus:hold:paylock:{holdId}";

        private static string PayLockKey(string holdId) =>
            $"bus:hold:paylock:{holdId}";

        private static DateTime EnsureUtc(DateTime dt) => dt.Kind switch
        {
            DateTimeKind.Utc => dt,
            DateTimeKind.Local => dt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
        };
    }
}
