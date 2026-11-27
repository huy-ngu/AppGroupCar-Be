using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using AppGroupCar.Entities.Wallet;

namespace AppGroupCar.DTO.Wallet
{
    public class PayOrderRequestDto
    {
        [Required]
        public PaymentOrderType OrderType { get; set; }

        [Required]
        public Guid OrderId { get; set; }

        [Required]
        public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Wallet;
    }

    public class PayOrderResponseDto
    {
        public Guid PaymentId { get; set; }
        public string PaymentCode { get; set; } = string.Empty;
        public PaymentOrderType OrderType { get; set; }
        public Guid OrderId { get; set; }
        public PaymentMethod PaymentMethod { get; set; }
        public PaymentRecordStatus Status { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal WalletPaidAmount { get; set; }
        public decimal QrAmount { get; set; }
        public DepositQrResponseDto? QrTransferInfo { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public class PaymentStatusCheckResponseDto
    {
        public string Code { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public bool IsCompleted { get; set; }
        public PaymentOrderType? OrderType { get; set; }
        public Guid? OrderId { get; set; }
        public decimal Amount { get; set; }
        public DateTime? PaidAt { get; set; }
    }

    public class SePayWebhookPayloadDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("gateway")]
        public string? Gateway { get; set; }

        [JsonPropertyName("transactionDate")]
        public string? TransactionDate { get; set; }

        [JsonPropertyName("accountNumber")]
        public string? AccountNumber { get; set; }

        [JsonPropertyName("code")]
        public string? Code { get; set; }

        [JsonPropertyName("content")]
        public string? Content { get; set; }

        [JsonPropertyName("transferType")]
        public string TransferType { get; set; } = string.Empty;

        [JsonPropertyName("transferAmount")]
        public decimal TransferAmount { get; set; }

        [JsonPropertyName("accumulated")]
        public decimal? Accumulated { get; set; }

        [JsonPropertyName("subAccount")]
        public string? SubAccount { get; set; }

        [JsonPropertyName("referenceCode")]
        public string? ReferenceCode { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }
    }

    public class SePayWebhookResultDto
    {
        public bool Success { get; set; }
        public string ProcessStatus { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? MatchedCode { get; set; }
        public Guid? DepositId { get; set; }
        public Guid? PaymentId { get; set; }
    }

    public class SimulateSePayRequestDto
    {
        [Required]
        public string TransferCode { get; set; } = string.Empty;

        public decimal? Amount { get; set; }
    }
}
