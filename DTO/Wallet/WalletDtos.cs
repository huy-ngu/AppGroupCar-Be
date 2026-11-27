using AppGroupCar.Entities.Wallet;

namespace AppGroupCar.DTO.Wallet
{
    public class WalletSummaryResponseDto
    {
        public Guid WalletId { get; set; }
        public WalletOwnerType OwnerType { get; set; }
        public Guid? UserId { get; set; }
        public Guid? CompanyId { get; set; }
        public decimal Balance { get; set; }
        public decimal FrozenBalance { get; set; }
        public decimal PendingEscrowIncoming { get; set; }
        public decimal PendingEscrowOutgoing { get; set; }
        public WalletStatus Status { get; set; }
    }

    public class WalletTransactionResponseDto
    {
        public Guid Id { get; set; }
        public WalletTransactionType Type { get; set; }
        public string TypeName { get; set; } = string.Empty;
        public WalletTransactionStatus Status { get; set; }
        public decimal Amount { get; set; }
        public decimal BalanceBefore { get; set; }
        public decimal BalanceAfter { get; set; }
        public Guid ReferenceId { get; set; }
        public string? ReferenceType { get; set; }
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class CreateTopUpDepositRequestDto
    {
        public decimal Amount { get; set; }
    }

    public class DepositQrResponseDto
    {
        public Guid DepositId { get; set; }
        public string Code { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string BankCode { get; set; } = string.Empty;
        public string BankName { get; set; } = string.Empty;
        public string AccountNumber { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string QrImageUrl { get; set; } = string.Empty;
        public DateTime? ExpiredAt { get; set; }
        public DepositStatus Status { get; set; }
    }

    public class EscrowRefundResultDto
    {
        public Guid EscrowId { get; set; }
        public PaymentOrderType OrderType { get; set; }
        public Guid OrderId { get; set; }
        public decimal GrossAmount { get; set; }
        public decimal CustomerRefundAmount { get; set; }
        public decimal ProviderCompensationAmount { get; set; }
        public EscrowStatus Status { get; set; }
    }

    public class CreateWithdrawRequestDto
    {
        public decimal Amount { get; set; }
        public string BankCode { get; set; } = string.Empty;
        public string BankName { get; set; } = string.Empty;
        public string BankAcc { get; set; } = string.Empty;
        public string AccName { get; set; } = string.Empty;
        public string? Note { get; set; }
    }

    public class WithdrawResponseDto
    {
        public Guid Id { get; set; }
        public Guid WalletId { get; set; }
        public decimal Amount { get; set; }
        public string BankCode { get; set; } = string.Empty;
        public string BankName { get; set; } = string.Empty;
        public string BankAcc { get; set; } = string.Empty;
        public string AccName { get; set; } = string.Empty;
        public WithdrawStatus Status { get; set; }
        public string StatusName { get; set; } = string.Empty;
        public string? Note { get; set; }
        public string? RejectReason { get; set; }
        public string? TransferReference { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ProcessedAt { get; set; }
    }

    public class AdminWithdrawResponseDto : WithdrawResponseDto
    {
        public WalletOwnerType OwnerType { get; set; }
        public Guid? OwnerId { get; set; }
        public string OwnerName { get; set; } = string.Empty;
        public string AdminVietQrUrl { get; set; } = string.Empty;
    }

    public class ApproveWithdrawRequestDto
    {
        public string? TransferReference { get; set; }
        public string? Note { get; set; }
    }

    public class RejectWithdrawRequestDto
    {
        public string Reason { get; set; } = string.Empty;
    }
}
