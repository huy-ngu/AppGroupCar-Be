using AppGroupCar.DTO.Bus;

namespace AppGroupCar.Services.Bus.ScheduleTemplateServices
{
    public interface IBusScheduleTemplateService
    {
        Task<BusScheduleTemplateResponseDto> CreateAsync(
            Guid companyId,
            Guid userId,
            CreateBusScheduleTemplateRequest dto);

        Task<List<BusScheduleTemplateResponseDto>> GetByCompanyAsync(Guid companyId);

        Task<BusScheduleTemplateResponseDto> GetByIdAsync(Guid id, Guid companyId);

        Task<BusScheduleTemplateResponseDto> UpdateAsync(
            Guid id,
            Guid companyId,
            Guid userId,
            UpdateBusScheduleTemplateRequest dto);

        Task<BusScheduleTemplateResponseDto> ToggleStatusAsync(
            Guid id,
            Guid companyId,
            Guid userId,
            ToggleScheduleTemplateStatusRequest dto);

        Task<BusScheduleTemplateResponseDto> GenerateNowAsync(
            Guid id,
            Guid companyId,
            Guid userId);

        Task<ScheduleGenerationResultDto> DeleteAsync(
            Guid id,
            Guid companyId,
            Guid userId,
            bool revokeUnbookedFutureShowtimes = true);

        /// <summary>
        /// Chạy định kỳ mỗi đêm bởi Hangfire để sinh cuốn chiếu các chuyến xe trong cửa sổ AdvanceBookingDays.
        /// </summary>
        Task GenerateAllActiveTemplatesAsync();
    }
}
