using AppGroupCar.DTO;
using AppGroupCar.DTO.ResponseDTO;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Entities.Wallet;
using AppGroupCar.Exceptions;
using AppGroupCar.Helpers;
using AppGroupCar.Services.Wallet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AppGroupCar.Controllers.Wallet
{
    [ApiController]
    [Route("api/admin/wallet")]
    [Authorize(Roles = "Admin")]
    public class AdminWalletController : ControllerBase
    {
        private readonly IWalletService _walletService;
        private readonly IWithdrawService _withdrawService;

        public AdminWalletController(
            IWalletService walletService,
            IWithdrawService withdrawService)
        {
            _walletService = walletService;
            _withdrawService = withdrawService;
        }

        private Guid GetAdminUserId()
        {
            var userId = User.GetUserId();
            if (userId == null || userId == Guid.Empty)
                throw new AppException(401, "Admin user not found in token");

            return userId.Value;
        }

        [HttpGet("platform-summary")]
        public async Task<IActionResult> GetPlatformSummary()
        {
            var result = await _walletService.GetPlatformWalletSummaryAsync();
            return Ok(new ApiResponse<WalletSummaryResponseDto> { Data = result });
        }

        [HttpGet("withdrawals")]
        public async Task<IActionResult> GetWithdrawals(
            [FromQuery] WithdrawStatus? status = null,
            [FromQuery] int pageNumber = 1,
            [FromQuery] int pageSize = 20)
        {
            var result = await _withdrawService.GetAllWithdrawalsForAdminAsync(status, pageNumber, pageSize);
            return Ok(new ApiResponse<PagedResult<AdminWithdrawResponseDto>> { Data = result });
        }

        [HttpPost("withdrawals/{id:guid}/approve")]
        public async Task<IActionResult> ApproveWithdrawal(Guid id, [FromBody] ApproveWithdrawRequestDto dto)
        {
            var adminId = GetAdminUserId();
            var result = await _withdrawService.ApproveAndMarkPaidAsync(adminId, id, dto ?? new ApproveWithdrawRequestDto());
            return Ok(new ApiResponse<AdminWithdrawResponseDto>
            {
                Message = "Đã duyệt và xác nhận chuyển khoản rút tiền thành công",
                Data = result
            });
        }

        [HttpPost("withdrawals/{id:guid}/reject")]
        public async Task<IActionResult> RejectWithdrawal(Guid id, [FromBody] RejectWithdrawRequestDto dto)
        {
            var adminId = GetAdminUserId();
            var result = await _withdrawService.RejectWithdrawAsync(adminId, id, dto);
            return Ok(new ApiResponse<AdminWithdrawResponseDto>
            {
                Message = "Đã từ chối yêu cầu rút tiền và hoàn lại số dư khả dụng",
                Data = result
            });
        }
    }
}
