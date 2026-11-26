using StackExchange.Redis;
using System.Text.Json;

namespace AppGroupCar.Services.Common.CacheServices
{
    public class CacheService : ICacheService
    {
        private readonly IConnectionMultiplexer _redis;
        private readonly ILogger<CacheService> _logger;
        private readonly JsonSerializerOptions _jsonOptions;

        public CacheService(IConnectionMultiplexer redis, ILogger<CacheService> logger)
        {
            _redis = redis;
            _logger = logger;
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };
        }

        public async Task<T?> GetAsync<T>(string key)
        {
            try
            {
                var db = _redis.GetDatabase();
                var value = await db.StringGetAsync(key);

                if (!value.HasValue || value.IsNullOrEmpty)
                {
                    return default;
                }

                if (typeof(T) == typeof(string))
                {
                    return (T)(object)value.ToString();
                }

                return JsonSerializer.Deserialize<T>(value.ToString(), _jsonOptions);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error on GetAsync for key: {Key}", key);
                return default;
            }
        }

        public async Task SetAsync<T>(string key, T value, TimeSpan? expiry = null)
        {
            if (value == null)
            {
                return;
            }

            try
            {
                var db = _redis.GetDatabase();
                string stringValue = value is string strValue
                    ? strValue
                    : JsonSerializer.Serialize(value, _jsonOptions);

                TimeSpan? finalExpiry = expiry.HasValue ? ApplyJitter(expiry.Value) : null;
                await db.StringSetAsync(key, stringValue, finalExpiry);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error on SetAsync for key: {Key}", key);
            }
        }

        public async Task RemoveAsync(string key)
        {
            try
            {
                var db = _redis.GetDatabase();
                await db.KeyDeleteAsync(key);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error on RemoveAsync for key: {Key}", key);
            }
        }

        public async Task<bool> ExistsAsync(string key)
        {
            try
            {
                var db = _redis.GetDatabase();
                return await db.KeyExistsAsync(key);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error on ExistsAsync for key: {Key}", key);
                return false;
            }
        }

        public async Task<T> GetOrSetAsync<T>(string key, Func<Task<T>> factory, TimeSpan? expiry = null)
        {
            try
            {
                var cached = await GetAsync<T>(key);
                if (cached != null && !EqualityComparer<T>.Default.Equals(cached, default))
                {
                    return cached;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error in GetOrSetAsync (Get phase) for key: {Key}", key);
            }

            var result = await factory();

            if (result != null)
            {
                try
                {
                    await SetAsync(key, result, expiry);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Redis error in GetOrSetAsync (Set phase) for key: {Key}", key);
                }
            }

            return result;
        }

        public async Task<long> GetVersionAsync(string versionKey)
        {
            try
            {
                var db = _redis.GetDatabase();
                var value = await db.StringGetAsync(versionKey);
                if (value.HasValue && long.TryParse(value.ToString(), out var version))
                {
                    return version;
                }

                await db.StringSetAsync(versionKey, 1, TimeSpan.FromHours(24), When.NotExists);
                return 1;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error on GetVersionAsync for key: {Key}", versionKey);
                return 1;
            }
        }

        public async Task<long> IncrementVersionAsync(string versionKey)
        {
            try
            {
                var db = _redis.GetDatabase();
                var newVersion = await db.StringIncrementAsync(versionKey);
                await db.KeyExpireAsync(versionKey, TimeSpan.FromHours(24));
                return newVersion;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis error on IncrementVersionAsync for key: {Key}", versionKey);
                return 1;
            }
        }

        private static TimeSpan ApplyJitter(TimeSpan expiry)
        {
            // Add random jitter of 5% - 15% to mitigate cache avalanche
            var jitterPercent = Random.Shared.NextDouble() * 0.10 + 0.05;
            var jitterMilliseconds = expiry.TotalMilliseconds * jitterPercent;
            return expiry + TimeSpan.FromMilliseconds(jitterMilliseconds);
        }
    }
}
