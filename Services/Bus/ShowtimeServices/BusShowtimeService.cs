using AppGroupCar.Data;
using AppGroupCar.DTO;
using AppGroupCar.DTO.PagingParam;
using AppGroupCar.DTO.RequestDTO.Bus.ShowtimeRequest;
using AppGroupCar.DTO.ResponseDTO.Bus.RouteResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.SeatResponse;
using AppGroupCar.DTO.ResponseDTO.Bus.ShowtimeResponse;
using AppGroupCar.Entities.Bus;
using AppGroupCar.Exceptions;
using AppGroupCar.Hubs;
using AppGroupCar.Services.Bus.BusRoute;
using AppGroupCar.Services.Common.CacheServices;
using AppGroupCar.Services.Wallet;
using AutoMapper;
using AutoMapper.QueryableExtensions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace AppGroupCar.Services.Bus.ShowtimeServices
{
    public class BusShowtimeService : IBusShowtimeService
    {
        private readonly ApplicationDbContext _context;
        private readonly IMapper _mapper;
        private readonly IBusRouteService _busRouteService;
        private readonly BusShowtimeSeatCreator _seatCreator;
        private readonly ICacheService _cacheService;
        private readonly IEscrowService _escrowService;
        private readonly IHubContext<SeatHub> _seatHub;

        public BusShowtimeService(
            ApplicationDbContext context,
            IMapper mapper,
            IBusRouteService busRouteService,
            ICacheService cacheService,
            IEscrowService escrowService,
            IHubContext<SeatHub> seatHub)
        {
            _context = context;
            _mapper = mapper;
            _busRouteService = busRouteService;
            _seatCreator = new BusShowtimeSeatCreator(_context);
            _cacheService = cacheService;
            _escrowService = escrowService;
            _seatHub = seatHub;
        }

        public async Task<BusShowtimeResponse> CreateAsync(
            Guid companyId,
            Guid userId,
            CreateBusShowtimeRequest dto)
        {
            await ValidateRouteAsync(companyId, dto.RouteId);
            await ValidateCompanyDriverAsync(companyId, dto.CompanyDriverId);

            var duplicate = await _context.BusShowtimes.AnyAsync(x =>
                x.CompanyVehicleId == dto.CompanyVehicleId &&
                x.DepartureDate == dto.DepartureDate &&
                x.DepartureTime == dto.DepartureTime &&
                x.DeleteAt == null);

            if (duplicate)
                throw new AppException(409, "A showtime already exists at this date and time for the selected vehicle");

            // 2) Lấy LayoutJson theo companyId + companyVehicleId
            var seatLayoutJson = await GetLayoutJsonAsync(companyId, dto.CompanyVehicleId);

            var showtime = BuildShowtimeEntity(companyId, userId, dto);

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    // 1) Lưu BusShowtime
                    await SaveShowtimeAsync(showtime);

                    // 3) Sinh danh sách Seat từ LayoutJson
                    var seatNumbers = _seatCreator.ExtractSeatNumbers(seatLayoutJson);
                    var seats = _seatCreator.BuildSeatEntities(showtime.Id, seatNumbers);

                    // 4) Insert toàn bộ Seat
                    await _seatCreator.SaveSeatsAsync(seats);

                    await AddShowtimeLogAsync(showtime.Id, userId, "CREATE", null, showtime.Status);

                    await transaction.CommitAsync();
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });

            await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);

            return await GetResponseByIdAsync(showtime.Id, companyId)
                ?? throw new AppException(404, "Showtime not found");
        }

        public async Task<List<BusShowtimeResponse>> GetByCompanyAsync(Guid companyId)
        {
            var entities = await _context.BusShowtimes
                .Where(x => x.CompanyId == companyId && x.DeleteAt == null)
                .Include(x => x.CompanyVehicle)
                .Include(x => x.CompanyDriver)
                    .ThenInclude(x => x.User)
                .Include(x => x.Seats)
                .OrderBy(x => x.DepartureDate)
                .ThenBy(x => x.DepartureTime)
                .ToListAsync();

            return _mapper.Map<List<BusShowtimeResponse>>(entities);
        }

        public async Task<List<UpcomingShowtimeItemDto>> GetUpcomingForCompanyAsync(
            Guid companyId,
            DateOnly fromDate)
        {
            if (companyId == Guid.Empty)
                throw new AppException(401, "Invalid company");

            return await _context.BusShowtimes
                .AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.DeleteAt == null && x.DepartureDate >= fromDate)
                .OrderBy(x => x.DepartureDate)
                .ThenBy(x => x.DepartureTime)
                .Select(x => new UpcomingShowtimeItemDto
                {
                    Id = x.Id,
                    RouteId = x.RouteId,
                    RouteName = x.Route.Name,
                    CompanyVehicleId = x.CompanyVehicleId,
                    PlateNumber = x.CompanyVehicle.PlateNumber,
                    CompanyDriverId = x.CompanyDriverId,
                    DriverName = x.CompanyDriver.User.FullName,
                    ScheduleTemplateId = x.ScheduleTemplateId,
                    DepartureDate = x.DepartureDate,
                    DepartureTime = x.DepartureTime,
                    Price = x.Price,
                    Status = x.Status,
                    SeatCount = x.Seats.Count(s => s.DeleteAt == null)
                })
                .ToListAsync();
        }

        //public async Task<PagedResult<BusShowtimeResponse>> FilterAsync(
        //    Guid companyId,
        //    BusShowtimeParameters param
        //    )
        //{
        //    var query = _context.BusShowtimes
        //        .Where(x =>
        //            x.CompanyId == companyId &&
        //            x.DepartureDate == departureDate &&
        //            x.DeleteAt == null)
        //        .Include(x => x.CompanyVehicle)
        //        .Include(x => x.Seats)
        //        .AsQueryable();

        //    if (!string.IsNullOrWhiteSpace(plateNumber))
        //    {
        //        var normalizedPlate = plateNumber.Trim().ToLower();
        //        query = query.Where(x => x.CompanyVehicle.PlateNumber.ToLower() == normalizedPlate);
        //    }

        //    if (departureTime.HasValue)
        //        query = query.Where(x => x.DepartureTime == departureTime.Value);

        //    var entities = await query
        //        .OrderBy(x => x.DepartureTime)
        //        .ToListAsync();

        //    return _mapper.Map<List<BusShowtimeResponse>>(entities);
        //}

        public async Task<PagedResult<BusShowtimeResponse>> FilterAsync(
     Guid companyId,
     BusShowtimeParameters param)
        {
            // 1. Khởi tạo query cơ bản nhất (chỉ lọc theo Company và chưa bị xóa)
            // KHÔNG dùng .Include() ở đây nữa vì ta sẽ dùng ProjectTo ở dưới
            var query = _context.BusShowtimes
                .Where(x => x.CompanyId == companyId && x.DeleteAt == null)
                .AsQueryable();

            // 2. Xây dựng truy vấn động dựa trên các tham số Nullable
            if (param.DepartureDate.HasValue)
            {
                // Chỉ thêm điều kiện lọc ngày nếu client thực sự truyền ngày lên
                query = query.Where(x => x.DepartureDate == param.DepartureDate.Value);
            }

            if (param.Status.HasValue)
            {
                query = query.Where(x => x.Status == param.Status.Value);
            }

            if (!string.IsNullOrWhiteSpace(param.PlateNumber))
            {
                var normalizedPlate = param.PlateNumber.Trim().ToLower();
                query = query.Where(x => x.CompanyVehicle.PlateNumber.ToLower() == normalizedPlate);
            }

            // Sắp xếp mặc định
            query = query.OrderBy(x => x.DepartureTime);

            // 3. Đếm tổng số lượng bản ghi thoả mãn bộ lọc
            var totalCount = await query.CountAsync();

            // 4. Phân trang VÀ Ánh xạ trực tiếp trên Database (Cực kỳ tối ưu)
            // ProjectTo sẽ tự dịch cấu hình mapper của em thành câu lệnh SQL SELECT cần thiết,
            // tự động đếm SeatCount dưới DB mà không cần lôi toàn bộ dữ liệu Seats về RAM.
            var items = await query
                .Skip((param.PageNumber - 1) * param.PageSize)
                .Take(param.PageSize)
                .ProjectTo<BusShowtimeResponse>(_mapper.ConfigurationProvider)
                .ToListAsync();

            // 5. Trả về kết quả
            return new PagedResult<BusShowtimeResponse>
            {
                Items = items,
                TotalCount = totalCount,
                PageNumber = param.PageNumber,
                PageSize = param.PageSize
            };
        }

        public async Task<BusShowtimeResponse> UpdateAsync(
            Guid id,
            Guid companyId,
            UpdateBusShowtimeRequest dto)
        {
            var entity = await _context.BusShowtimes.FirstOrDefaultAsync(x =>
                x.Id == id &&
                x.CompanyId == companyId &&
                x.DeleteAt == null);

            if (entity == null)
                throw new AppException(404, "Showtime not found");

            var companyVehicleId = dto.CompanyVehicleId ?? entity.CompanyVehicleId;
            var routeId = dto.RouteId ?? entity.RouteId;
            var companyDriverId = dto.CompanyDriverId ?? entity.CompanyDriverId;
            var departureDate = dto.DepartureDate ?? entity.DepartureDate;
            var departureTime = dto.DepartureTime ?? entity.DepartureTime;

            if (dto.RouteId.HasValue)
                await ValidateRouteAsync(companyId, routeId);

            if (dto.CompanyDriverId.HasValue)
                await ValidateCompanyDriverAsync(companyId, companyDriverId);

            if (dto.CompanyVehicleId.HasValue)
                await GetLayoutJsonAsync(companyId, companyVehicleId);

            var duplicate = await _context.BusShowtimes.AnyAsync(x =>
                x.Id != id &&
                x.CompanyVehicleId == companyVehicleId &&
                x.DepartureDate == departureDate &&
                x.DepartureTime == departureTime &&
                x.DeleteAt == null);

            if (duplicate)
                throw new AppException(409, "A showtime already exists at this date and time for the selected vehicle");

            if (dto.CompanyVehicleId.HasValue)
                entity.CompanyVehicleId = companyVehicleId;

            if (dto.RouteId.HasValue)
                entity.RouteId = routeId;

            if (dto.CompanyDriverId.HasValue)
                entity.CompanyDriverId = companyDriverId;

            if (dto.DepartureDate.HasValue)
                entity.DepartureDate = departureDate;

            if (dto.DepartureTime.HasValue)
                entity.DepartureTime = departureTime;

            if (dto.Price.HasValue)
                entity.Price = dto.Price.Value;

            entity.LastUpdateAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);

            return await GetResponseByIdAsync(entity.Id, companyId)
                ?? throw new AppException(404, "Showtime not found");
        }

        public async Task DeleteAsync(
            Guid id,
            Guid companyId,
            Guid userId)
        {
            var entity = await _context.BusShowtimes
                .FirstOrDefaultAsync(x =>
                    x.Id == id &&
                    x.CompanyId == companyId &&
                    x.DeleteAt == null);

            if (entity == null)
                throw new AppException(404, "Showtime not found");

            var now = DateTime.UtcNow;
            entity.DeleteAt = now;
            entity.LastUpdateAt = now;

            await _context.SaveChangesAsync();
            await AddShowtimeLogAsync(entity.Id, userId, "DELETE", entity.Status, entity.Status);
            await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
        }

        public async Task<BusShowtimeResponse> ChangeStatusAsync(
            Guid id,
            Guid companyId,
            Guid userId,
            ChangeBusShowtimeStatusRequest dto)
        {
            var entity = await _context.BusShowtimes.FirstOrDefaultAsync(x =>
                x.Id == id &&
                x.CompanyId == companyId &&
                x.DeleteAt == null);

            if (entity == null)
                throw new AppException(404, "Showtime not found");

            var oldStatus = entity.Status;
            var now = DateTime.UtcNow;

            if (dto.Status == BusShowtimeStatus.Cancelled)
            {
                // Hoàn tiền 100% các đơn Paid đang giữ trong Escrow trước khi cập nhật trạng thái đơn sang Cancelled
                await _escrowService.RefundAllBusShowtimeEscrowsOnCancelAsync(entity.Id, "Nhà xe hủy chuyến");

                var activeBookings = await _context.BusBookings
                    .Include(b => b.Seats)
                    .Where(b => b.ShowtimeId == entity.Id
                             && (b.Status == BusBookingStatus.Paid || b.Status == BusBookingStatus.Cash)
                             && b.DeleteAt == null)
                    .ToListAsync();

                var seatIdsToRelease = new HashSet<Guid>();
                var seatNumbersToBroadcast = new List<string>();

                foreach (var booking in activeBookings)
                {
                    if (booking.Status == BusBookingStatus.Paid)
                    {
                        // Idempotent fallback nếu còn EscrowHold nào ở trạng thái Held
                        await _escrowService.RefundFullByProviderCancelAsync(
                            AppGroupCar.Entities.Wallet.PaymentOrderType.BusBooking,
                            booking.Id,
                            "Nhà xe hủy chuyến");
                    }

                    booking.Status = BusBookingStatus.Cancelled;
                    booking.ExpireAt = null;
                    booking.LastUpdateAt = now;

                    foreach (var bookingSeat in booking.Seats.Where(bs => bs.DeleteAt == null))
                    {
                        bookingSeat.DeleteAt = now;
                        bookingSeat.LastUpdateAt = now;
                        seatIdsToRelease.Add(bookingSeat.SeatId);
                        seatNumbersToBroadcast.Add(bookingSeat.SeatNumber);
                    }
                }

                if (seatIdsToRelease.Count > 0)
                {
                    var dbSeats = await _context.Seats
                        .Where(s => s.ShowtimeId == entity.Id
                                 && seatIdsToRelease.Contains(s.SeatId)
                                 && s.DeleteAt == null)
                        .ToListAsync();

                    foreach (var seat in dbSeats)
                    {
                        var oldSeatStatus = seat.Status;
                        seat.Status = SeatStatus.Available;
                        seat.LastUpdatedAt = now;
                        seat.LastUpdateAt = now;

                        _context.SeatStatusHistories.Add(new SeatStatusHistory
                        {
                            Id = Guid.NewGuid(),
                            HistoryId = Guid.NewGuid(),
                            SeatId = seat.SeatId,
                            OldStatus = oldSeatStatus,
                            NewStatus = SeatStatus.Available,
                            Reason = "SHOWTIME_CANCELLED",
                            ChangedBy = userId,
                            ChangedAt = now
                        });
                    }
                }

                entity.Status = BusShowtimeStatus.Cancelled;
                entity.LastUpdateAt = now;

                await _context.SaveChangesAsync();
                await AddShowtimeLogAsync(entity.Id, userId, "CHANGE_STATUS", oldStatus, entity.Status);
                await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);

                if (seatNumbersToBroadcast.Count > 0)
                {
                    await BroadcastShowtimeSeatsAvailableSafeAsync(entity.Id, seatNumbersToBroadcast);
                }

                return await GetResponseByIdAsync(entity.Id, companyId)
                    ?? throw new AppException(404, "Showtime not found");
            }

            entity.Status = dto.Status;
            entity.LastUpdateAt = now;

            await _context.SaveChangesAsync();
            await AddShowtimeLogAsync(entity.Id, userId, "CHANGE_STATUS", oldStatus, entity.Status);

            if (dto.Status == BusShowtimeStatus.complete)
            {
                await _escrowService.ReleaseAllBusShowtimeEscrowsAsync(entity.Id);
            }

            await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);

            return await GetResponseByIdAsync(entity.Id, companyId)
                ?? throw new AppException(404, "Showtime not found");
        }

        private async Task BroadcastShowtimeSeatsAvailableSafeAsync(Guid showtimeId, List<string> seatNumbers)
        {
            try
            {
                var distinctSeats = seatNumbers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinctSeats.Count == 0)
                    return;

                var payload = new SeatStatusChangedEvent
                {
                    ShowtimeId = showtimeId,
                    SeatNumbers = distinctSeats,
                    Status = "Available",
                    Timestamp = DateTime.UtcNow
                };

                await _seatHub.Clients.Group($"showtime-{showtimeId}").SendAsync("SeatStatusChanged", payload);
            }
            catch
            {
                // Non-critical SignalR broadcast failure should not fail financial/status transaction
            }
        }

        private async Task<BusShowtimeResponse?> GetResponseByIdAsync(Guid id, Guid companyId)
        {
            var entity = await _context.BusShowtimes
                .Where(x =>
                    x.Id == id &&
                    x.CompanyId == companyId &&
                    x.DeleteAt == null)
                .Include(x => x.CompanyVehicle)
                .Include(x => x.CompanyDriver)
                    .ThenInclude(x => x.User)
                .Include(x => x.Seats)
                .FirstOrDefaultAsync();

            return entity == null
                ? null
                : _mapper.Map<BusShowtimeResponse>(entity);
        }

        private async Task ValidateRouteAsync(
            Guid companyId,
            Guid routeId)
        {
            var routeExists = await _busRouteService.ExistsForCompanyAsync(routeId, companyId);
            if (!routeExists)
                throw new AppException(404, "Route not found for this company");
        }

        private async Task ValidateCompanyDriverAsync(
            Guid companyId,
            Guid companyDriverId)
        {
            var driverExists = await _context.CompanyDrivers.AnyAsync(x =>
                x.Id == companyDriverId &&
                x.CompanyId == companyId &&
                x.DeleteAt == null);

            if (!driverExists)
                throw new AppException(404, "Company driver not found for this company");
        }

        private async Task<string> GetLayoutJsonAsync(
            Guid companyId,
            Guid companyVehicleId)
        {
            var seatLayoutJson = await _context.CompanyVehicles
                .Where(x =>
                    x.CompanyVehicleId == companyVehicleId &&
                    x.CompanyId == companyId &&
                    x.DeleteAt == null)
                .Join(
                    _context.VehicleSeatLayouts.Where(x => x.DeleteAt == null),
                    companyVehicle => companyVehicle.SeatLayoutId,
                    seatLayout => seatLayout.Id,
                    (_, seatLayout) => seatLayout.LayoutJson)
                .FirstOrDefaultAsync();

            if (string.IsNullOrWhiteSpace(seatLayoutJson))
                throw new AppException(404, "Company vehicle or seat layout not found");

            return seatLayoutJson;
        }

        private static BusShowtime BuildShowtimeEntity(
            Guid companyId,
            Guid userId,
            CreateBusShowtimeRequest dto)
        {
            return new BusShowtime
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                CompanyVehicleId = dto.CompanyVehicleId,
                RouteId = dto.RouteId,
                CompanyDriverId = dto.CompanyDriverId,
                DepartureDate = dto.DepartureDate,
                DepartureTime = dto.DepartureTime,
                Price = dto.Price,
                Status = BusShowtimeStatus.Scheduled,
                CreatedBy = userId
            };
        }

        private async Task SaveShowtimeAsync(BusShowtime showtime)
        {
            _context.BusShowtimes.Add(showtime);
            await _context.SaveChangesAsync();
        }

        private async Task AddShowtimeLogAsync(
            Guid showtimeId,
            Guid userId,
            string action,
            BusShowtimeStatus? oldStatus,
            BusShowtimeStatus? newStatus)
        {
            _context.ShowtimeLogs.Add(new ShowtimeLog
            {
                Id = Guid.NewGuid(),
                ShowtimeId = showtimeId,
                Action = action,
                OldStatus = oldStatus,
                NewStatus = newStatus,
                CreatedBy = userId
            });

            await _context.SaveChangesAsync();
        }

        public Task<IEnumerable<BusShowtimeResponse>> GetAsync()
        {
            throw new NotImplementedException();
        }

        public async Task<BusShowtimeResponse> GetById(Guid id)
        {
            var entity = await _context.BusShowtimes
                .Where(x => x.Id == id && x.DeleteAt == null)
                .Include(x => x.CompanyVehicle)
                .Include(x => x.CompanyDriver)
                    .ThenInclude(x => x.User)
                .Include(x => x.Seats)
                .FirstOrDefaultAsync();

            return entity == null
                ? throw new AppException(404, "Showtime not found")
                : _mapper.Map<BusShowtimeResponse>(entity);
        }

        public async Task<BusShowtimeDetailResponseDto> GetPublicDetailAsync(Guid id)
        {
            var entity = await _context.BusShowtimes
                .AsNoTracking()
                .Where(x => x.Id == id && x.DeleteAt == null)
                .Include(x => x.Company)
                .Include(x => x.Route)
                    .ThenInclude(r => r.RoutePoints)
                        .ThenInclude(rp => rp.Location)
                .Include(x => x.CompanyVehicle)
                    .ThenInclude(v => v.VehicleSeatLayout)
                .Include(x => x.CompanyDriver)
                    .ThenInclude(d => d.User)
                .Include(x => x.Seats)
                .FirstOrDefaultAsync();

            if (entity == null)
                throw new AppException(404, "Showtime not found");

            var routePoints = entity.Route.RoutePoints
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
                Id = entity.Route.Id,
                Name = entity.Route.Name,
                CompanyId = entity.Route.CompanyId,
                EstimatedDurationMinutes = entity.Route.EstimatedDurationMinutes,
                RoutePoints = routePoints
            };

            var vehicleLayout = entity.CompanyVehicle.VehicleSeatLayout;

            return new BusShowtimeDetailResponseDto
            {
                Id = entity.Id,
                CompanyId = entity.CompanyId,
                CompanyName = entity.Company.CompanyName,
                DepartureDate = entity.DepartureDate,
                DepartureTime = entity.DepartureTime,
                Price = entity.Price,
                Status = entity.Status,
                SeatCount = entity.Seats.Count(x => x.DeleteAt == null),
                Route = route,
                Vehicle = new BusShowtimeVehicleDto
                {
                    CompanyVehicleId = entity.CompanyVehicleId,
                    SeatLayoutId = entity.CompanyVehicle.SeatLayoutId,
                    SeatLayoutName = vehicleLayout?.SeatLayoutName,
                    PlateNumber = entity.CompanyVehicle.PlateNumber,
                    SeatCapacity = entity.CompanyVehicle.SeatCapacity,
                    VehicleType = (int)entity.CompanyVehicle.VehicleType,
                    UrlImage = entity.CompanyVehicle.UrlImage
                },
                Driver = new BusShowtimeDriverDto
                {
                    CompanyDriverId = entity.CompanyDriverId,
                    UserId = entity.CompanyDriver.UserId,
                    FullName = entity.CompanyDriver.User.FullName,
                    AvatarUrl = entity.CompanyDriver.User.AvatarUrl,
                    LicenseNumber = entity.CompanyDriver.LicenseNumber,
                    LicenseClass = entity.CompanyDriver.LicenseClass
                }
            };
        }


        public async Task<PagedResult<BusShowtimeSearchResponse>> SearchAsync(BusShowtimeSearchParameters param)
        {
            // 1. Validation cơ bản
            if (param.PickupLocationId == Guid.Empty)
                throw new AppException(400, "PickupLocationId không hợp lệ");

            if (param.DropoffLocationId == Guid.Empty)
                throw new AppException(400, "DropoffLocationId không hợp lệ");

            if (param.StartPrice < 0 || param.EndPrice < 0)
                throw new AppException(400, "Giá không hợp lệ");

            if (param.StartPrice > param.EndPrice)
                throw new AppException(400, "StartPrice không được lớn hơn EndPrice");

            // Đảm bảo PageNumber và PageSize hợp lệ nếu chưa được gán mặc định
            param.PageNumber = param.PageNumber <= 0 ? 1 : param.PageNumber;
            param.PageSize = param.PageSize <= 0 ? 10 : param.PageSize;

            var version = await _cacheService.GetVersionAsync(SearchCacheKeys.BusVersion);
            string cacheKey = $"bus:showtimes:search:v={version}:p={param.PickupLocationId:N}:d={param.DropoffLocationId:N}:date={param.StartDate:yyyyMMdd}_{param.EndDate:yyyyMMdd}:time={param.StartTime:HHmm}_{param.EndTime:HHmm}:price={param.StartPrice}_{param.EndPrice}:page={param.PageNumber}:size={param.PageSize}";

            return await _cacheService.GetOrSetAsync(
                cacheKey,
                () => SearchInternalAsync(param),
                TimeSpan.FromMinutes(2));
        }

        private async Task<PagedResult<BusShowtimeSearchResponse>> SearchInternalAsync(BusShowtimeSearchParameters param)
        {
            // 2. Tạo subquery lấy danh sách RouteId hợp lệ (Chỉ chạy dưới DB, chưa ToList)
            var validRouteIdsQuery = _context.BusRoutePoints
                .Where(p => p.LocationId == param.PickupLocationId && p.DeleteAt == null)
                .Join(
                    _context.BusRoutePoints.Where(d => d.LocationId == param.DropoffLocationId && d.DeleteAt == null),
                    pickup => pickup.RouteId,
                    dropoff => dropoff.RouteId,
                    (pickup, dropoff) => new { pickup, dropoff }
                )
                .Where(x => x.pickup.Sequence < x.dropoff.Sequence) // Sửa lỗi: Điểm đón bắt buộc phải trước điểm trả
                .Select(x => x.pickup.RouteId)
                .Distinct();

            if (validRouteIdsQuery == null) throw new AppException(404, "không tìm thấy chuyến");

            // 3. Xây dựng query tìm BusShowtime (Gộp chung với subquery trên để DB tối ưu)
            var query = _context.BusShowtimes
                .Where(x =>
                    validRouteIdsQuery.Contains(x.RouteId) && // Tìm trực tiếp bằng Subquery
                    x.DepartureDate >= param.StartDate &&
                    x.DepartureDate <= param.EndDate &&
                    x.DepartureTime >= param.StartTime &&
                    x.DepartureTime <= param.EndTime &&
                    x.Price >= param.StartPrice &&
                    x.Price <= param.EndPrice &&
                    x.Status == BusShowtimeStatus.Scheduled &&
                    x.DeleteAt == null)
                .OrderBy(x => x.DepartureDate)
                .ThenBy(x => x.DepartureTime)
                .ThenBy(x => x.Price);

            // 4. Đếm tổng số bản ghi thỏa mãn điều kiện lọc
            var totalCount = await query.CountAsync();

            // Nếu không có kết quả, trả về kết quả rỗng thay vì throw lỗi 404
            if (totalCount == 0)
            {
                return new PagedResult<BusShowtimeSearchResponse>
                {
                    Items = new List<BusShowtimeSearchResponse>(),
                    TotalCount = 0,
                    PageNumber = param.PageNumber,
                    PageSize = param.PageSize
                };
            }

            // 5. Phân trang và map dữ liệu
            var items = await query
                .Skip((param.PageNumber - 1) * param.PageSize)
                .Take(param.PageSize)
                .ProjectTo<BusShowtimeSearchResponse>(_mapper.ConfigurationProvider)
                .ToListAsync();

            return new PagedResult<BusShowtimeSearchResponse>
            {
                Items = items,
                TotalCount = totalCount,
                PageNumber = param.PageNumber,
                PageSize = param.PageSize
            };
        }


    }
}
