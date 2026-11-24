using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace AppGroupCar.Hubs
{
    public class SeatHub : Hub
    {
        private readonly ILogger<SeatHub> _logger;

        public SeatHub(ILogger<SeatHub> logger)
        {
            _logger = logger;
        }

        public async Task JoinShowtime(string showtimeId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"showtime-{showtimeId}");
            _logger.LogInformation("Client {ConnectionId} joined group showtime-{ShowtimeId}", Context.ConnectionId, showtimeId);
        }

        public async Task LeaveShowtime(string showtimeId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"showtime-{showtimeId}");
            _logger.LogInformation("Client {ConnectionId} left group showtime-{ShowtimeId}", Context.ConnectionId, showtimeId);
        }

        public override async Task OnConnectedAsync()
        {
            _logger.LogInformation("Client connected to SeatHub: {ConnectionId}", Context.ConnectionId);
            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            _logger.LogInformation(exception, "Client disconnected from SeatHub: {ConnectionId}", Context.ConnectionId);
            await base.OnDisconnectedAsync(exception);
        }
    }
}
