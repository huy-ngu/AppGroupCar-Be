namespace AppGroupCar.DTO.ResponseDTO.Bus.SeatResponse
{
    public class SeatStatusChangedEvent
    {
        public Guid ShowtimeId { get; set; }
        public List<string> SeatNumbers { get; set; } = new();
        public string Status { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}
