using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace AppGroupCar.Hubs
{
    public class PaymentHub : Hub
    {
        private readonly ILogger<PaymentHub> _logger;

        public PaymentHub(ILogger<PaymentHub> logger)
        {
            _logger = logger;
        }

        public async Task JoinPayment(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return;
            }

            var normalized = code.Trim().ToUpperInvariant();
            await Groups.AddToGroupAsync(Context.ConnectionId, $"payment-{normalized}");
            _logger.LogInformation("Client {ConnectionId} joined group payment-{Code}", Context.ConnectionId, normalized);
        }

        public async Task LeavePayment(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return;
            }

            var normalized = code.Trim().ToUpperInvariant();
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"payment-{normalized}");
            _logger.LogInformation("Client {ConnectionId} left group payment-{Code}", Context.ConnectionId, normalized);
        }

        public Task JoinPaymentCode(string code) => JoinPayment(code);

        public Task LeavePaymentCode(string code) => LeavePayment(code);

        public override async Task OnConnectedAsync()
        {
            _logger.LogInformation("Client connected to PaymentHub: {ConnectionId}", Context.ConnectionId);
            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            _logger.LogInformation(exception, "Client disconnected from PaymentHub: {ConnectionId}", Context.ConnectionId);
            await base.OnDisconnectedAsync(exception);
        }
    }
}
