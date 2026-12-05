using System.Globalization;
using System.Text.Json;
using AppGroupCar.Data;
using AppGroupCar.DTO.Bus;
using AppGroupCar.Entities.Bus;
using AppGroupCar.Exceptions;
using AppGroupCar.Services.Bus.BusRoute;
using AppGroupCar.Services.Bus.SeatHoldServices;
using AppGroupCar.Services.Bus.ShowtimeServices;
using AppGroupCar.Services.Common.CacheServices;
using Microsoft.EntityFrameworkCore;

namespace AppGroupCar.Services.Bus.ScheduleTemplateServices
{
    public class BusScheduleTemplateService : IBusScheduleTemplateService
    {
        private const int MinAdvanceBookingDays = 1;
        private const int MaxAdvanceBookingDays = 60;
        private const int AllDaysMask = 0b111_1111; // 127 (Sunday 0 .. Saturday 6)

        private static readonly TimeZoneInfo VnTimeZone = ResolveVietnamTimeZone();

        private readonly ApplicationDbContext _context;
        private readonly IBusRouteService _busRouteService;
        private readonly ISeatHoldService _seatHoldService;
        private readonly ICacheService _cacheService;
        private readonly BusShowtimeSeatCreator _seatCreator;
        private readonly ILogger<BusScheduleTemplateService> _logger;

        public BusScheduleTemplateService(
            ApplicationDbContext context,
            IBusRouteService busRouteService,
            ISeatHoldService seatHoldService,
            ICacheService cacheService,
            ILogger<BusScheduleTemplateService> logger)
        {
            _context = context;
            _busRouteService = busRouteService;
            _seatHoldService = seatHoldService;
            _cacheService = cacheService;
            _seatCreator = new BusShowtimeSeatCreator(_context);
            _logger = logger;
        }

        public async Task<BusScheduleTemplateResponseDto> CreateAsync(
            Guid companyId,
            Guid userId,
            CreateBusScheduleTemplateRequest dto)
        {
            var normalizedName = NormalizeAndValidateName(dto.Name);
            ValidatePriceAndWindow(dto.Price, dto.AdvanceBookingDays, dto.EffectiveFrom, dto.EffectiveTo);

            var daysMask = BuildDaysOfWeekMask(dto.DaysOfWeek, defaultAllDaysWhenNull: true);
            var excludedDatesJson = SerializeExcludedDates(dto.ExcludedDates);

            await ValidateRouteAsync(companyId, dto.RouteId);
            await ValidateCompanyDriverAsync(companyId, dto.CompanyDriverId);
            var seatNumbers = await ValidateAndExtractVehicleSeatsAsync(companyId, dto.CompanyVehicleId);

            var template = new BusScheduleTemplate
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                Name = normalizedName,
                RouteId = dto.RouteId,
                CompanyVehicleId = dto.CompanyVehicleId,
                CompanyDriverId = dto.CompanyDriverId,
                DepartureTime = dto.DepartureTime,
                Price = dto.Price,
                DaysOfWeekMask = daysMask,
                EffectiveFrom = dto.EffectiveFrom,
                EffectiveTo = dto.EffectiveTo,
                AdvanceBookingDays = dto.AdvanceBookingDays,
                ExcludedDatesJson = excludedDatesJson,
                IsActive = dto.IsActive,
                CreatedBy = userId,
                CreatedAt = DateTime.UtcNow
            };

            _context.BusScheduleTemplates.Add(template);
            await _context.SaveChangesAsync();

            var summary = new ScheduleGenerationResultDto
            {
                TemplateId = template.Id
            };

            if (template.IsActive)
            {
                summary = await GenerateForTemplateCoreAsync(template, seatNumbers, userId);
                if (summary.GeneratedCount > 0)
                {
                    await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
                }
            }

            return await BuildResponseByIdAsync(template.Id, companyId, summary);
        }

        public async Task<List<BusScheduleTemplateResponseDto>> GetByCompanyAsync(Guid companyId)
        {
            var (todayVn, timeNowVn) = GetCurrentVietnamDateAndTime();

            var templates = await QueryTemplateProjections(companyId)
                .OrderByDescending(x => x.IsActive)
                .ThenBy(x => x.DepartureTime)
                .ThenBy(x => x.Name)
                .ToListAsync();

            if (templates.Count == 0)
            {
                return new List<BusScheduleTemplateResponseDto>();
            }

            var templateIds = templates.Select(t => t.Id).ToList();

            var upcomingCounts = await _context.BusShowtimes
                .AsNoTracking()
                .Where(s => s.CompanyId == companyId
                         && s.ScheduleTemplateId != null
                         && templateIds.Contains(s.ScheduleTemplateId.Value)
                         && s.DeleteAt == null
                         && s.Status != BusShowtimeStatus.Cancelled
                         && (s.DepartureDate > todayVn
                             || (s.DepartureDate == todayVn && s.DepartureTime > timeNowVn)))
                .GroupBy(s => s.ScheduleTemplateId!.Value)
                .Select(g => new { TemplateId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TemplateId, x => x.Count);

            return templates
                .Select(t => MapProjectionToResponseDto(
                    t,
                    upcomingCounts.TryGetValue(t.Id, out var cnt) ? cnt : 0,
                    generationSummary: null))
                .ToList();
        }

        public async Task<BusScheduleTemplateResponseDto> GetByIdAsync(Guid id, Guid companyId)
        {
            return await BuildResponseByIdAsync(id, companyId, generationSummary: null);
        }

        public async Task<BusScheduleTemplateResponseDto> UpdateAsync(
            Guid id,
            Guid companyId,
            Guid userId,
            UpdateBusScheduleTemplateRequest dto)
        {
            var template = await _context.BusScheduleTemplates
                .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId && x.DeleteAt == null);

            if (template == null)
                throw new AppException(404, "Bus schedule template not found");

            var newName = dto.Name != null
                ? NormalizeAndValidateName(dto.Name)
                : template.Name;

            var newRouteId = dto.RouteId ?? template.RouteId;
            var newVehicleId = dto.CompanyVehicleId ?? template.CompanyVehicleId;
            var newDriverId = dto.CompanyDriverId ?? template.CompanyDriverId;
            var newDepartureTime = dto.DepartureTime ?? template.DepartureTime;
            var newPrice = dto.Price ?? template.Price;
            var newEffectiveFrom = dto.EffectiveFrom ?? template.EffectiveFrom;
            var newEffectiveTo = dto.ClearEffectiveTo
                ? null
                : (dto.EffectiveTo ?? template.EffectiveTo);
            var newAdvanceBookingDays = dto.AdvanceBookingDays ?? template.AdvanceBookingDays;
            var newDaysMask = dto.DaysOfWeek != null
                ? BuildDaysOfWeekMask(dto.DaysOfWeek, defaultAllDaysWhenNull: false)
                : template.DaysOfWeekMask;
            var newExcludedDatesJson = dto.ExcludedDates != null
                ? SerializeExcludedDates(dto.ExcludedDates)
                : template.ExcludedDatesJson;

            ValidatePriceAndWindow(newPrice, newAdvanceBookingDays, newEffectiveFrom, newEffectiveTo);

            await ValidateRouteAsync(companyId, newRouteId);
            await ValidateCompanyDriverAsync(companyId, newDriverId);
            var seatNumbers = await ValidateAndExtractVehicleSeatsAsync(companyId, newVehicleId);

            var vehicleChanged = newVehicleId != template.CompanyVehicleId;
            var nowUtc = DateTime.UtcNow;

            var summary = new ScheduleGenerationResultDto
            {
                TemplateId = template.Id
            };

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                await using var tx = await _context.Database.BeginTransactionAsync();

                var trackedTemplate = await _context.BusScheduleTemplates
                    .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId && x.DeleteAt == null)
                    ?? throw new AppException(404, "Bus schedule template not found");

                trackedTemplate.Name = newName;
                trackedTemplate.RouteId = newRouteId;
                trackedTemplate.CompanyVehicleId = newVehicleId;
                trackedTemplate.CompanyDriverId = newDriverId;
                trackedTemplate.DepartureTime = newDepartureTime;
                trackedTemplate.Price = newPrice;
                trackedTemplate.DaysOfWeekMask = newDaysMask;
                trackedTemplate.EffectiveFrom = newEffectiveFrom;
                trackedTemplate.EffectiveTo = newEffectiveTo;
                trackedTemplate.AdvanceBookingDays = newAdvanceBookingDays;
                trackedTemplate.ExcludedDatesJson = newExcludedDatesJson;
                trackedTemplate.LastUpdateAt = nowUtc;

                int updatedCount = 0;
                int revokedCount = 0;
                int protectedCount = 0;

                if (dto.ApplyToUnbookedFutureShowtimes)
                {
                    var (todayVn, timeNowVn) = GetCurrentVietnamDateAndTime();
                    var excludedSet = ParseExcludedDatesSet(newExcludedDatesJson);
                    var (windowStart, windowEnd) = ComputeGenerationWindow(trackedTemplate, todayVn);

                    var futureShowtimes = await LoadFutureTemplateShowtimesAsync(trackedTemplate.Id, todayVn, timeNowVn);
                    var safeShowtimeIds = await GetSafeToMutateShowtimeIdsAsync(futureShowtimes);

                    // Preload other showtimes on newVehicleId at newDepartureTime to avoid unique index collisions
                    var futureDates = futureShowtimes.Select(s => s.DepartureDate).Distinct().ToList();
                    var occupiedOnTargetSlot = futureDates.Count == 0
                        ? new Dictionary<DateOnly, HashSet<Guid>>()
                        : (await _context.BusShowtimes
                            .AsNoTracking()
                            .Where(x => x.CompanyVehicleId == newVehicleId
                                     && x.DepartureTime == newDepartureTime
                                     && futureDates.Contains(x.DepartureDate)
                                     && x.DeleteAt == null)
                            .Select(x => new { x.DepartureDate, x.Id })
                            .ToListAsync())
                            .GroupBy(x => x.DepartureDate)
                            .ToDictionary(g => g.Key, g => g.Select(v => v.Id).ToHashSet());

                    foreach (var showtime in futureShowtimes)
                    {
                        if (!safeShowtimeIds.Contains(showtime.Id))
                        {
                            protectedCount++;
                            continue;
                        }

                        bool isDateStillValid = IsDateValidForUpdatedTemplate(
                            trackedTemplate,
                            showtime.DepartureDate,
                            todayVn,
                            timeNowVn,
                            windowStart,
                            windowEnd,
                            excludedSet);

                        bool hasTargetSlotConflict =
                            occupiedOnTargetSlot.TryGetValue(showtime.DepartureDate, out var existingIds) &&
                            existingIds.Any(existingId => existingId != showtime.Id);

                        if (!isDateStillValid || vehicleChanged || hasTargetSlotConflict)
                        {
                            SoftDeleteShowtimeAndSeats(showtime, userId, nowUtc, "REVOKE_BY_TEMPLATE");
                            revokedCount++;
                            continue;
                        }

                        bool fieldsChanged =
                            showtime.RouteId != newRouteId ||
                            showtime.CompanyDriverId != newDriverId ||
                            showtime.DepartureTime != newDepartureTime ||
                            showtime.Price != newPrice;

                        if (fieldsChanged)
                        {
                            showtime.RouteId = newRouteId;
                            showtime.CompanyDriverId = newDriverId;
                            showtime.DepartureTime = newDepartureTime;
                            showtime.Price = newPrice;
                            showtime.LastUpdateAt = nowUtc;

                            _context.ShowtimeLogs.Add(new ShowtimeLog
                            {
                                Id = Guid.NewGuid(),
                                ShowtimeId = showtime.Id,
                                Action = "SYNC_TEMPLATE_UPDATE",
                                OldStatus = showtime.Status,
                                NewStatus = showtime.Status,
                                CreatedBy = userId
                            });

                            updatedCount++;
                        }
                    }
                }

                await _context.SaveChangesAsync();

                ScheduleGenerationResultDto genResult = new()
                {
                    TemplateId = trackedTemplate.Id
                };

                if (trackedTemplate.IsActive)
                {
                    genResult = await GenerateWithinTransactionAsync(trackedTemplate, seatNumbers, userId);
                }

                await tx.CommitAsync();

                summary = new ScheduleGenerationResultDto
                {
                    TemplateId = trackedTemplate.Id,
                    WindowStartDate = genResult.WindowStartDate,
                    WindowEndDate = genResult.WindowEndDate,
                    GeneratedCount = genResult.GeneratedCount,
                    SkippedExistingOrConflictCount = genResult.SkippedExistingOrConflictCount,
                    SkippedExcludedOrInactiveDayCount = genResult.SkippedExcludedOrInactiveDayCount,
                    UpdatedFutureShowtimesCount = updatedCount,
                    RevokedFutureShowtimesCount = revokedCount,
                    ProtectedBookedShowtimesCount = protectedCount
                };
            });

            if (summary.GeneratedCount > 0 ||
                summary.UpdatedFutureShowtimesCount > 0 ||
                summary.RevokedFutureShowtimesCount > 0)
            {
                await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
            }

            return await BuildResponseByIdAsync(id, companyId, summary);
        }

        public async Task<BusScheduleTemplateResponseDto> ToggleStatusAsync(
            Guid id,
            Guid companyId,
            Guid userId,
            ToggleScheduleTemplateStatusRequest dto)
        {
            var templateSnapshot = await _context.BusScheduleTemplates
                .AsNoTracking()
                .Where(x => x.Id == id && x.CompanyId == companyId && x.DeleteAt == null)
                .Select(x => new { x.RouteId, x.CompanyDriverId, x.CompanyVehicleId })
                .FirstOrDefaultAsync();

            if (templateSnapshot == null)
                throw new AppException(404, "Bus schedule template not found");

            List<string>? seatNumbers = null;
            if (dto.IsActive)
            {
                await ValidateRouteAsync(companyId, templateSnapshot.RouteId);
                await ValidateCompanyDriverAsync(companyId, templateSnapshot.CompanyDriverId);
                seatNumbers = await ValidateAndExtractVehicleSeatsAsync(companyId, templateSnapshot.CompanyVehicleId);
            }

            var summary = new ScheduleGenerationResultDto
            {
                TemplateId = id
            };

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                await using var tx = await _context.Database.BeginTransactionAsync();

                var template = await _context.BusScheduleTemplates
                    .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId && x.DeleteAt == null)
                    ?? throw new AppException(404, "Bus schedule template not found");

                var nowUtc = DateTime.UtcNow;
                template.IsActive = dto.IsActive;
                template.LastUpdateAt = nowUtc;

                if (dto.IsActive)
                {
                    await _context.SaveChangesAsync();
                    summary = await GenerateWithinTransactionAsync(template, seatNumbers!, userId);
                }
                else
                {
                    int revokedCount = 0;
                    int protectedCount = 0;

                    if (dto.RevokeUnbookedFutureShowtimes)
                    {
                        var (todayVn, timeNowVn) = GetCurrentVietnamDateAndTime();
                        var futureShowtimes = await LoadFutureTemplateShowtimesAsync(template.Id, todayVn, timeNowVn);
                        var safeShowtimeIds = await GetSafeToMutateShowtimeIdsAsync(futureShowtimes);

                        foreach (var showtime in futureShowtimes)
                        {
                            if (!safeShowtimeIds.Contains(showtime.Id))
                            {
                                protectedCount++;
                                continue;
                            }

                            SoftDeleteShowtimeAndSeats(showtime, userId, nowUtc, "PAUSE_TEMPLATE_REVOKE");
                            revokedCount++;
                        }
                    }

                    await _context.SaveChangesAsync();

                    summary = new ScheduleGenerationResultDto
                    {
                        TemplateId = template.Id,
                        RevokedFutureShowtimesCount = revokedCount,
                        ProtectedBookedShowtimesCount = protectedCount
                    };
                }

                await tx.CommitAsync();
            });

            if (summary.GeneratedCount > 0 || summary.RevokedFutureShowtimesCount > 0)
            {
                await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
            }

            return await BuildResponseByIdAsync(id, companyId, summary);
        }

        public async Task<BusScheduleTemplateResponseDto> GenerateNowAsync(
            Guid id,
            Guid companyId,
            Guid userId)
        {
            var template = await _context.BusScheduleTemplates
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId && x.DeleteAt == null);

            if (template == null)
                throw new AppException(404, "Bus schedule template not found");

            if (!template.IsActive)
                throw new AppException(400, "Schedule template is currently paused. Activate it before generating showtimes.");

            await ValidateRouteAsync(companyId, template.RouteId);
            await ValidateCompanyDriverAsync(companyId, template.CompanyDriverId);
            var seatNumbers = await ValidateAndExtractVehicleSeatsAsync(companyId, template.CompanyVehicleId);
            var summary = await GenerateForTemplateCoreAsync(template, seatNumbers, userId);

            if (summary.GeneratedCount > 0)
            {
                await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
            }

            return await BuildResponseByIdAsync(id, companyId, summary);
        }

        public async Task<ScheduleGenerationResultDto> DeleteAsync(
            Guid id,
            Guid companyId,
            Guid userId,
            bool revokeUnbookedFutureShowtimes = true)
        {
            var exists = await _context.BusScheduleTemplates
                .AsNoTracking()
                .AnyAsync(x => x.Id == id && x.CompanyId == companyId && x.DeleteAt == null);

            if (!exists)
                throw new AppException(404, "Bus schedule template not found");

            var summary = new ScheduleGenerationResultDto
            {
                TemplateId = id
            };

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                await using var tx = await _context.Database.BeginTransactionAsync();

                var template = await _context.BusScheduleTemplates
                    .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId && x.DeleteAt == null)
                    ?? throw new AppException(404, "Bus schedule template not found");

                var nowUtc = DateTime.UtcNow;
                int revokedCount = 0;
                int protectedCount = 0;

                if (revokeUnbookedFutureShowtimes)
                {
                    var (todayVn, timeNowVn) = GetCurrentVietnamDateAndTime();
                    var futureShowtimes = await LoadFutureTemplateShowtimesAsync(template.Id, todayVn, timeNowVn);
                    var safeShowtimeIds = await GetSafeToMutateShowtimeIdsAsync(futureShowtimes);

                    foreach (var showtime in futureShowtimes)
                    {
                        if (!safeShowtimeIds.Contains(showtime.Id))
                        {
                            protectedCount++;
                            continue;
                        }

                        SoftDeleteShowtimeAndSeats(showtime, userId, nowUtc, "DELETE_TEMPLATE_REVOKE");
                        revokedCount++;
                    }
                }

                template.IsActive = false;
                template.DeleteAt = nowUtc;
                template.LastUpdateAt = nowUtc;

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                summary = new ScheduleGenerationResultDto
                {
                    TemplateId = id,
                    RevokedFutureShowtimesCount = revokedCount,
                    ProtectedBookedShowtimesCount = protectedCount
                };
            });

            if (summary.RevokedFutureShowtimesCount > 0)
            {
                await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
            }

            return summary;
        }

        public async Task GenerateAllActiveTemplatesAsync()
        {
            var activeTemplates = await _context.BusScheduleTemplates
                .AsNoTracking()
                .Where(x => x.IsActive && x.DeleteAt == null)
                .ToListAsync();

            if (activeTemplates.Count == 0)
            {
                _logger.LogInformation("Recurring BusScheduleTemplate job: no active templates found.");
                return;
            }

            int totalGenerated = 0;
            int succeededTemplates = 0;
            int failedTemplates = 0;

            foreach (var item in activeTemplates)
            {
                try
                {
                    _context.ChangeTracker.Clear();

                    var tracked = await _context.BusScheduleTemplates
                        .FirstOrDefaultAsync(x => x.Id == item.Id && x.IsActive && x.DeleteAt == null);

                    if (tracked == null)
                        continue;

                    await ValidateRouteAsync(tracked.CompanyId, tracked.RouteId);
                    await ValidateCompanyDriverAsync(tracked.CompanyId, tracked.CompanyDriverId);
                    var seatNumbers = await ValidateAndExtractVehicleSeatsAsync(tracked.CompanyId, tracked.CompanyVehicleId);
                    var res = await GenerateForTemplateCoreAsync(tracked, seatNumbers, tracked.CreatedBy);

                    totalGenerated += res.GeneratedCount;
                    succeededTemplates++;
                }
                catch (Exception ex)
                {
                    failedTemplates++;
                    _logger.LogError(
                        ex,
                        "Failed to auto-generate showtimes for BusScheduleTemplate {TemplateId} (Company {CompanyId}).",
                        item.Id,
                        item.CompanyId);
                }
            }

            if (totalGenerated > 0)
            {
                await _cacheService.IncrementVersionAsync(SearchCacheKeys.BusVersion);
            }

            _logger.LogInformation(
                "Recurring BusScheduleTemplate job completed: {Succeeded} succeeded, {Failed} failed, {Generated} showtimes created.",
                succeededTemplates,
                failedTemplates,
                totalGenerated);
        }

        private async Task<ScheduleGenerationResultDto> GenerateForTemplateCoreAsync(
            BusScheduleTemplate template,
            List<string> seatNumbers,
            Guid actorUserId)
        {
            ScheduleGenerationResultDto result = new()
            {
                TemplateId = template.Id
            };

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                await using var tx = await _context.Database.BeginTransactionAsync();

                var trackedTemplate = await _context.BusScheduleTemplates
                    .FirstOrDefaultAsync(x => x.Id == template.Id && x.DeleteAt == null)
                    ?? throw new AppException(404, "Bus schedule template not found");

                result = await GenerateWithinTransactionAsync(trackedTemplate, seatNumbers, actorUserId);

                await tx.CommitAsync();
            });

            return result;
        }

        private async Task<ScheduleGenerationResultDto> GenerateWithinTransactionAsync(
            BusScheduleTemplate template,
            List<string> seatNumbers,
            Guid actorUserId)
        {
            var (todayVn, timeNowVn) = GetCurrentVietnamDateAndTime();
            var (windowStart, windowEnd) = ComputeGenerationWindow(template, todayVn);
            var nowUtc = DateTime.UtcNow;

            var result = new ScheduleGenerationResultDto
            {
                TemplateId = template.Id,
                WindowStartDate = windowStart <= windowEnd ? windowStart : null,
                WindowEndDate = windowStart <= windowEnd ? windowEnd : null
            };

            if (!template.IsActive || windowStart > windowEnd)
            {
                template.LastGeneratedAtUtc = nowUtc;
                await _context.SaveChangesAsync();
                return result;
            }

            var excludedSet = ParseExcludedDatesSet(template.ExcludedDatesJson);

            var existingDates = (await _context.BusShowtimes
                .AsNoTracking()
                .Where(x => x.CompanyVehicleId == template.CompanyVehicleId
                         && x.DepartureTime == template.DepartureTime
                         && x.DepartureDate >= windowStart
                         && x.DepartureDate <= windowEnd
                         && x.DeleteAt == null)
                .Select(x => x.DepartureDate)
                .ToListAsync())
                .ToHashSet();

            var newShowtimes = new List<BusShowtime>();
            var newSeats = new List<Seat>();
            var newLogs = new List<ShowtimeLog>();

            for (var date = windowStart; date <= windowEnd; date = date.AddDays(1))
            {
                if (date == todayVn && template.DepartureTime <= timeNowVn)
                {
                    result.SkippedExcludedOrInactiveDayCount++;
                    continue;
                }

                int dayBit = 1 << (int)date.DayOfWeek;
                if ((template.DaysOfWeekMask & dayBit) == 0 || excludedSet.Contains(date))
                {
                    result.SkippedExcludedOrInactiveDayCount++;
                    continue;
                }

                if (existingDates.Contains(date))
                {
                    result.SkippedExistingOrConflictCount++;
                    continue;
                }

                var showtime = new BusShowtime
                {
                    Id = Guid.NewGuid(),
                    CompanyId = template.CompanyId,
                    CompanyVehicleId = template.CompanyVehicleId,
                    RouteId = template.RouteId,
                    CompanyDriverId = template.CompanyDriverId,
                    ScheduleTemplateId = template.Id,
                    DepartureDate = date,
                    DepartureTime = template.DepartureTime,
                    Price = template.Price,
                    Status = BusShowtimeStatus.Scheduled,
                    CreatedBy = actorUserId,
                    CreatedAt = nowUtc
                };

                newShowtimes.Add(showtime);
                newSeats.AddRange(_seatCreator.BuildSeatEntities(showtime.Id, seatNumbers));
                newLogs.Add(new ShowtimeLog
                {
                    Id = Guid.NewGuid(),
                    ShowtimeId = showtime.Id,
                    Action = "AUTO_GENERATE_TEMPLATE",
                    OldStatus = null,
                    NewStatus = BusShowtimeStatus.Scheduled,
                    CreatedBy = actorUserId,
                    CreatedAt = nowUtc
                });

                result.GeneratedCount++;
            }

            if (newShowtimes.Count > 0)
            {
                await _context.BusShowtimes.AddRangeAsync(newShowtimes);
                await _context.Seats.AddRangeAsync(newSeats);
                await _context.ShowtimeLogs.AddRangeAsync(newLogs);
            }

            template.LastGeneratedThroughDate = template.LastGeneratedThroughDate.HasValue && template.LastGeneratedThroughDate.Value > windowEnd
                ? template.LastGeneratedThroughDate
                : windowEnd;
            template.LastGeneratedAtUtc = nowUtc;

            await _context.SaveChangesAsync();
            return result;
        }

        private async Task<List<BusShowtime>> LoadFutureTemplateShowtimesAsync(
            Guid templateId,
            DateOnly todayVn,
            TimeOnly timeNowVn)
        {
            return await _context.BusShowtimes
                .Where(x => x.ScheduleTemplateId == templateId
                         && x.DeleteAt == null
                         && x.Status != BusShowtimeStatus.Cancelled
                         && (x.DepartureDate > todayVn
                             || (x.DepartureDate == todayVn && x.DepartureTime > timeNowVn)))
                .Include(x => x.Seats)
                .OrderBy(x => x.DepartureDate)
                .ThenBy(x => x.DepartureTime)
                .ToListAsync();
        }

        private async Task<HashSet<Guid>> GetSafeToMutateShowtimeIdsAsync(List<BusShowtime> futureShowtimes)
        {
            var safeIds = new HashSet<Guid>();
            if (futureShowtimes.Count == 0)
                return safeIds;

            var showtimeIds = futureShowtimes.Select(s => s.Id).ToList();
            var bookedShowtimeIds = (await _context.BusBookings
                .AsNoTracking()
                .Where(b => showtimeIds.Contains(b.ShowtimeId)
                         && b.DeleteAt == null
                         && (b.Status == BusBookingStatus.Paid
                             || b.Status == BusBookingStatus.Cash
                             || b.Status == BusBookingStatus.Holding))
                .Select(b => b.ShowtimeId)
                .Distinct()
                .ToListAsync())
                .ToHashSet();

            foreach (var showtime in futureShowtimes)
            {
                if (showtime.Status != BusShowtimeStatus.Scheduled)
                    continue;

                if (bookedShowtimeIds.Contains(showtime.Id))
                    continue;

                var activeSeats = showtime.Seats.Where(s => s.DeleteAt == null).ToList();
                if (activeSeats.Any(s => s.Status == SeatStatus.Booked || s.Status == SeatStatus.Holding))
                    continue;

                var seatNumbers = activeSeats.Select(s => s.SeatNumber).ToList();
                if (seatNumbers.Count > 0)
                {
                    var heldInRedis = await _seatHoldService.GetHeldSeatNumbersAsync(showtime.Id, seatNumbers);
                    if (heldInRedis.Count > 0)
                        continue;
                }

                safeIds.Add(showtime.Id);
            }

            return safeIds;
        }

        private void SoftDeleteShowtimeAndSeats(
            BusShowtime showtime,
            Guid actorUserId,
            DateTime nowUtc,
            string logAction)
        {
            showtime.DeleteAt = nowUtc;
            showtime.LastUpdateAt = nowUtc;

            foreach (var seat in showtime.Seats.Where(s => s.DeleteAt == null))
            {
                seat.DeleteAt = nowUtc;
                seat.LastUpdateAt = nowUtc;
                seat.LastUpdatedAt = nowUtc;
            }

            _context.ShowtimeLogs.Add(new ShowtimeLog
            {
                Id = Guid.NewGuid(),
                ShowtimeId = showtime.Id,
                Action = logAction,
                OldStatus = showtime.Status,
                NewStatus = showtime.Status,
                CreatedBy = actorUserId,
                CreatedAt = nowUtc
            });
        }

        private static bool IsDateValidForUpdatedTemplate(
            BusScheduleTemplate template,
            DateOnly date,
            DateOnly todayVn,
            TimeOnly timeNowVn,
            DateOnly windowStart,
            DateOnly windowEnd,
            HashSet<DateOnly> excludedSet)
        {
            if (date < template.EffectiveFrom)
                return false;

            if (template.EffectiveTo.HasValue && date > template.EffectiveTo.Value)
                return false;

            if (template.IsActive && (date < windowStart || date > windowEnd))
                return false;

            if (date == todayVn && template.DepartureTime <= timeNowVn)
                return false;

            int dayBit = 1 << (int)date.DayOfWeek;
            if ((template.DaysOfWeekMask & dayBit) == 0)
                return false;

            if (excludedSet.Contains(date))
                return false;

            return true;
        }

        private static (DateOnly WindowStart, DateOnly WindowEnd) ComputeGenerationWindow(
            BusScheduleTemplate template,
            DateOnly todayVn)
        {
            var windowStart = todayVn > template.EffectiveFrom ? todayVn : template.EffectiveFrom;
            var rollingEnd = todayVn.AddDays(template.AdvanceBookingDays);
            var windowEnd = template.EffectiveTo.HasValue && template.EffectiveTo.Value < rollingEnd
                ? template.EffectiveTo.Value
                : rollingEnd;

            return (windowStart, windowEnd);
        }

        private sealed class TemplateProjection
        {
            public Guid Id { get; init; }
            public Guid CompanyId { get; init; }
            public string Name { get; init; } = string.Empty;
            public Guid RouteId { get; init; }
            public string? RouteName { get; init; }
            public Guid CompanyVehicleId { get; init; }
            public string? PlateNumber { get; init; }
            public int? SeatCapacity { get; init; }
            public Guid CompanyDriverId { get; init; }
            public string? DriverName { get; init; }
            public TimeOnly DepartureTime { get; init; }
            public decimal Price { get; init; }
            public int DaysOfWeekMask { get; init; }
            public DateOnly EffectiveFrom { get; init; }
            public DateOnly? EffectiveTo { get; init; }
            public int AdvanceBookingDays { get; init; }
            public string? ExcludedDatesJson { get; init; }
            public bool IsActive { get; init; }
            public DateOnly? LastGeneratedThroughDate { get; init; }
            public DateTime? LastGeneratedAtUtc { get; init; }
            public DateTime CreatedAt { get; init; }
            public DateTime? LastUpdateAt { get; init; }
        }

        private IQueryable<TemplateProjection> QueryTemplateProjections(Guid companyId)
        {
            return _context.BusScheduleTemplates
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.DeleteAt == null)
                .Select(x => new TemplateProjection
                {
                    Id = x.Id,
                    CompanyId = x.CompanyId,
                    Name = x.Name,
                    RouteId = x.RouteId,
                    RouteName = x.Route.Name,
                    CompanyVehicleId = x.CompanyVehicleId,
                    PlateNumber = x.CompanyVehicle.PlateNumber,
                    SeatCapacity = x.CompanyVehicle.SeatCapacity,
                    CompanyDriverId = x.CompanyDriverId,
                    DriverName = x.CompanyDriver.User.FullName,
                    DepartureTime = x.DepartureTime,
                    Price = x.Price,
                    DaysOfWeekMask = x.DaysOfWeekMask,
                    EffectiveFrom = x.EffectiveFrom,
                    EffectiveTo = x.EffectiveTo,
                    AdvanceBookingDays = x.AdvanceBookingDays,
                    ExcludedDatesJson = x.ExcludedDatesJson,
                    IsActive = x.IsActive,
                    LastGeneratedThroughDate = x.LastGeneratedThroughDate,
                    LastGeneratedAtUtc = x.LastGeneratedAtUtc,
                    CreatedAt = x.CreatedAt,
                    LastUpdateAt = x.LastUpdateAt
                });
        }

        private async Task<BusScheduleTemplateResponseDto> BuildResponseByIdAsync(
            Guid id,
            Guid companyId,
            ScheduleGenerationResultDto? generationSummary)
        {
            var projection = await QueryTemplateProjections(companyId)
                .FirstOrDefaultAsync(x => x.Id == id);

            if (projection == null)
                throw new AppException(404, "Bus schedule template not found");

            var (todayVn, timeNowVn) = GetCurrentVietnamDateAndTime();
            var upcomingCount = await _context.BusShowtimes
                .AsNoTracking()
                .CountAsync(s => s.CompanyId == companyId
                              && s.ScheduleTemplateId == projection.Id
                              && s.DeleteAt == null
                              && s.Status != BusShowtimeStatus.Cancelled
                              && (s.DepartureDate > todayVn
                                  || (s.DepartureDate == todayVn && s.DepartureTime > timeNowVn)));

            return MapProjectionToResponseDto(projection, upcomingCount, generationSummary);
        }

        private static BusScheduleTemplateResponseDto MapProjectionToResponseDto(
            TemplateProjection entity,
            int upcomingCount,
            ScheduleGenerationResultDto? generationSummary)
        {
            return new BusScheduleTemplateResponseDto
            {
                Id = entity.Id,
                CompanyId = entity.CompanyId,
                Name = entity.Name,
                RouteId = entity.RouteId,
                RouteName = entity.RouteName ?? string.Empty,
                CompanyVehicleId = entity.CompanyVehicleId,
                PlateNumber = entity.PlateNumber ?? string.Empty,
                SeatCapacity = entity.SeatCapacity ?? 0,
                CompanyDriverId = entity.CompanyDriverId,
                DriverName = entity.DriverName ?? string.Empty,
                DepartureTime = entity.DepartureTime,
                Price = entity.Price,
                DaysOfWeek = ExpandDaysOfWeekMask(entity.DaysOfWeekMask),
                EffectiveFrom = entity.EffectiveFrom,
                EffectiveTo = entity.EffectiveTo,
                AdvanceBookingDays = entity.AdvanceBookingDays,
                ExcludedDates = ParseExcludedDatesList(entity.ExcludedDatesJson),
                IsActive = entity.IsActive,
                LastGeneratedThroughDate = entity.LastGeneratedThroughDate,
                LastGeneratedAtUtc = entity.LastGeneratedAtUtc,
                CreatedAt = entity.CreatedAt,
                LastUpdateAt = entity.LastUpdateAt,
                UpcomingGeneratedShowtimeCount = upcomingCount,
                GenerationSummary = generationSummary
            };
        }

        private async Task ValidateRouteAsync(Guid companyId, Guid routeId)
        {
            var routeExists = await _busRouteService.ExistsForCompanyAsync(routeId, companyId);
            if (!routeExists)
                throw new AppException(404, "Route not found for this company");
        }

        private async Task ValidateCompanyDriverAsync(Guid companyId, Guid companyDriverId)
        {
            var driverExists = await _context.CompanyDrivers.AnyAsync(x =>
                x.Id == companyDriverId &&
                x.CompanyId == companyId &&
                x.DeleteAt == null);

            if (!driverExists)
                throw new AppException(404, "Company driver not found for this company");
        }

        private async Task<List<string>> ValidateAndExtractVehicleSeatsAsync(Guid companyId, Guid companyVehicleId)
        {
            var seatLayoutJson = await _context.CompanyVehicles
                .AsNoTracking()
                .Where(x => x.CompanyVehicleId == companyVehicleId
                         && x.CompanyId == companyId
                         && x.DeleteAt == null)
                .Join(
                    _context.VehicleSeatLayouts.AsNoTracking().Where(x => x.DeleteAt == null),
                    companyVehicle => companyVehicle.SeatLayoutId,
                    seatLayout => seatLayout.Id,
                    (_, seatLayout) => seatLayout.LayoutJson)
                .FirstOrDefaultAsync();

            if (string.IsNullOrWhiteSpace(seatLayoutJson))
                throw new AppException(404, "Company vehicle or seat layout not found");

            return _seatCreator.ExtractSeatNumbers(seatLayoutJson);
        }

        private static string NormalizeAndValidateName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new AppException(400, "Schedule template name is required");

            var trimmed = name.Trim();
            if (trimmed.Length > 200)
                throw new AppException(400, "Schedule template name cannot exceed 200 characters");

            return trimmed;
        }

        private static void ValidatePriceAndWindow(
            decimal price,
            int advanceBookingDays,
            DateOnly effectiveFrom,
            DateOnly? effectiveTo)
        {
            if (price <= 0)
                throw new AppException(400, "Price must be greater than 0");

            if (advanceBookingDays < MinAdvanceBookingDays || advanceBookingDays > MaxAdvanceBookingDays)
                throw new AppException(400, $"AdvanceBookingDays must be between {MinAdvanceBookingDays} and {MaxAdvanceBookingDays}");

            if (effectiveFrom == default)
                throw new AppException(400, "EffectiveFrom is required");

            if (effectiveTo.HasValue && effectiveTo.Value < effectiveFrom)
                throw new AppException(400, "EffectiveTo must be greater than or equal to EffectiveFrom");
        }

        private static int BuildDaysOfWeekMask(List<int>? daysOfWeek, bool defaultAllDaysWhenNull)
        {
            if (daysOfWeek == null)
            {
                if (defaultAllDaysWhenNull)
                    return AllDaysMask;

                throw new AppException(400, "DaysOfWeek must contain at least one day (0 = Sunday .. 6 = Saturday)");
            }

            int mask = 0;
            foreach (var day in daysOfWeek)
            {
                if (day < 0 || day > 6)
                    throw new AppException(400, $"Invalid day of week '{day}'. Expected values between 0 (Sunday) and 6 (Saturday)");

                mask |= (1 << day);
            }

            if (mask == 0)
                throw new AppException(400, "DaysOfWeek must contain at least one day (0 = Sunday .. 6 = Saturday)");

            return mask;
        }

        private static List<int> ExpandDaysOfWeekMask(int mask)
        {
            var days = new List<int>(7);
            for (int day = 0; day <= 6; day++)
            {
                if ((mask & (1 << day)) != 0)
                {
                    days.Add(day);
                }
            }
            return days;
        }

        private static string? SerializeExcludedDates(List<DateOnly>? excludedDates)
        {
            if (excludedDates == null || excludedDates.Count == 0)
                return null;

            var normalized = excludedDates
                .Where(d => d != default)
                .Distinct()
                .OrderBy(d => d)
                .Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                .ToList();

            return normalized.Count == 0 ? null : JsonSerializer.Serialize(normalized);
        }

        private static List<DateOnly> ParseExcludedDatesList(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new List<DateOnly>();

            try
            {
                var raw = JsonSerializer.Deserialize<List<string>>(json);
                if (raw == null || raw.Count == 0)
                    return new List<DateOnly>();

                var parsed = new List<DateOnly>(raw.Count);
                foreach (var item in raw)
                {
                    if (DateOnly.TryParseExact(item, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    {
                        parsed.Add(d);
                    }
                }

                return parsed.Distinct().OrderBy(d => d).ToList();
            }
            catch
            {
                return new List<DateOnly>();
            }
        }

        private static HashSet<DateOnly> ParseExcludedDatesSet(string? json) =>
            ParseExcludedDatesList(json).ToHashSet();

        private static (DateOnly TodayVn, TimeOnly TimeNowVn) GetCurrentVietnamDateAndTime()
        {
            var nowVn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, VnTimeZone);
            return (DateOnly.FromDateTime(nowVn), TimeOnly.FromDateTime(nowVn));
        }

        private static TimeZoneInfo ResolveVietnamTimeZone()
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(
                    OperatingSystem.IsWindows() ? "SE Asia Standard Time" : "Asia/Ho_Chi_Minh");
            }
            catch
            {
                return TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "Vietnam Time", "Vietnam Time");
            }
        }
    }
}
