using System.ComponentModel.DataAnnotations;

namespace AppGroupCar.DTO.Bus
{
    public class CreateBusScheduleTemplateRequest
    {
        [Required]
        [MaxLength(200)]
        public string Name { get; set; } = string.Empty;

        [Required]
        public Guid RouteId { get; set; }

        [Required]
        public Guid CompanyVehicleId { get; set; }

        [Required]
        public Guid CompanyDriverId { get; set; }

        [Required]
        public TimeOnly DepartureTime { get; set; }

        [Range(0.01, double.MaxValue)]
        public decimal Price { get; set; }

        /// <summary>
        /// Danh sách các thứ trong tuần từ 0 (Chủ nhật) đến 6 (Thứ bảy).
        /// Nếu để null sẽ mặc định chạy cả 7 ngày [0, 1, 2, 3, 4, 5, 6].
        /// </summary>
        public List<int>? DaysOfWeek { get; set; }

        [Required]
        public DateOnly EffectiveFrom { get; set; }

        public DateOnly? EffectiveTo { get; set; }

        [Range(1, 60)]
        public int AdvanceBookingDays { get; set; } = 14;

        public List<DateOnly>? ExcludedDates { get; set; }

        public bool IsActive { get; set; } = true;
    }

    public class UpdateBusScheduleTemplateRequest
    {
        [MaxLength(200)]
        public string? Name { get; set; }

        public Guid? RouteId { get; set; }

        public Guid? CompanyVehicleId { get; set; }

        public Guid? CompanyDriverId { get; set; }

        public TimeOnly? DepartureTime { get; set; }

        [Range(0.01, double.MaxValue)]
        public decimal? Price { get; set; }

        public List<int>? DaysOfWeek { get; set; }

        public DateOnly? EffectiveFrom { get; set; }

        public DateOnly? EffectiveTo { get; set; }

        /// <summary>
        /// Đặt true nếu muốn xóa ngày kết thúc (chuyển về chạy vô thời hạn EffectiveTo = null).
        /// </summary>
        public bool ClearEffectiveTo { get; set; } = false;

        [Range(1, 60)]
        public int? AdvanceBookingDays { get; set; }

        public List<DateOnly>? ExcludedDates { get; set; }

        public bool ApplyToUnbookedFutureShowtimes { get; set; } = true;
    }

    public class ToggleScheduleTemplateStatusRequest
    {
        [Required]
        public bool IsActive { get; set; }

        public bool RevokeUnbookedFutureShowtimes { get; set; } = true;
    }

    public class ScheduleGenerationResultDto
    {
        public Guid TemplateId { get; set; }
        public DateOnly? WindowStartDate { get; set; }
        public DateOnly? WindowEndDate { get; set; }
        public int GeneratedCount { get; set; }
        public int SkippedExistingOrConflictCount { get; set; }
        public int SkippedExcludedOrInactiveDayCount { get; set; }
        public int UpdatedFutureShowtimesCount { get; set; }
        public int RevokedFutureShowtimesCount { get; set; }
        public int ProtectedBookedShowtimesCount { get; set; }
    }

    public class BusScheduleTemplateResponseDto
    {
        public Guid Id { get; set; }
        public Guid CompanyId { get; set; }
        public string Name { get; set; } = string.Empty;

        public Guid RouteId { get; set; }
        public string RouteName { get; set; } = string.Empty;

        public Guid CompanyVehicleId { get; set; }
        public string PlateNumber { get; set; } = string.Empty;
        public int SeatCapacity { get; set; }

        public Guid CompanyDriverId { get; set; }
        public string DriverName { get; set; } = string.Empty;

        public TimeOnly DepartureTime { get; set; }
        public decimal Price { get; set; }
        public List<int> DaysOfWeek { get; set; } = new();
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public int AdvanceBookingDays { get; set; }
        public List<DateOnly> ExcludedDates { get; set; } = new();
        public bool IsActive { get; set; }

        public DateOnly? LastGeneratedThroughDate { get; set; }
        public DateTime? LastGeneratedAtUtc { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? LastUpdateAt { get; set; }

        public int UpcomingGeneratedShowtimeCount { get; set; }
        public ScheduleGenerationResultDto? GenerationSummary { get; set; }
    }
}
