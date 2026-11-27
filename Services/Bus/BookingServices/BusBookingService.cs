using AppGroupCar.Data;
using AppGroupCar.DTO.RequestDTO.Bus.BookingRequest;
using AppGroupCar.DTO.ResponseDTO.Bus.BookingResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.RouteResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.SeatResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.ShowtimeResponse;
using AppGroupCar.Entities;
using AppGroupCar.Entities.Bus;
using AppGroupCar.Entities.Wallet;
using AppGroupCar.Exceptions;
using AppGroupCar.Hubs;
using AppGroupCar.Services.Bus.SeatHoldServices;
using AppGroupCar.Services.Common.CacheServices;
using AppGroupCar.Services.Wallet;
using AutoMapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AppGroupCar.Services.Bus.BookingServices
{
    public class BusBookingService : IBusBookingService
    {
        private readonly ApplicationDbContext _context;
        private readonly IMapper _mapper;
        private readonly IHubContext<SeatHub> _seatHub;
        private readonly ILogger<BusBookingService> _logger;
        private readonly ISeatHoldService _seatHoldService;
        private readonly IEscrowService _escrowService;
        private readonly ICacheService? _cacheService;

        public BusBookingService(
            ApplicationDbContext context,
            IMapper mapper,
            IHubContext<SeatHub> seatHub,
            ILogger<BusBookingService> logger,
            ISeatHoldService seatHoldService,
            IEscrowService escrowService,
            ICacheService? cacheService = null)
        {
            _context = context;
            _mapper = mapper;
            _seatHub = seatHub;
            _logger = logger;
            _seatHoldService = seatHoldService;
            _escrowService = escrowService;
            _cacheService = cacheService;
        }

        public async Task<BusBookingResponseDto> CreateAsync(Guid userId, CreateBusBookingRequest dto)
        {
            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            if (dto == null)
                throw new AppException(400, "Invalid booking request");

            if (dto.PickupLocationId == Guid.Empty || dto.DropoffLocationId == Guid.Empty)
                throw new AppException(400, "Invalid pickup or dropoff location");

            if (dto.PickupLocationId == dto.DropoffLocationId)
                throw new AppException(400, "Pickup and dropoff locations must be different");

            var seatNumbers = NormalizeSeatNumbers(dto.SeatNumbers);

            if (seatNumbers.Count > 6)
                throw new AppException(400, "Chỉ được giữ tối đa 6 ghế mỗi lần");

            if (!Enum.IsDefined(typeof(BusBookingStatus), dto.Status) ||
                dto.Status == BusBookingStatus.Cancelled ||
                dto.Status == BusBookingStatus.Expired)
            {
                throw new AppException(400, "Invalid booking status");
            }

            var showtime = await LoadShowtimeWithRouteAsync(dto.ShowtimeId);

            if (showtime == null)
                throw new AppException(404, "Showtime not found");

            if (showtime.Status is BusShowtimeStatus.Cancelled or BusShowtimeStatus.Hidden or BusShowtimeStatus.complete)
                throw new AppException(400, "Chuyến xe không khả dụng để đặt vé");

            var routePoints = showtime.Route?.RoutePoints
                .Where(x => x.DeleteAt == null)
                .OrderBy(x => x.Sequence)
                .ToList();

            if (routePoints == null || routePoints.Count == 0)
                throw new AppException(400, "Showtime route is not available");

            var pickupPoint = routePoints.FirstOrDefault(x => x.LocationId == dto.PickupLocationId)
                ?? throw new AppException(400, "Pickup location is not on the route");

            var dropoffPoint = routePoints.FirstOrDefault(x => x.LocationId == dto.DropoffLocationId)
                ?? throw new AppException(400, "Dropoff location is not on the route");

            if (pickupPoint.Sequence >= dropoffPoint.Sequence)
                throw new AppException(400, "Pickup location must be before dropoff location");

            if (pickupPoint.StopType is not (RouteStopType.Start or RouteStopType.Pickup))
                throw new AppException(400, "Pickup location is not allowed for this route point");

            if (dropoffPoint.StopType is not (RouteStopType.Dropoff or RouteStopType.End))
                throw new AppException(400, "Dropoff location is not allowed for this route point");

            var upperSeatNumbers = seatNumbers.Select(s => s.ToUpperInvariant()).ToList();

            var seats = await _context.Seats
                .AsNoTracking()
                .Where(x => x.ShowtimeId == dto.ShowtimeId
                    && upperSeatNumbers.Contains(x.SeatNumber.ToUpper())
                    && x.DeleteAt == null)
                .OrderBy(x => x.SeatNumber)
                .ToListAsync();

            if (seats.Count != seatNumbers.Count)
                throw new AppException(404, "Some seats not found");

            var notAvailable = seats
                .Where(x => x.Status != SeatStatus.Available)
                .Select(x => x.SeatNumber)
                .ToList();

            if (notAvailable.Count > 0)
                throw new AppException(409, "Một hoặc nhiều ghế đã được đặt hoặc khóa", notAvailable);

            var now = DateTime.UtcNow;
            var session = new SeatHoldSession
            {
                HoldId = Guid.NewGuid(),
                ShowtimeId = dto.ShowtimeId,
                UserId = userId,
                PickupLocationId = dto.PickupLocationId,
                DropoffLocationId = dto.DropoffLocationId,
                TotalPrice = showtime.Price * seats.Count,
                CreatedAtUtc = now,
                ExpireAtUtc = now.AddMinutes(15),
                Seats = seats.Select(seat => new HeldSeatItem
                {
                    SeatId = seat.SeatId,
                    SeatNumber = seat.SeatNumber,
                    TicketCode = GenerateTicketCode()
                }).ToList()
            };

            var acquireResult = await _seatHoldService.AcquireHoldAsync(session);

            if (!acquireResult.Succeeded)
                throw new AppException(409, "Một hoặc nhiều ghế đã được người khác giữ chỗ", acquireResult.ConflictingSeats);

            if (acquireResult.ReleasedPreviousSeats != null && acquireResult.ReleasedPreviousSeats.Count > 0)
            {
                await BroadcastSeatStatusAsync(dto.ShowtimeId, acquireResult.ReleasedPreviousSeats, "Available");
            }

            var heldSeatNumbers = session.Seats.Select(s => s.SeatNumber).ToList();
            await BroadcastSeatStatusAsync(dto.ShowtimeId, heldSeatNumbers, "Holding");

            var effectiveSession = acquireResult.Session ?? session;
            return MapHoldSessionToResponseDto(effectiveSession, showtime, BusBookingStatus.Holding);
        }

        public async Task<List<BusBookingResponseDto>> GetMyBookingsAsync(Guid userId)
        {
            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            var activeHolds = await _seatHoldService.GetActiveHoldsByUserAsync(userId);

            var dbBookings = await _context.BusBookings
                .AsNoTracking()
                .Where(x => x.UserId == userId && x.DeleteAt == null && x.Status != BusBookingStatus.Holding)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                .OrderByDescending(x => x.CreatedAt)
                .ToListAsync();

            var dbBookingIds = dbBookings.Select(b => b.Id).ToHashSet();
            var now = DateTime.UtcNow;

            var validHolds = (activeHolds ?? new List<SeatHoldSession>())
                .Where(h => h.ExpireAtUtc > now && !dbBookingIds.Contains(h.HoldId))
                .OrderByDescending(h => h.CreatedAtUtc)
                .ToList();

            var result = new List<BusBookingResponseDto>();

            if (validHolds.Count > 0)
            {
                var heldShowtimeIds = validHolds.Select(h => h.ShowtimeId).Distinct().ToList();
                var showtimesById = await _context.BusShowtimes
                    .AsNoTracking()
                    .Where(s => heldShowtimeIds.Contains(s.Id) && s.DeleteAt == null)
                    .Include(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                    .ToDictionaryAsync(s => s.Id);

                foreach (var hold in validHolds)
                {
                    if (showtimesById.TryGetValue(hold.ShowtimeId, out var showtime))
                    {
                        result.Add(MapHoldSessionToResponseDto(hold, showtime, BusBookingStatus.Holding));
                    }
                }
            }

            result.AddRange(_mapper.Map<List<BusBookingResponseDto>>(dbBookings));
            return result;
        }

        public async Task<BusBookingResponseDto> GetByIdAsync(Guid bookingId, Guid userId)
        {
            if (bookingId == Guid.Empty)
                throw new AppException(400, "Invalid booking id");

            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            SeatHoldSession? holdSession = null;
            AppException? redisUnavailableEx = null;

            try
            {
                holdSession = await _seatHoldService.GetActiveHoldAsync(bookingId);
            }
            catch (AppException ex) when (ex.StatusCode == 503)
            {
                redisUnavailableEx = ex;
                _logger.LogWarning(ex, "Redis unavailable while reading booking {BookingId}, falling back to database.", bookingId);
            }

            if (holdSession != null)
            {
                if (holdSession.UserId != userId)
                    throw new AppException(404, "Booking not found");

                var showtime = await LoadShowtimeWithRouteAsync(holdSession.ShowtimeId);
                if (showtime == null)
                    throw new AppException(404, "Showtime not found");

                return MapHoldSessionToResponseDto(holdSession, showtime, BusBookingStatus.Holding);
            }

            var booking = await _context.BusBookings
                .AsNoTracking()
                .Where(x => x.Id == bookingId && x.UserId == userId && x.DeleteAt == null)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                .FirstOrDefaultAsync();

            if (booking == null)
            {
                if (redisUnavailableEx != null)
                    throw redisUnavailableEx;

                throw new AppException(404, "Booking not found");
            }

            return _mapper.Map<BusBookingResponseDto>(booking);
        }

        public async Task<BusBookingDetailResponseDto> GetDetailAsync(Guid bookingId, Guid userId)
        {
            if (bookingId == Guid.Empty)
                throw new AppException(400, "Invalid booking id");

            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            SeatHoldSession? holdSession = null;
            AppException? redisUnavailableEx = null;

            try
            {
                holdSession = await _seatHoldService.GetActiveHoldAsync(bookingId);
            }
            catch (AppException ex) when (ex.StatusCode == 503)
            {
                redisUnavailableEx = ex;
                _logger.LogWarning(ex, "Redis unavailable while reading booking detail {BookingId}, falling back to database.", bookingId);
            }

            if (holdSession != null)
            {
                if (holdSession.UserId != userId)
                    throw new AppException(404, "Booking not found");

                var heldShowtime = await _context.BusShowtimes
                    .AsNoTracking()
                    .Where(s => s.Id == holdSession.ShowtimeId && s.DeleteAt == null)
                    .Include(s => s.Company)
                    .Include(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                    .Include(s => s.CompanyVehicle)
                        .ThenInclude(v => v.VehicleSeatLayout)
                    .Include(s => s.CompanyDriver)
                        .ThenInclude(d => d.User)
                    .Include(s => s.Seats)
                    .FirstOrDefaultAsync();

                if (heldShowtime == null)
                    throw new AppException(404, "Showtime not found");

                return new BusBookingDetailResponseDto
                {
                    BookingId = holdSession.HoldId,
                    ShowtimeId = holdSession.ShowtimeId,
                    UserId = holdSession.UserId,
                    PickupLocationId = holdSession.PickupLocationId,
                    DropoffLocationId = holdSession.DropoffLocationId,
                    TotalPrice = holdSession.TotalPrice,
                    Status = BusBookingStatus.Holding,
                    ExpireAt = holdSession.ExpireAtUtc,
                    DepartureDate = heldShowtime.DepartureDate,
                    DepartureTime = heldShowtime.DepartureTime,
                    SeatCount = holdSession.Seats.Count,
                    StartPoint = MapRoutePoint(heldShowtime.Route, RouteStopType.Start),
                    EndPoint = MapRoutePoint(heldShowtime.Route, RouteStopType.End),
                    Seats = holdSession.Seats.Select(s => new BusBookingSeatResponseDto
                    {
                        SeatId = s.SeatId,
                        SeatNumber = s.SeatNumber,
                        TicketCode = s.TicketCode,
                        IsCheckedIn = false,
                        CheckedInAt = null
                    }).ToList(),
                    Showtime = BuildShowtimeDetailDto(heldShowtime)
                };
            }

            var booking = await _context.BusBookings
                .AsNoTracking()
                .Where(x => x.Id == bookingId && x.UserId == userId && x.DeleteAt == null)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Company)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.CompanyVehicle)
                        .ThenInclude(v => v.VehicleSeatLayout)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.CompanyDriver)
                        .ThenInclude(d => d.User)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Seats)
                .FirstOrDefaultAsync();

            if (booking == null)
            {
                if (redisUnavailableEx != null)
                    throw redisUnavailableEx;

                throw new AppException(404, "Booking not found");
            }

            var showtime = booking.Showtime;

            return new BusBookingDetailResponseDto
            {
                BookingId = booking.Id,
                ShowtimeId = booking.ShowtimeId,
                UserId = booking.UserId,
                PickupLocationId = booking.PickupLocationId,
                DropoffLocationId = booking.DropoffLocationId,
                TotalPrice = booking.TotalPrice,
                Status = booking.Status,
                ExpireAt = booking.ExpireAt,
                DepartureDate = showtime.DepartureDate,
                DepartureTime = showtime.DepartureTime,
                SeatCount = booking.Seats.Count,
                StartPoint = MapRoutePoint(showtime.Route, RouteStopType.Start),
                EndPoint = MapRoutePoint(showtime.Route, RouteStopType.End),
                Seats = _mapper.Map<List<BusBookingSeatResponseDto>>(booking.Seats),
                Showtime = BuildShowtimeDetailDto(showtime)
            };
        }

        public async Task<BusBookingResponseDto> CancelBookingAsync(Guid bookingId, Guid userId)
        {
            if (bookingId == Guid.Empty)
                throw new AppException(400, "Invalid booking id");

            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            SeatHoldSession? holdSession = null;
            try
            {
                holdSession = await _seatHoldService.GetActiveHoldAsync(bookingId);
            }
            catch (AppException ex) when (ex.StatusCode == 503)
            {
                _logger.LogWarning(ex, "Redis unavailable while checking hold {BookingId} for cancellation; checking database.", bookingId);
            }

            // Case 1: Đang giữ chỗ trên Redis -> hủy miễn phí trên Redis & bắn Available
            if (holdSession != null)
            {
                await EnsureOwnerOrAdminAsync(holdSession.UserId, userId, "Bạn không có quyền hủy đơn đặt vé này");

                var showtime = await LoadShowtimeWithRouteAsync(holdSession.ShowtimeId);

                await _seatHoldService.ReleaseHoldAsync(bookingId);

                var seatNumbers = holdSession.Seats.Select(s => s.SeatNumber).ToList();
                await BroadcastSeatStatusAsync(holdSession.ShowtimeId, seatNumbers, "Available");

                return MapHoldSessionToResponseDto(holdSession, showtime, BusBookingStatus.Cancelled);
            }

            // Case 2: Vé đã lưu trong DB (Cash hoặc Paid) -> áp dụng chính sách hoàn tiền & mở lại ghế
            var booking = await _context.BusBookings
                .Where(x => x.Id == bookingId && x.DeleteAt == null)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                .FirstOrDefaultAsync();

            if (booking == null)
                throw new AppException(404, "Đơn đặt vé hoặc phiên giữ chỗ không tồn tại");

            await EnsureOwnerOrAdminAsync(booking.UserId, userId, "Bạn không có quyền hủy đơn đặt vé này");

            if (booking.Status == BusBookingStatus.Cancelled)
                throw new AppException(400, "Đơn đặt vé này đã được hủy trước đó");

            if (booking.Status != BusBookingStatus.Cash && booking.Status != BusBookingStatus.Paid)
                throw new AppException(400, "Trạng thái đơn đặt vé không hợp lệ để hủy");

            if (booking.Showtime == null)
                throw new AppException(404, "Không tìm thấy thông tin chuyến xe");

            if (booking.Showtime.Status == BusShowtimeStatus.complete)
                throw new AppException(400, "Không thể hủy vé của chuyến xe đã hoàn thành");

            var departureUtc = DateTime.SpecifyKind(
                booking.Showtime.DepartureDate.ToDateTime(booking.Showtime.DepartureTime),
                DateTimeKind.Utc);

            var releasedSeatNumbers = new List<string>();

            await ExecuteInDbTransactionAsync(async () =>
            {
                if (booking.Status == BusBookingStatus.Paid)
                {
                    await _escrowService.RefundByCustomerCancelAsync(
                        PaymentOrderType.BusBooking,
                        booking.Id,
                        departureUtc,
                        "Khách hàng hủy vé xe khách");
                }
                else
                {
                    if ((departureUtc - DateTime.UtcNow).TotalHours < 4)
                    {
                        throw new AppException(400, "Không thể hủy đơn trong vòng 4 giờ trước giờ khởi hành");
                    }
                }

                var now = DateTime.UtcNow;
                var activeBookingSeats = booking.Seats.Where(bs => bs.DeleteAt == null).ToList();
                releasedSeatNumbers = activeBookingSeats.Select(bs => bs.SeatNumber).ToList();
                var seatIds = activeBookingSeats.Select(bs => bs.SeatId).Distinct().ToList();

                booking.Status = BusBookingStatus.Cancelled;
                booking.ExpireAt = null;
                booking.LastUpdateAt = now;

                foreach (var bookingSeat in activeBookingSeats)
                {
                    bookingSeat.DeleteAt = now;
                    bookingSeat.LastUpdateAt = now;
                }

                if (seatIds.Count > 0)
                {
                    var dbSeats = await _context.Seats
                        .Where(s => s.ShowtimeId == booking.ShowtimeId && seatIds.Contains(s.SeatId) && s.DeleteAt == null)
                        .ToListAsync();

                    foreach (var seat in dbSeats)
                    {
                        var oldStatus = seat.Status;
                        seat.Status = SeatStatus.Available;
                        seat.LastUpdatedAt = now;
                        seat.LastUpdateAt = now;

                        _context.SeatStatusHistories.Add(new SeatStatusHistory
                        {
                            Id = Guid.NewGuid(),
                            HistoryId = Guid.NewGuid(),
                            SeatId = seat.SeatId,
                            OldStatus = oldStatus,
                            NewStatus = SeatStatus.Available,
                            Reason = "USER_CANCELLED_REFUND",
                            ChangedBy = userId,
                            ChangedAt = now
                        });
                    }
                }

                await _context.SaveChangesAsync();
            });

            if (_cacheService != null)
            {
                await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
            }

            await BroadcastSeatStatusAsync(booking.ShowtimeId, releasedSeatNumbers, "Available");

            return _mapper.Map<BusBookingResponseDto>(booking);
        }

        public async Task<BusBookingResponseDto> ConfirmPaymentAsync(Guid bookingId, Guid userId, ConfirmBusBookingPaymentRequest dto)
        {
            if (bookingId == Guid.Empty)
                throw new AppException(400, "Invalid booking id");

            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            if (dto == null || (dto.Status != BusBookingStatus.Paid && dto.Status != BusBookingStatus.Cash))
                throw new AppException(400, "Invalid payment status");

            if (dto.Status == BusBookingStatus.Paid)
            {
                var hasSucceededPayment = await _context.Payments
                    .AsNoTracking()
                    .AnyAsync(p => p.OrderType == PaymentOrderType.BusBooking
                                && p.BookingId == bookingId
                                && p.Status == PaymentRecordStatus.Succeeded
                                && p.DeleteAt == null);

                if (!hasSucceededPayment)
                {
                    throw new AppException(
                        400,
                        "Vui lòng thanh toán vé online qua API /api/payments/orders (Ví hoặc VietQR)");
                }

                var alreadyConfirmed = await LoadConfirmedBookingResponseAsync(bookingId);
                if (alreadyConfirmed != null)
                {
                    return alreadyConfirmed;
                }

                return await FinalizePaidHoldFromEscrowAsync(bookingId, userId);
            }

            return await FinalizeHoldToDbBookingAsync(bookingId, userId, BusBookingStatus.Cash);
        }

        public async Task<BusBookingResponseDto> FinalizePaidHoldFromEscrowAsync(Guid holdId, Guid payerUserId)
        {
            if (holdId == Guid.Empty)
                throw new AppException(400, "Invalid hold id");

            if (payerUserId == Guid.Empty)
                throw new AppException(401, "Invalid payer user");

            return await FinalizeHoldToDbBookingAsync(holdId, payerUserId, BusBookingStatus.Paid);
        }

        private async Task<BusBookingResponseDto> FinalizeHoldToDbBookingAsync(
            Guid holdId,
            Guid actorUserId,
            BusBookingStatus targetStatus)
        {
            var holdSession = await _seatHoldService.GetActiveHoldAsync(holdId);

            if (holdSession == null)
            {
                var existingBooking = await _context.BusBookings
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == holdId && x.DeleteAt == null);

                if (existingBooking != null)
                {
                    if (targetStatus == BusBookingStatus.Paid && existingBooking.Status == BusBookingStatus.Paid)
                    {
                        var loaded = await LoadConfirmedBookingResponseAsync(holdId);
                        if (loaded != null)
                            return loaded;
                    }

                    throw new AppException(400, "Đơn đặt vé này đã được xử lý thanh toán trước đó");
                }

                throw new AppException(400, "Phiên giữ chỗ không tồn tại hoặc đã hết hạn 15 phút. Vui lòng chọn lại ghế.");
            }

            await EnsureOwnerOrAdminAsync(holdSession.UserId, actorUserId, "Bạn không có quyền xác nhận đơn đặt vé này");

            if (!await _seatHoldService.TryLockForPaymentAsync(holdId))
                throw new AppException(409, "Đơn giữ chỗ đang được xử lý thanh toán");

            try
            {
                await ExecuteInDbTransactionAsync(async () =>
                {
                    try
                    {
                        var alreadyExists = await _context.BusBookings
                            .AnyAsync(x => x.Id == holdSession.HoldId && x.DeleteAt == null);

                        if (alreadyExists)
                            throw new AppException(400, "Đơn đặt vé này đã được xử lý thanh toán trước đó");

                        var seatIds = holdSession.Seats.Select(s => s.SeatId).Distinct().ToList();
                        var seats = await _context.Seats
                            .Where(s => s.ShowtimeId == holdSession.ShowtimeId && seatIds.Contains(s.SeatId) && s.DeleteAt == null)
                            .ToListAsync();

                        if (seats.Count != seatIds.Count)
                            throw new AppException(404, "Some seats not found");

                        var notAvailable = seats
                            .Where(x => x.Status != SeatStatus.Available)
                            .Select(x => x.SeatNumber)
                            .ToList();

                        if (notAvailable.Count > 0)
                            throw new AppException(409, "Một hoặc nhiều ghế đã được đặt hoặc khóa", notAvailable);

                        var now = DateTime.UtcNow;

                        var booking = new BusBooking
                        {
                            Id = holdSession.HoldId,
                            ShowtimeId = holdSession.ShowtimeId,
                            UserId = holdSession.UserId,
                            PickupLocationId = holdSession.PickupLocationId,
                            DropoffLocationId = holdSession.DropoffLocationId,
                            TotalPrice = holdSession.TotalPrice,
                            Status = targetStatus,
                            ExpireAt = null,
                            CreatedAt = now,
                            LastUpdateAt = now
                        };

                        _context.BusBookings.Add(booking);

                        foreach (var heldSeat in holdSession.Seats)
                        {
                            _context.BusBookingSeats.Add(new BusBookingSeat
                            {
                                Id = Guid.NewGuid(),
                                BookingId = booking.Id,
                                SeatId = heldSeat.SeatId,
                                SeatNumber = heldSeat.SeatNumber,
                                TicketCode = string.IsNullOrWhiteSpace(heldSeat.TicketCode)
                                    ? GenerateTicketCode()
                                    : heldSeat.TicketCode,
                                IsCheckedIn = false
                            });
                        }

                        foreach (var seat in seats)
                        {
                            seat.Status = SeatStatus.Booked;
                            seat.LastUpdatedAt = now;
                            seat.LastUpdateAt = now;

                            _context.SeatStatusHistories.Add(new SeatStatusHistory
                            {
                                Id = Guid.NewGuid(),
                                HistoryId = Guid.NewGuid(),
                                SeatId = seat.SeatId,
                                OldStatus = SeatStatus.Available,
                                NewStatus = SeatStatus.Booked,
                                Reason = "PAYMENT_CONFIRMED",
                                ChangedBy = actorUserId,
                                ChangedAt = now
                            });
                        }

                        await _context.SaveChangesAsync();
                    }
                    catch (DbUpdateException)
                    {
                        throw new AppException(409, "Một hoặc nhiều ghế đã được người khác đặt trước. Vui lòng chọn ghế khác.");
                    }
                });

                try
                {
                    await _seatHoldService.ReleaseHoldAsync(holdId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to release Redis seat hold {HoldId} after payment confirmation.", holdId);
                }

                if (_cacheService != null)
                {
                    await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
                }

                var seatNumbers = holdSession.Seats.Select(s => s.SeatNumber).ToList();
                await BroadcastSeatStatusAsync(holdSession.ShowtimeId, seatNumbers, "Booked");

                var confirmedDto = await LoadConfirmedBookingResponseAsync(holdId);
                if (confirmedDto != null)
                    return confirmedDto;

                var showtime = await LoadShowtimeWithRouteAsync(holdSession.ShowtimeId);
                return MapHoldSessionToResponseDto(holdSession, showtime, targetStatus);
            }
            finally
            {
                try
                {
                    await _seatHoldService.UnlockPaymentAsync(holdId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to unlock payment lock for hold {HoldId}.", holdId);
                }
            }
        }

        private async Task<BusBookingResponseDto?> LoadConfirmedBookingResponseAsync(Guid bookingId)
        {
            var confirmed = await _context.BusBookings
                .AsNoTracking()
                .Where(x => x.Id == bookingId && x.DeleteAt == null)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                .FirstOrDefaultAsync();

            return confirmed == null ? null : _mapper.Map<BusBookingResponseDto>(confirmed);
        }

        private async Task ExecuteInDbTransactionAsync(Func<Task> action)
        {
            if (_context.Database.CurrentTransaction != null)
            {
                await action();
                return;
            }

            var strategy = _context.Database.CreateExecutionStrategy();
            var isRelational = _context.Database.IsRelational();

            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = isRelational
                    ? await _context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    await action();

                    if (transaction != null)
                        await transaction.CommitAsync();
                }
                catch
                {
                    if (transaction != null)
                        await transaction.RollbackAsync();

                    throw;
                }
            });
        }

        private async Task EnsureOwnerOrAdminAsync(Guid ownerUserId, Guid currentUserId, string forbiddenMessage)
        {
            if (ownerUserId == currentUserId)
                return;

            var isAdmin = await (from ur in _context.UserRoles
                                 join r in _context.Roles on ur.RoleId equals r.Id
                                 where ur.UserId == currentUserId && (r.Name == "Admin" || r.Name == "ADMIN_COMPANY")
                                 select ur).AnyAsync();

            if (!isAdmin)
                throw new AppException(403, forbiddenMessage);
        }

        private Task<BusShowtime?> LoadShowtimeWithRouteAsync(Guid showtimeId)
        {
            return _context.BusShowtimes
                .AsNoTracking()
                .Where(x => x.Id == showtimeId && x.DeleteAt == null)
                .Include(x => x.Route)
                    .ThenInclude(r => r.RoutePoints)
                        .ThenInclude(rp => rp.Location)
                .FirstOrDefaultAsync();
        }

        private static BusBookingResponseDto MapHoldSessionToResponseDto(
            SeatHoldSession session,
            BusShowtime? showtime,
            BusBookingStatus status)
        {
            return new BusBookingResponseDto
            {
                BookingId = session.HoldId,
                ShowtimeId = session.ShowtimeId,
                UserId = session.UserId,
                PickupLocationId = session.PickupLocationId,
                DropoffLocationId = session.DropoffLocationId,
                TotalPrice = session.TotalPrice,
                Status = status,
                ExpireAt = status == BusBookingStatus.Holding ? session.ExpireAtUtc : null,
                DepartureDate = showtime?.DepartureDate ?? default,
                DepartureTime = showtime?.DepartureTime ?? default,
                SeatCount = session.Seats.Count,
                StartPoint = MapRoutePoint(showtime?.Route, RouteStopType.Start)!,
                EndPoint = MapRoutePoint(showtime?.Route, RouteStopType.End)!,
                Seats = session.Seats.Select(s => new BusBookingSeatResponseDto
                {
                    SeatId = s.SeatId,
                    SeatNumber = s.SeatNumber,
                    TicketCode = s.TicketCode,
                    IsCheckedIn = false,
                    CheckedInAt = null
                }).ToList()
            };
        }

        private static BusRoutePointDto? MapRoutePoint(AppGroupCar.Entities.Bus.BusRoute? route, RouteStopType stopType)
        {
            var point = route?.RoutePoints?
                .Where(rp => rp.DeleteAt == null)
                .FirstOrDefault(rp => rp.StopType == stopType);

            if (point == null)
                return null;

            return new BusRoutePointDto
            {
                LocationId = point.LocationId,
                LocationName = point.Location?.Name ?? string.Empty,
                StopType = point.StopType.ToString(),
                Sequence = point.Sequence
            };
        }

        private static BusShowtimeDetailResponseDto BuildShowtimeDetailDto(BusShowtime showtime)
        {
            var routePoints = showtime.Route.RoutePoints
                .Where(rp => rp.DeleteAt == null)
                .OrderBy(rp => rp.Sequence)
                .Select(rp => new BusRoutePointResponse
                {
                    Id = rp.Id,
                    LocationId = rp.LocationId,
                    LocationName = rp.Location?.Name ?? string.Empty,
                    Sequence = rp.Sequence,
                    StopType = rp.StopType
                })
                .ToList();

            var route = new BusRouteResponse
            {
                Id = showtime.Route.Id,
                Name = showtime.Route.Name,
                CompanyId = showtime.Route.CompanyId,
                EstimatedDurationMinutes = showtime.Route.EstimatedDurationMinutes,
                RoutePoints = routePoints
            };

            var vehicleLayout = showtime.CompanyVehicle.VehicleSeatLayout;

            return new BusShowtimeDetailResponseDto
            {
                Id = showtime.Id,
                CompanyId = showtime.CompanyId,
                CompanyName = showtime.Company.CompanyName,
                DepartureDate = showtime.DepartureDate,
                DepartureTime = showtime.DepartureTime,
                Price = showtime.Price,
                Status = showtime.Status,
                SeatCount = showtime.Seats.Count(x => x.DeleteAt == null),
                Route = route,
                Vehicle = new BusShowtimeVehicleDto
                {
                    CompanyVehicleId = showtime.CompanyVehicleId,
                    SeatLayoutId = showtime.CompanyVehicle.SeatLayoutId,
                    SeatLayoutName = vehicleLayout?.SeatLayoutName,
                    PlateNumber = showtime.CompanyVehicle.PlateNumber,
                    SeatCapacity = showtime.CompanyVehicle.SeatCapacity,
                    VehicleType = (int)showtime.CompanyVehicle.VehicleType,
                    UrlImage = showtime.CompanyVehicle.UrlImage
                },
                Driver = new BusShowtimeDriverDto
                {
                    CompanyDriverId = showtime.CompanyDriverId,
                    UserId = showtime.CompanyDriver.UserId,
                    FullName = showtime.CompanyDriver.User.FullName,
                    AvatarUrl = showtime.CompanyDriver.User.AvatarUrl,
                    LicenseNumber = showtime.CompanyDriver.LicenseNumber,
                    LicenseClass = showtime.CompanyDriver.LicenseClass
                }
            };
        }

        private async Task BroadcastSeatStatusAsync(Guid showtimeId, IEnumerable<string> seatNumbers, string status)
        {
            try
            {
                var seatList = seatNumbers.ToList();
                if (seatList.Count == 0) return;

                var payload = new SeatStatusChangedEvent
                {
                    ShowtimeId = showtimeId,
                    SeatNumbers = seatList,
                    Status = status,
                    Timestamp = DateTime.UtcNow
                };

                await _seatHub.Clients.Group($"showtime-{showtimeId}").SendAsync("SeatStatusChanged", payload);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error broadcasting seat status changed event for showtime {ShowtimeId}", showtimeId);
            }
        }

        private static List<string> NormalizeSeatNumbers(IEnumerable<string>? seatNumbers)
        {
            if (seatNumbers == null)
                throw new AppException(400, "Seat numbers are required");

            var normalized = seatNumbers
                .Select(x => x?.Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!)
                .ToList();

            if (normalized.Count == 0)
                throw new AppException(400, "Seat numbers are required");

            var distinct = normalized
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (distinct.Count != normalized.Count)
                throw new AppException(400, "Duplicate seat numbers");

            return distinct;
        }

        private static string GenerateTicketCode()
        {
            return $"BUS-{Guid.NewGuid():N}";
        }
    }
}
