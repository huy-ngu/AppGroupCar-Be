using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using AppGroupCar.Entities.Base;

namespace AppGroupCar.Entities.Bus
{
    [Table("BusScheduleTemplates")]
    public class BusScheduleTemplate : BaseEntity
    {
        [Required]
        public Guid CompanyId { get; set; }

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
        [Column(TypeName = "time")]
        public TimeOnly DepartureTime { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal Price { get; set; }

        /// <summary>
        /// Bitmask cho các thứ trong tuần: bit (1 &lt;&lt; (int)DayOfWeek), từ Sunday (0) đến Saturday (6).
        /// </summary>
        [Required]
        public int DaysOfWeekMask { get; set; }

        [Required]
        [Column(TypeName = "date")]
        public DateOnly EffectiveFrom { get; set; }

        [Column(TypeName = "date")]
        public DateOnly? EffectiveTo { get; set; }

        [Required]
        public int AdvanceBookingDays { get; set; } = 14;

        public string? ExcludedDatesJson { get; set; }

        [Required]
        public bool IsActive { get; set; } = true;

        [Column(TypeName = "date")]
        public DateOnly? LastGeneratedThroughDate { get; set; }

        public DateTime? LastGeneratedAtUtc { get; set; }

        [Required]
        public Guid CreatedBy { get; set; }

        // Navigation
        [ForeignKey(nameof(CompanyId))]
        public Company Company { get; set; } = null!;

        [ForeignKey(nameof(RouteId))]
        public BusRoute Route { get; set; } = null!;

        [ForeignKey(nameof(CompanyVehicleId))]
        public CompanyVehicle CompanyVehicle { get; set; } = null!;

        [ForeignKey(nameof(CompanyDriverId))]
        public CompanyDriver CompanyDriver { get; set; } = null!;

        public ICollection<BusShowtime> GeneratedShowtimes { get; set; } = new List<BusShowtime>();
    }
}
