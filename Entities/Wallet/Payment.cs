using AppGroupCar.Entities.Base;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AppGroupCar.Entities.Wallet
{
    [Table("Payments")]
    public class Payment : BaseEntity
    {
        [Required]
        public Guid BookingId { get; set; }

        [Required]
        public PaymentOrderType OrderType { get; set; } = PaymentOrderType.BusBooking;

        [Required]
        public Guid PayerUserId { get; set; }

        [Required]
        [MaxLength(64)]
        public string Code { get; set; } = string.Empty;

        [Required]
        public PaymentMethod PaymentMethod { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal Amount { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal WalletPaidAmount { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal QrAmount { get; set; }

        [Required]
        public PaymentRecordStatus Status { get; set; } = PaymentRecordStatus.Pending;

        public DateTime? PaidAt { get; set; }

        public DateTime? ExpiredAt { get; set; }
    }

    public enum PaymentOrderType
    {
        BusBooking = 1,
        SharedRideBooking = 2,
        TruckShipment = 3
    }

    public enum PaymentMethod
    {
        Wallet = 1,
        VietQr = 2,
        WalletAndVietQr = 3
    }

    public enum PaymentRecordStatus
    {
        Pending = 1,
        Succeeded = 2,
        Failed = 3,
        Cancelled = 4,
        Refunded = 5
    }
}
