using AppGroupCar.DTO.ResponseDTO.Bus.SeatResponse;
using AppGroupCar.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace AppGroupCar.Services.Bus.SeatHoldServices
{
    public class SeatHoldExpirationWorker : BackgroundService
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

        private readonly ISeatHoldService _seatHoldService;
        private readonly IHubContext<SeatHub> _seatHubContext;
        private readonly ILogger<SeatHoldExpirationWorker> _logger;

        public SeatHoldExpirationWorker(
            ISeatHoldService seatHoldService,
            IHubContext<SeatHub> seatHubContext,
            ILogger<SeatHoldExpirationWorker> logger)
        {
            _seatHoldService = seatHoldService;
            _seatHubContext = seatHubContext;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("SeatHoldExpirationWorker started (interval: {IntervalSeconds}s).", PollInterval.TotalSeconds);

            using var timer = new PeriodicTimer(PollInterval);
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    try
                    {
                        var expiredHolds = await _seatHoldService.ProcessExpiredHoldsAsync();
                        foreach (var (showtimeId, releasedSeats) in expiredHolds)
                        {
                            if (releasedSeats == null || releasedSeats.Count == 0)
                            {
                                continue;
                            }

                            var statusEvent = new SeatStatusChangedEvent
                            {
                                ShowtimeId = showtimeId,
                                SeatNumbers = releasedSeats,
                                Status = "Available",
                                Timestamp = DateTime.UtcNow
                            };

                            await _seatHubContext.Clients
                                .Group($"showtime-{showtimeId}")
                                .SendAsync("SeatStatusChanged", statusEvent, stoppingToken);

                            _logger.LogInformation(
                                "Broadcasted Available status for {SeatCount} expired seat(s) on showtime {ShowtimeId}: {Seats}",
                                releasedSeats.Count,
                                showtimeId,
                                string.Join(", ", releasedSeats));
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error occurred while processing expired seat holds.");
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Graceful shutdown
            }

            _logger.LogInformation("SeatHoldExpirationWorker stopped.");
        }
    }
}
