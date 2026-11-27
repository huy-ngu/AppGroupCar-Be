using AppGroupCar.Entities.Base;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AppGroupCar.Entities.Wallet
{
    [Table("SePayWebhookLogs")]
    public class SePayWebhookLog : BaseEntity
    {
        [Required]
        public long SePayTransactionId { get; set; }

        [MaxLength(64)]
        public string? Gateway { get; set; }

        [MaxLength(64)]
        public string? TransactionDate { get; set; }

        [MaxLength(64)]
        public string? AccountNumber { get; set; }

        [Required]
        [MaxLength(16)]
        public string TransferType { get; set; } = string.Empty;

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal TransferAmount { get; set; }

        [MaxLength(1000)]
        public string? Content { get; set; }

        [MaxLength(64)]
        public string? MatchedCode { get; set; }

        [MaxLength(128)]
        public string? ReferenceCode { get; set; }

        [Required]
        public string RawPayload { get; set; } = string.Empty;

        [Required]
        [MaxLength(64)]
        public string ProcessStatus { get; set; } = string.Empty;

        [MaxLength(500)]
        public string? ProcessNote { get; set; }
    }
}
