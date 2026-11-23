using AppGroupCar.Entities.Bus;
using System.ComponentModel.DataAnnotations;

namespace AppGroupCar.DTO.RequestDTO.Bus.BookingRequest
{
    public class CreateBusBookingRequest
    {
        [Required]
        public Guid ShowtimeId { get; set; }

        [Required]
        public Guid PickupLocationId { get; set; }

        [Required]
        public Guid DropoffLocationId { get; set; }

        public BusBookingStatus Status { get; set; } = BusBookingStatus.Holding;

        [Required]
        [MinLength(1)]
        public List<string> SeatNumbers { get; set; } = new();
    }
}
