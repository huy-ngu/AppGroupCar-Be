using AppGroupCar.Data;
using AppGroupCar.DTO.RequestDTO.Bus.BookingRequest;
using AppGroupCar.DTO.ResponseDTO.Bus.BookingResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.RouteResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.SeatResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.ShowtimeResponse;
using AppGroupCar.Entities;
using AppGroupCar.Entities.Bus;
using AppGroupCar.Exceptions;
using AppGroupCar.Hubs;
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

        public BusBookingService(
            ApplicationDbContext context,
            IMapper mapper,
            IHubContext<SeatHub> seatHub,
            ILogger<BusBookingService> logger)
        {
            _context = context;
            _mapper = mapper;
            _seatHub = seatHub;
            _logger = logger;
        }

        public async Task<BusBookingResponseDto> CreateAsync(Guid userId, CreateBusBookingRequest dto)
        {
            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            if (dto.PickupLocationId == Guid.Empty || dto.DropoffLocationId == Guid.Empty)
                throw new AppException(400, "Invalid pickup or dropoff location");

            if (dto.PickupLocationId == dto.DropoffLocationId)
                throw new AppException(400, "Pickup and dropoff locations must be different");

            var seatNumbers = NormalizeSeatNumbers(dto.SeatNumbers);

            if (!Enum.IsDefined(typeof(BusBookingStatus), dto.Status) ||
                dto.Status == BusBookingStatus.Cancelled ||
                dto.Status == BusBookingStatus.Expired)
            {
                throw new AppException(400, "Invalid booking status");
            }

            var showtime = await _context.BusShowtimes
                .Include(x => x.Route)
                    .ThenInclude(r => r.RoutePoints)
                .FirstOrDefaultAsync(x => x.Id == dto.ShowtimeId && x.DeleteAt == null);

            if (showtime == null)
                throw new AppException(404, "Showtime not found");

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

            BusBooking? created = null;

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var seats = await _context.Seats
                        .Where(x => x.ShowtimeId == dto.ShowtimeId && seatNumbers.Contains(x.SeatNumber) && x.DeleteAt == null)
                        .ToListAsync();

                    if (seats.Count != seatNumbers.Count)
                        throw new AppException(404, "Some seats not found");

                    var notAvailable = seats
                        .Where(x => x.Status != SeatStatus.Available)
                        .Select(x => x.SeatNumber)
                        .ToList();

                    if (notAvailable.Count > 0)
                        throw new AppException(409, "Seats are not available", notAvailable);

                    var now = DateTime.UtcNow;

                    created = new BusBooking
                    {
                        Id = Guid.NewGuid(),
                        ShowtimeId = dto.ShowtimeId,
                        UserId = userId,
                        PickupLocationId = dto.PickupLocationId,
                        DropoffLocationId = dto.DropoffLocationId,
                        TotalPrice = showtime.Price * seats.Count,
                        Status = BusBookingStatus.Holding,
                        ExpireAt = now.AddMinutes(15)
                    };

                    _context.BusBookings.Add(created);

                    foreach (var seat in seats)
                    {
                        _context.BusBookingSeats.Add(new BusBookingSeat
                        {
                            Id = Guid.NewGuid(),
                            BookingId = created.Id,
                            SeatId = seat.SeatId,
                            SeatNumber = seat.SeatNumber,
                            TicketCode = GenerateTicketCode(),
                            IsCheckedIn = false
                        });

                        var oldStatus = seat.Status;
                        seat.Status = SeatStatus.Holding;
                        seat.LastUpdatedAt = now;

                        _context.SeatStatusHistories.Add(new SeatStatusHistory
                        {
                            Id = Guid.NewGuid(),
                            HistoryId = Guid.NewGuid(),
                            SeatId = seat.SeatId,
                            OldStatus = oldStatus,
                            NewStatus = SeatStatus.Holding,
                            Reason = "HOLD_RESERVATION",
                            ChangedBy = userId,
                            ChangedAt = now
                        });
                    }

                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();
                }
                catch (DbUpdateException)
                {
                    await transaction.RollbackAsync();
                    throw new AppException(409, "Một hoặc nhiều ghế đã được người khác giữ hoặc đặt trước. Vui lòng chọn ghế khác.");
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });

            if (created == null)
                throw new AppException(500, "Booking creation failed");

            await BroadcastSeatStatusAsync(dto.ShowtimeId, seatNumbers, "Holding");

            return await GetByIdAsync(created.Id, userId);
        }

        public async Task<List<BusBookingResponseDto>> GetMyBookingsAsync(Guid userId)
        {
            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            var bookings = await _context.BusBookings
                .Where(x => x.UserId == userId && x.DeleteAt == null)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                .ThenInclude(s => s.Route)
                .ThenInclude(r => r.RoutePoints)
                .ThenInclude(rp => rp.Location)
                .OrderByDescending(x => x.CreatedAt)
                .ToListAsync();

            return _mapper.Map<List<BusBookingResponseDto>>(bookings);
        }

        public async Task<BusBookingResponseDto> GetByIdAsync(Guid bookingId, Guid userId)
        {
            if (bookingId == Guid.Empty)
                throw new AppException(400, "Invalid booking id");

            var booking = await _context.BusBookings
                .Where(x => x.Id == bookingId && x.UserId == userId && x.DeleteAt == null)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                .ThenInclude(s => s.Route)
                .ThenInclude(r => r.RoutePoints)
                .ThenInclude(rp => rp.Location)
                .FirstOrDefaultAsync();

            if (booking == null)
                throw new AppException(404, "Booking not found");

            return _mapper.Map<BusBookingResponseDto>(booking);
        }

        public async Task<BusBookingDetailResponseDto> GetDetailAsync(Guid bookingId, Guid userId)
        {
            if (bookingId == Guid.Empty)
                throw new AppException(400, "Invalid booking id");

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
                throw new AppException(404, "Booking not found");

            var showtime = booking.Showtime;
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

            var showtimeDetail = new BusShowtimeDetailResponseDto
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

            return new BusBookingDetailResponseDto
            {
                BookingId = booking.Id,
                ShowtimeId = booking.ShowtimeId,
                UserId = booking.UserId,
                TotalPrice = booking.TotalPrice,
                Status = booking.Status,
                ExpireAt = booking.ExpireAt,
                Seats = _mapper.Map<List<BusBookingSeatResponseDto>>(booking.Seats),
                Showtime = showtimeDetail
            };
        }

        public async Task<BusBookingResponseDto> CancelBookingAsync(Guid bookingId, Guid userId)
        {
            if (bookingId == Guid.Empty)
                throw new AppException(400, "Invalid booking id");

            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            var booking = await _context.BusBookings
                .Include(x => x.Seats)
                .FirstOrDefaultAsync(x => x.Id == bookingId && x.DeleteAt == null);

            if (booking == null)
                throw new AppException(404, "Booking not found");

            if (booking.UserId != userId)
            {
                var isAdmin = await (from ur in _context.UserRoles
                                     join r in _context.Roles on ur.RoleId equals r.Id
                                     where ur.UserId == userId && (r.Name == "Admin" || r.Name == "ADMIN_COMPANY")
                                     select ur).AnyAsync();
                if (!isAdmin)
                    throw new AppException(403, "Bạn không có quyền hủy đơn đặt vé này");
            }

            if (booking.Status != BusBookingStatus.Holding)
            {
                throw new AppException(400, "Chỉ có thể hủy đơn đặt vé đang ở trạng thái giữ chỗ");
            }

            var now = DateTime.UtcNow;
            booking.Status = BusBookingStatus.Cancelled;
            booking.LastUpdateAt = now;

            var seatIds = booking.Seats.Select(s => s.SeatId).ToList();
            foreach (var bookingSeat in booking.Seats)
            {
                bookingSeat.DeleteAt = now;
                bookingSeat.LastUpdateAt = now;
            }

            var seats = await _context.Seats
                .Where(s => seatIds.Contains(s.SeatId) && s.DeleteAt == null)
                .ToListAsync();

            foreach (var seat in seats)
            {
                var oldStatus = seat.Status;
                seat.Status = SeatStatus.Available;
                seat.LastUpdatedAt = now;

                _context.SeatStatusHistories.Add(new SeatStatusHistory
                {
                    Id = Guid.NewGuid(),
                    HistoryId = Guid.NewGuid(),
                    SeatId = seat.SeatId,
                    OldStatus = oldStatus,
                    NewStatus = SeatStatus.Available,
                    Reason = "USER_CANCELLED",
                    ChangedBy = userId,
                    ChangedAt = now
                });
            }

            await _context.SaveChangesAsync();

            var result = await _context.BusBookings
                .Where(x => x.Id == bookingId && x.DeleteAt == null)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                .FirstOrDefaultAsync();

            var seatNumbers = seats.Select(s => s.SeatNumber).ToList();
            await BroadcastSeatStatusAsync(result!.ShowtimeId, seatNumbers, "Available");

            return _mapper.Map<BusBookingResponseDto>(result);
        }

        public async Task<BusBookingResponseDto> ConfirmPaymentAsync(Guid bookingId, Guid userId, ConfirmBusBookingPaymentRequest dto)
        {
            if (bookingId == Guid.Empty)
                throw new AppException(400, "Invalid booking id");

            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            if (dto == null || (dto.Status != BusBookingStatus.Paid && dto.Status != BusBookingStatus.Cash))
            {
                throw new AppException(400, "Invalid payment status");
            }

            var booking = await _context.BusBookings
                .Include(x => x.Seats)
                .FirstOrDefaultAsync(x => x.Id == bookingId && x.DeleteAt == null);

            if (booking == null)
                throw new AppException(404, "Booking not found");

            if (booking.UserId != userId)
            {
                var isAdmin = await (from ur in _context.UserRoles
                                     join r in _context.Roles on ur.RoleId equals r.Id
                                     where ur.UserId == userId && (r.Name == "Admin" || r.Name == "ADMIN_COMPANY")
                                     select ur).AnyAsync();
                if (!isAdmin)
                    throw new AppException(403, "Bạn không có quyền xác nhận đơn đặt vé này");
            }

            if (booking.Status != BusBookingStatus.Holding)
            {
                throw new AppException(400, "Chỉ có thể xác nhận thanh toán cho đơn đặt vé đang ở trạng thái giữ chỗ");
            }

            var now = DateTime.UtcNow;
            if (booking.ExpireAt.HasValue && booking.ExpireAt.Value < now)
            {
                throw new AppException(400, "Thời gian giữ chỗ đã hết hạn. Vui lòng đặt lại.");
            }

            booking.Status = dto.Status;
            booking.ExpireAt = null;
            booking.LastUpdateAt = now;

            var seatIds = booking.Seats.Select(s => s.SeatId).ToList();
            var seats = await _context.Seats
                .Where(s => seatIds.Contains(s.SeatId) && s.DeleteAt == null)
                .ToListAsync();

            foreach (var seat in seats)
            {
                var oldStatus = seat.Status;
                seat.Status = SeatStatus.Booked;
                seat.LastUpdatedAt = now;

                _context.SeatStatusHistories.Add(new SeatStatusHistory
                {
                    Id = Guid.NewGuid(),
                    HistoryId = Guid.NewGuid(),
                    SeatId = seat.SeatId,
                    OldStatus = oldStatus,
                    NewStatus = SeatStatus.Booked,
                    Reason = "PAYMENT_CONFIRMED",
                    ChangedBy = userId,
                    ChangedAt = now
                });
            }

            await _context.SaveChangesAsync();

            var result = await _context.BusBookings
                .Where(x => x.Id == bookingId && x.DeleteAt == null)
                .Include(x => x.Seats)
                .Include(x => x.Showtime)
                    .ThenInclude(s => s.Route)
                        .ThenInclude(r => r.RoutePoints)
                            .ThenInclude(rp => rp.Location)
                .FirstOrDefaultAsync();

            var seatNumbers = seats.Select(s => s.SeatNumber).ToList();
            await BroadcastSeatStatusAsync(result!.ShowtimeId, seatNumbers, "Booked");

            return _mapper.Map<BusBookingResponseDto>(result);
        }

        public async Task<int> ReleaseExpiredBookingsAsync()
        {
            var now = DateTime.UtcNow;
            var expiredBookings = await _context.BusBookings
                .Where(x => x.Status == BusBookingStatus.Holding && x.ExpireAt != null && x.ExpireAt <= now && x.DeleteAt == null)
                .Include(x => x.Seats)
                .ToListAsync();

            if (expiredBookings.Count == 0)
                return 0;

            var allSeatIds = expiredBookings.SelectMany(b => b.Seats).Select(s => s.SeatId).Distinct().ToList();
            var seats = await _context.Seats
                .Where(s => allSeatIds.Contains(s.SeatId) && s.DeleteAt == null)
                .ToDictionaryAsync(s => s.SeatId);

            foreach (var booking in expiredBookings)
            {
                booking.Status = BusBookingStatus.Expired;
                booking.LastUpdateAt = now;

                foreach (var bookingSeat in booking.Seats)
                {
                    bookingSeat.DeleteAt = now;
                    bookingSeat.LastUpdateAt = now;

                    if (seats.TryGetValue(bookingSeat.SeatId, out var seat))
                    {
                        var oldStatus = seat.Status;
                        seat.Status = SeatStatus.Available;
                        seat.LastUpdatedAt = now;

                        _context.SeatStatusHistories.Add(new SeatStatusHistory
                        {
                            Id = Guid.NewGuid(),
                            HistoryId = Guid.NewGuid(),
                            SeatId = seat.SeatId,
                            OldStatus = oldStatus,
                            NewStatus = SeatStatus.Available,
                            Reason = "EXPIRED",
                            ChangedBy = booking.UserId,
                            ChangedAt = now
                        });
                    }
                }
            }

            await _context.SaveChangesAsync();

            foreach (var booking in expiredBookings)
            {
                var seatNumbers = booking.Seats.Select(s => s.SeatNumber).ToList();
                await BroadcastSeatStatusAsync(booking.ShowtimeId, seatNumbers, "Available");
            }

            return expiredBookings.Count;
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
