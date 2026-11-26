namespace AppGroupCar.Services.Bus.SeatHoldServices
{
    public interface ISeatHoldService
    {
        Task<AcquireSeatHoldResult> AcquireHoldAsync(SeatHoldSession newSession);
        Task<SeatHoldSession?> GetActiveHoldAsync(Guid holdId);
        Task<List<SeatHoldSession>> GetActiveHoldsByUserAsync(Guid userId);
        Task<HashSet<string>> GetHeldSeatNumbersAsync(Guid showtimeId, IEnumerable<string> seatNumbers);
        Task<SeatHoldSession?> ReleaseHoldAsync(Guid holdId);
        Task<bool> TryLockForPaymentAsync(Guid holdId);
        Task UnlockPaymentAsync(Guid holdId);
        Task<List<(Guid ShowtimeId, List<string> ReleasedSeats)>> ProcessExpiredHoldsAsync();
    }
}
