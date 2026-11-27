using AppGroupCar.Entities.Base;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AppGroupCar.Entities.Wallet
{
    [Table("EscrowHolds")]
    public class EscrowHold : BaseEntity
    {
        [Required]
        public Guid PaymentId { get; set; }

        [Required]
        public PaymentOrderType OrderType { get; set; }

        [Required]
        public Guid OrderId { get; set; }

        [Required]
        public Guid PayerWalletId { get; set; }

        [Required]
        public Guid PayeeWalletId { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal GrossAmount { get; set; }

        [Required]
        [Column(TypeName = "decimal(5,4)")]
        public decimal PlatformFeeRate { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal PlatformFeeAmount { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal PayeeNetAmount { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal RefundedAmount { get; set; }

        [Required]
        public EscrowStatus Status { get; set; } = EscrowStatus.Held;

        public DateTime? ReleasedAt { get; set; }

        [MaxLength(500)]
        public string? Note { get; set; }

        [ForeignKey(nameof(PaymentId))]
        public Payment Payment { get; set; } = null!;

        [ForeignKey(nameof(PayerWalletId))]
        public Wallet PayerWallet { get; set; } = null!;

        [ForeignKey(nameof(PayeeWalletId))]
        public Wallet PayeeWallet { get; set; } = null!;
    }

    public enum EscrowStatus
    {
        Held = 1,
        Released = 2,
        RefundedFull = 3,
        RefundedPartial = 4
    }
}
