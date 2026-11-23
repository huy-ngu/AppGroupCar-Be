using AppGroupCar.Entities.Bus;
using System.ComponentModel.DataAnnotations;

namespace AppGroupCar.DTO.RequestDTO.Bus.BookingRequest
{
    public class ConfirmBusBookingPaymentRequest
    {
        [Required]
        public BusBookingStatus Status { get; set; } = BusBookingStatus.Paid;
    }
}

