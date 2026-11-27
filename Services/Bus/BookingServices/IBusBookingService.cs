using AppGroupCar.DTO.RequestDTO.Bus.BookingRequest;
using AppGroupCar.DTO.ResponseDTO.Bus.BookingResponse;

namespace AppGroupCar.Services.Bus.BookingServices
{
    public interface IBusBookingService
    {
        Task<BusBookingResponseDto> CreateAsync(Guid userId, CreateBusBookingRequest dto);
        Task<List<BusBookingResponseDto>> GetMyBookingsAsync(Guid userId);
        Task<BusBookingResponseDto> GetByIdAsync(Guid bookingId, Guid userId);
        Task<BusBookingDetailResponseDto> GetDetailAsync(Guid bookingId, Guid userId);
        Task<BusBookingResponseDto> CancelBookingAsync(Guid bookingId, Guid userId);
        Task<BusBookingResponseDto> ConfirmPaymentAsync(Guid bookingId, Guid userId, ConfirmBusBookingPaymentRequest dto);
        Task<BusBookingResponseDto> FinalizePaidHoldFromEscrowAsync(Guid holdId, Guid payerUserId);
    }
}
