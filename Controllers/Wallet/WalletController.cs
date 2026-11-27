using AppGroupCar.Data;
using AppGroupCar.DTO;
using AppGroupCar.DTO.ResponseDTO;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Exceptions;
using AppGroupCar.Helpers;
using AppGroupCar.Services.Wallet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AppGroupCar.Controllers.Wallet
{
    [ApiController]
    [Route("api/wallet")]
    [Authorize]
    public class WalletController : ControllerBase
    {
        private readonly IWalletService _walletService;
        private readonly IWithdrawService _withdrawService;
        private readonly ApplicationDbContext _context;

        public WalletController(
            IWalletService walletService,
            IWithdrawService withdrawService,
            ApplicationDbContext context)
        {
            _walletService = walletService;
            _withdrawService = withdrawService;
            _context = context;
        }

        private Guid GetUserId()
        {
            var userId = User.GetUserId();
            if (userId == null || userId == Guid.Empty)
                throw new AppException(401, "User not found in token");

            return userId.Value;
        }

        private async Task<Guid> ResolveAuthorizedCompanyIdAsync(Guid userId, Guid? requestedCompanyId = null)
        {
            var companyId = requestedCompanyId ?? User.GetCompanyId();

            if (companyId == null || companyId == Guid.Empty)
            {
                companyId = await _context.CompanyUsers
                    .AsNoTracking()
                    .Where(cu => cu.UserId == userId && cu.IsActive && cu.DeleteAt == null)
                    .OrderByDescending(cu => cu.JoinedAt)
                    .Select(cu => (Guid?)cu.CompanyId)
                    .FirstOrDefaultAsync();
            }

            if (companyId == null || companyId == Guid.Empty)
                throw new AppException(403, "Tài khoản không thuộc nhà xe nào đang hoạt động");

            var belongsToCompany = await _context.CompanyUsers
                .AsNoTracking()
                .AnyAsync(cu => cu.CompanyId == companyId.Value
                             && cu.UserId == userId
                             && cu.IsActive
                             && cu.DeleteAt == null);

            if (!belongsToCompany)
                throw new AppException(403, "Bạn không có quyền truy cập ví của nhà xe này");

            return companyId.Value;
        }

        [HttpGet("me")]
        public async Task<IActionResult> GetMyWallet()
        {
            var userId = GetUserId();
            var result = await _walletService.GetUserWalletSummaryAsync(userId);
            return Ok(new ApiResponse<WalletSummaryResponseDto> { Data = result });
        }

        [HttpGet("me/transactions")]
        public async Task<IActionResult> GetMyTransactions(
            [FromQuery] int pageNumber = 1,
            [FromQuery] int pageSize = 20)
        {
            var userId = GetUserId();
            var result = await _walletService.GetUserTransactionsAsync(userId, pageNumber, pageSize);
            return Ok(new ApiResponse<PagedResult<WalletTransactionResponseDto>> { Data = result });
        }

        [HttpPost("deposits")]
        public async Task<IActionResult> CreateTopUpDeposit([FromBody] CreateTopUpDepositRequestDto dto)
        {
            var userId = GetUserId();
            var result = await _walletService.CreateTopUpDepositAsync(userId, dto);
            return Ok(new ApiResponse<DepositQrResponseDto>
            {
                Code = 201,
                Message = "Tạo mã VietQR nạp ví thành công",
                Data = result
            });
        }

        [HttpPost("withdrawals")]
        public async Task<IActionResult> CreateUserWithdrawal([FromBody] CreateWithdrawRequestDto dto)
        {
            var userId = GetUserId();
            var result = await _withdrawService.CreateUserWithdrawAsync(userId, dto);
            return Ok(new ApiResponse<WithdrawResponseDto>
            {
                Code = 201,
                Message = "Tạo yêu cầu rút tiền thành công",
                Data = result
            });
        }

        [HttpGet("withdrawals/me")]
        public async Task<IActionResult> GetMyWithdrawals()
        {
            var userId = GetUserId();
            var result = await _withdrawService.GetMyWithdrawalsAsync(userId);
            return Ok(new ApiResponse<List<WithdrawResponseDto>> { Data = result });
        }

        [HttpGet("company")]
        [Authorize(Roles = "ADMIN_COMPANY")]
        public async Task<IActionResult> GetCompanyWallet([FromQuery] Guid? companyId = null)
        {
            var userId = GetUserId();
            var resolvedCompanyId = await ResolveAuthorizedCompanyIdAsync(userId, companyId);
            var result = await _walletService.GetCompanyWalletSummaryAsync(resolvedCompanyId, userId);
            return Ok(new ApiResponse<WalletSummaryResponseDto> { Data = result });
        }

        [HttpGet("company/transactions")]
        [Authorize(Roles = "ADMIN_COMPANY")]
        public async Task<IActionResult> GetCompanyTransactions(
            [FromQuery] Guid? companyId = null,
            [FromQuery] int pageNumber = 1,
            [FromQuery] int pageSize = 20)
        {
            var userId = GetUserId();
            var resolvedCompanyId = await ResolveAuthorizedCompanyIdAsync(userId, companyId);
            var result = await _walletService.GetCompanyTransactionsAsync(resolvedCompanyId, userId, pageNumber, pageSize);
            return Ok(new ApiResponse<PagedResult<WalletTransactionResponseDto>> { Data = result });
        }

        [HttpPost("company/withdrawals")]
        [Authorize(Roles = "ADMIN_COMPANY")]
        public async Task<IActionResult> CreateCompanyWithdrawal(
            [FromBody] CreateWithdrawRequestDto dto,
            [FromQuery] Guid? companyId = null)
        {
            var userId = GetUserId();
            var resolvedCompanyId = await ResolveAuthorizedCompanyIdAsync(userId, companyId);
            var result = await _withdrawService.CreateCompanyWithdrawAsync(resolvedCompanyId, userId, dto);
            return Ok(new ApiResponse<WithdrawResponseDto>
            {
                Code = 201,
                Message = "Tạo yêu cầu rút tiền nhà xe thành công",
                Data = result
            });
        }

        [HttpGet("company/withdrawals")]
        [Authorize(Roles = "ADMIN_COMPANY")]
        public async Task<IActionResult> GetCompanyWithdrawals([FromQuery] Guid? companyId = null)
        {
            var userId = GetUserId();
            var resolvedCompanyId = await ResolveAuthorizedCompanyIdAsync(userId, companyId);
            var result = await _withdrawService.GetCompanyWithdrawalsAsync(resolvedCompanyId, userId);
            return Ok(new ApiResponse<List<WithdrawResponseDto>> { Data = result });
        }
    }
}
