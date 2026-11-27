using AppGroupCar.DTO.ResponseDTO;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Exceptions;
using AppGroupCar.Helpers;
using AppGroupCar.Services.Wallet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AppGroupCar.Controllers.Wallet
{
    [ApiController]
    [Route("api/payments")]
    [Authorize]
    public class PaymentController : ControllerBase
    {
        private readonly IPaymentOrchestratorService _paymentOrchestratorService;

        public PaymentController(IPaymentOrchestratorService paymentOrchestratorService)
        {
            _paymentOrchestratorService = paymentOrchestratorService;
        }

        private Guid GetUserId()
        {
            var userId = User.GetUserId();
            if (userId == null || userId == Guid.Empty)
                throw new AppException(401, "User not found in token");

            return userId.Value;
        }

        [HttpPost("orders")]
        public async Task<IActionResult> PayOrder([FromBody] PayOrderRequestDto dto)
        {
            var userId = GetUserId();
            var result = await _paymentOrchestratorService.PayOrderAsync(userId, dto);
            return Ok(new ApiResponse<PayOrderResponseDto>
            {
                Message = result.Message,
                Data = result
            });
        }

        [HttpGet("{code}/status")]
        public async Task<IActionResult> GetPaymentStatus(string code)
        {
            var userId = GetUserId();
            var result = await _paymentOrchestratorService.GetPaymentOrDepositStatusByCodeAsync(userId, code);
            return Ok(new ApiResponse<PaymentStatusCheckResponseDto> { Data = result });
        }
    }
}
