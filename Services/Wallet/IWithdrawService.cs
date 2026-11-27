using AppGroupCar.DTO;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Entities.Wallet;

namespace AppGroupCar.Services.Wallet
{
    public interface IWithdrawService
    {
        Task<WithdrawResponseDto> CreateUserWithdrawAsync(Guid userId, CreateWithdrawRequestDto dto);
        Task<WithdrawResponseDto> CreateCompanyWithdrawAsync(Guid companyId, Guid requesterUserId, CreateWithdrawRequestDto dto);
        Task<List<WithdrawResponseDto>> GetMyWithdrawalsAsync(Guid userId);
        Task<List<WithdrawResponseDto>> GetCompanyWithdrawalsAsync(Guid companyId, Guid requesterUserId);
        Task<PagedResult<AdminWithdrawResponseDto>> GetAllWithdrawalsForAdminAsync(WithdrawStatus? status, int pageNumber, int pageSize);
        Task<AdminWithdrawResponseDto> ApproveAndMarkPaidAsync(Guid adminUserId, Guid withdrawId, ApproveWithdrawRequestDto dto);
        Task<AdminWithdrawResponseDto> RejectWithdrawAsync(Guid adminUserId, Guid withdrawId, RejectWithdrawRequestDto dto);
    }
}
