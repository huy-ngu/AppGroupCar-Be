using AppGroupCar.Entities.Base;
using AppGroupCar.Entities.Bus;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AppGroupCar.Entities.Wallet
{
    [Table("Wallets")]
    public class Wallet : BaseEntity
    {
        [Required]
        public WalletOwnerType OwnerType { get; set; } = WalletOwnerType.User;

        public Guid? UserId { get; set; }

        public Guid? CompanyId { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal Balance { get; private set; } = 0;

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal FrozenBalance { get; private set; } = 0;

        [Required]
        public WalletStatus Status { get; set; } = WalletStatus.Active;

        [Timestamp]
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();

        [ForeignKey(nameof(UserId))]
        public ApplicationUser? User { get; set; }

        [ForeignKey(nameof(CompanyId))]
        public Company? Company { get; set; }

        public ICollection<Deposit> Deposits { get; set; } = new List<Deposit>();
        public ICollection<Withdraw> Withdrawals { get; set; } = new List<Withdraw>();
        public ICollection<WalletTransaction> Transactions { get; set; } = new List<WalletTransaction>();

        public void ApplyBalance(decimal balanceAfter)
        {
            if (balanceAfter < 0)
            {
                throw new InvalidOperationException("Wallet balance cannot be negative.");
            }

            Balance = balanceAfter;
            LastUpdateAt = DateTime.UtcNow;
        }

        public void ApplyFrozenBalance(decimal frozenAfter)
        {
            if (frozenAfter < 0)
            {
                throw new InvalidOperationException("Wallet frozen balance cannot be negative.");
            }

            FrozenBalance = frozenAfter;
            LastUpdateAt = DateTime.UtcNow;
        }
    }

    public enum WalletOwnerType
    {
        User = 1,
        Company = 2,
        Platform = 3
    }

    public enum WalletStatus
    {
        Active = 1,
        Locked = 2,
        Closed = 3
    }
}
