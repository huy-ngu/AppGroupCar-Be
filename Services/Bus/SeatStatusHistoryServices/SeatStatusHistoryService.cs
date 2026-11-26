using AppGroupCar.Data;
using AppGroupCar.DTO.RequestDTO.Bus.SeatStatusHistoryRequest;
using AppGroupCar.DTO.ResponseDTO.Bus.CheckInResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.SeatResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.SeatStatusHistoryResponse;
using AppGroupCar.Entities.Bus;
using AppGroupCar.Exceptions;
using AppGroupCar.Hubs;
using AppGroupCar.Services.Bus.SeatHoldServices;
using AutoMapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AppGroupCar.Services.Bus.SeatStatusHistoryServices
{
    public class SeatStatusHistoryService : ISeatStatusHistoryService
    {
        private readonly ApplicationDbContext _context;
        private readonly IMapper _mapper;
        private readonly IHubContext<SeatHub> _seatHub;
        private readonly ILogger<SeatStatusHistoryService> _logger;
        private readonly ISeatHoldService _seatHoldService;

        public SeatStatusHistoryService(
            ApplicationDbContext context,
            IMapper mapper,
            IHubContext<SeatHub> seatHub,
            ILogger<SeatStatusHistoryService> logger,
            ISeatHoldService seatHoldService)
        {
            _context = context;
            _mapper = mapper;
            _seatHub = seatHub;
            _logger = logger;
            _seatHoldService = seatHoldService;
        }

        public async Task<List<SeatStatusHistoryResponseDto>> ChangeStatusAsync(
            Guid companyId,
            Guid userId,
            ChangeSeatStatusRequest dto)
        {
            if (companyId == Guid.Empty)
                throw new AppException(401, "Invalid company");

            if (userId == Guid.Empty)
                throw new AppException(401, "Invalid user");

            if (dto == null)
                throw new AppException(400, "Invalid request");

            if (dto.NewStatus == SeatStatus.Holding)
                throw new AppException(400, "Trạng thái giữ chỗ được quản lý tự động trên Redis, không thể gán thủ công.");

            var showtimeExists = await _context.BusShowtimes
                .AnyAsync(x => x.Id == dto.ShowtimeId && x.CompanyId == companyId && x.DeleteAt == null);

            if (!showtimeExists)
                throw new AppException(404, "Showtime not found for this company");

            var seatNumbers = NormalizeSeatNumbers(dto.SeatNumbers);

            var heldSeats = await _seatHoldService.GetHeldSeatNumbersAsync(dto.ShowtimeId, seatNumbers);
            if (heldSeats != null && heldSeats.Count > 0)
            {
                var heldLookup = new HashSet<string>(
                    heldSeats.Select(s => s.Trim()),
                    StringComparer.OrdinalIgnoreCase);

                var conflictList = seatNumbers
                    .Where(s => heldLookup.Contains(s.Trim()))
                    .ToList();

                if (conflictList.Count > 0)
                    throw new AppException(409, "Một hoặc nhiều ghế đang được khách hàng giữ chỗ tạm thời", conflictList);
            }

            var upperSeatNumbers = seatNumbers.Select(s => s.ToUpperInvariant()).ToList();

            var seats = await _context.Seats
                .Where(x => x.ShowtimeId == dto.ShowtimeId
                    && upperSeatNumbers.Contains(x.SeatNumber.ToUpper())
                    && x.DeleteAt == null)
                .ToListAsync();

            if (seats.Count != seatNumbers.Count)
                throw new AppException(404, "Some seats not found");

            var sameStatus = seats
                .Where(x => x.Status == dto.NewStatus)
                .Select(x => x.SeatNumber)
                .ToList();

            if (sameStatus.Count > 0)
                throw new AppException(409, "Seats already in requested status", sameStatus);

            var now = DateTime.UtcNow;
            var reason = dto.Reason?.Trim();

            var histories = seats.Select(seat => new SeatStatusHistory
            {
                Id = Guid.NewGuid(),
                HistoryId = Guid.NewGuid(),
                SeatId = seat.SeatId,
                OldStatus = seat.Status,
                NewStatus = dto.NewStatus,
                Reason = reason,
                ChangedBy = userId,
                ChangedAt = now,
                Seat = seat
            }).ToList();

            foreach (var seat in seats)
            {
                seat.Status = dto.NewStatus;
                seat.LastUpdatedAt = now;
            }

            _context.SeatStatusHistories.AddRange(histories);
            await _context.SaveChangesAsync();

            var canonicalSeatNumbers = seats.Select(s => s.SeatNumber).ToList();
            await BroadcastSeatStatusAsync(dto.ShowtimeId, canonicalSeatNumbers, dto.NewStatus.ToString());

            return _mapper.Map<List<SeatStatusHistoryResponseDto>>(histories);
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

        public async Task<List<SeatStatusHistoryResponseDto>> GetBySeatAsync(Guid seatId)
        {
            if (seatId == Guid.Empty)
                throw new AppException(400, "Invalid seat id");

            var histories = await _context.SeatStatusHistories
                .Where(x => x.SeatId == seatId)
                .Include(x => x.Seat)
                .OrderByDescending(x => x.ChangedAt)
                .ToListAsync();

            return _mapper.Map<List<SeatStatusHistoryResponseDto>>(histories);
        }

        public async Task<List<SeatStatusHistoryResponseDto>> GetByShowtimeAsync(Guid showtimeId)
        {
            if (showtimeId == Guid.Empty)
                throw new AppException(400, "Invalid showtime id");

            var histories = await _context.SeatStatusHistories
                .Where(x => x.Seat.ShowtimeId == showtimeId)
                .Include(x => x.Seat)
                .OrderByDescending(x => x.ChangedAt)
                .ToListAsync();

            return _mapper.Map<List<SeatStatusHistoryResponseDto>>(histories);
        }

        public async Task<SeatCheckInInfoResponseDto> GetCheckInInfoAsync(
            Guid companyId,
            Guid showtimeId,
            string seatNumber)
        {
            if (companyId == Guid.Empty)
                throw new AppException(401, "Invalid company");

            if (showtimeId == Guid.Empty)
                throw new AppException(400, "Invalid showtime id");

            var normalizedSeatNumber = seatNumber?.Trim();

            if (string.IsNullOrWhiteSpace(normalizedSeatNumber))
                throw new AppException(400, "Seat number is required");

            var showtimeExists = await _context.BusShowtimes
                .AnyAsync(x => x.Id == showtimeId && x.CompanyId == companyId && x.DeleteAt == null);

            if (!showtimeExists)
                throw new AppException(404, "Showtime not found for this company");

            var seatNumberLower = normalizedSeatNumber.ToLower();

            var bookingSeat = await _context.BusBookingSeats
                .AsNoTracking()
                .Include(x => x.Booking)
                    .ThenInclude(x => x.User)
                .Where(x => x.Booking.ShowtimeId == showtimeId
                    && x.SeatNumber.ToLower() == seatNumberLower
                    && x.DeleteAt == null
                    && x.Booking.DeleteAt == null)
                .FirstOrDefaultAsync();

            if (bookingSeat == null)
                throw new AppException(404, "No booking found for this seat");

            var booking = bookingSeat.Booking;
            var user = booking.User;

            return new SeatCheckInInfoResponseDto
            {
                BookingId = booking.Id,
                TicketCode = bookingSeat.TicketCode,
                ShowtimeId = booking.ShowtimeId,
                SeatNumber = bookingSeat.SeatNumber,
                BookingStatus = booking.Status,
                CustomerId = booking.UserId,
                CustomerFullName = user.FullName,
                CustomerPhone = user.PhoneNumber,
                CustomerEmail = user.Email,
                IsCheckedIn = bookingSeat.IsCheckedIn,
                CheckedInAt = bookingSeat.CheckedInAt
            };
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
    }
}
