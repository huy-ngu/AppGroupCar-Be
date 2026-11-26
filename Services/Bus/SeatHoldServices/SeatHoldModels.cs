namespace AppGroupCar.Services.Bus.SeatHoldServices
{
    public class HeldSeatItem
    {
        public Guid SeatId { get; set; }
        public string SeatNumber { get; set; } = string.Empty;
        public string TicketCode { get; set; } = string.Empty;
    }

    public class SeatHoldSession
    {
        public Guid HoldId { get; set; }
        public Guid ShowtimeId { get; set; }
        public Guid UserId { get; set; }
        public Guid PickupLocationId { get; set; }
        public Guid DropoffLocationId { get; set; }
        public decimal TotalPrice { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime ExpireAtUtc { get; set; }
        public List<HeldSeatItem> Seats { get; set; } = new();
    }

    public class AcquireSeatHoldResult
    {
        public bool Succeeded { get; set; }
        public List<string> ConflictingSeats { get; set; } = new();
        public List<string> ReleasedPreviousSeats { get; set; } = new();
        public SeatHoldSession? Session { get; set; }
    }
}
