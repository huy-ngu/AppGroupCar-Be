using AppGroupCar.DTO;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Entities.Wallet;

namespace AppGroupCar.Services.Wallet
{
    public interface IWalletService
    {
        Task<Entities.Wallet.Wallet> GetOrCreateUserWalletAsync(Guid userId);
        Task<Entities.Wallet.Wallet> GetOrCreateCompanyWalletAsync(Guid companyId);
        Task<Entities.Wallet.Wallet> GetOrCreatePlatformWalletAsync();
        Task<WalletSummaryResponseDto> GetUserWalletSummaryAsync(Guid userId);
        Task<WalletSummaryResponseDto> GetCompanyWalletSummaryAsync(Guid companyId, Guid requesterUserId);
        Task<WalletSummaryResponseDto> GetPlatformWalletSummaryAsync();
        Task<PagedResult<WalletTransactionResponseDto>> GetUserTransactionsAsync(Guid userId, int pageNumber, int pageSize);
        Task<PagedResult<WalletTransactionResponseDto>> GetCompanyTransactionsAsync(Guid companyId, Guid requesterUserId, int pageNumber, int pageSize);
        Task<DepositQrResponseDto> CreateTopUpDepositAsync(Guid userId, CreateTopUpDepositRequestDto dto);
        Task<Entities.Wallet.Wallet> CreditBalanceInTransactionAsync(Guid walletId, decimal amount, WalletTransactionType type, Guid referenceId, string referenceType, string description);
        Task<Entities.Wallet.Wallet> DebitBalanceInTransactionAsync(Guid walletId, decimal amount, WalletTransactionType type, Guid referenceId, string referenceType, string description);
    }
}
