using AppGroupCar.DTO.ResponseDTO;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Services.Wallet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AppGroupCar.Controllers.Wallet
{
    [ApiController]
    [Route("api/webhooks/sepay")]
    public class WebhookController : ControllerBase
    {
        private readonly IPaymentOrchestratorService _paymentOrchestratorService;

        public WebhookController(IPaymentOrchestratorService paymentOrchestratorService)
        {
            _paymentOrchestratorService = paymentOrchestratorService;
        }

        [HttpPost("")]
        [AllowAnonymous]
        public async Task<IActionResult> ReceiveSePayWebhook([FromBody] SePayWebhookPayloadDto payload)
        {
            var authHeader = Request.Headers.Authorization.ToString();
            var result = await _paymentOrchestratorService.ProcessSePayWebhookAsync(payload, authHeader, isSimulatedDev: false);
            return Ok(new ApiResponse<SePayWebhookResultDto>
            {
                Message = result.Message,
                Data = result
            });
        }

        [HttpPost("simulate-dev")]
        [AllowAnonymous]
        public async Task<IActionResult> SimulateDevWebhook([FromBody] SimulateSePayRequestDto dto)
        {
            var result = await _paymentOrchestratorService.SimulateSePayWebhookAsync(dto);
            return Ok(new ApiResponse<SePayWebhookResultDto>
            {
                Message = result.Message,
                Data = result
            });
        }
    }
}
