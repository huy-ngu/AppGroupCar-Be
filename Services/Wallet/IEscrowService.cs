using AppGroupCar.DTO.Wallet;
using AppGroupCar.Entities.Wallet;

namespace AppGroupCar.Services.Wallet
{
    public interface IEscrowService
    {
        Task<EscrowHold> CreateEscrowFromWalletInTransactionAsync(Payment payment, Guid payerWalletId, Guid payeeWalletId, string description);
        Task<EscrowHold?> ReleaseEscrowByOrderAsync(PaymentOrderType orderType, Guid orderId, string? note = null);
        Task<int> ReleaseAllBusShowtimeEscrowsAsync(Guid showtimeId);
        Task<EscrowHold?> RefundFullByProviderCancelAsync(PaymentOrderType orderType, Guid orderId, string reason);
        Task<int> RefundAllBusShowtimeEscrowsOnCancelAsync(Guid showtimeId, string reason);
        Task<EscrowRefundResultDto?> RefundByCustomerCancelAsync(PaymentOrderType orderType, Guid orderId, DateTime departureTimeUtc, string reason);
    }
}
