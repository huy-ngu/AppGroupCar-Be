using AppGroupCar.DTO.Wallet;

namespace AppGroupCar.Services.Wallet
{
    public interface IPaymentOrchestratorService
    {
        Task<PayOrderResponseDto> PayOrderAsync(Guid payerUserId, PayOrderRequestDto dto);
        Task<PaymentStatusCheckResponseDto> GetPaymentOrDepositStatusByCodeAsync(Guid requesterUserId, string code);
        Task<SePayWebhookResultDto> ProcessSePayWebhookAsync(SePayWebhookPayloadDto payload, string? authorizationHeader, bool isSimulatedDev = false);
        Task<SePayWebhookResultDto> SimulateSePayWebhookAsync(SimulateSePayRequestDto dto);
    }
}
