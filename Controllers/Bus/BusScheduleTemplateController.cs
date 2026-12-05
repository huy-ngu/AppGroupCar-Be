using AppGroupCar.DTO.Bus;
using AppGroupCar.DTO.ResponseDTO;
using AppGroupCar.Exceptions;
using AppGroupCar.Helpers;
using AppGroupCar.Services.Bus.ScheduleTemplateServices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AppGroupCar.Controllers.Bus
{
    [ApiController]
    [Route("bus-schedule-templates")]
    [Authorize(Roles = "ADMIN_COMPANY")]
    public class BusScheduleTemplateController : ControllerBase
    {
        private readonly IBusScheduleTemplateService _service;

        public BusScheduleTemplateController(IBusScheduleTemplateService service)
        {
            _service = service;
        }

        private Guid GetCompanyId()
        {
            var companyId = User.GetCompanyId();
            if (companyId == null)
                throw new AppException(401, "Company not found in token");

            return companyId.Value;
        }

        private Guid GetUserId()
        {
            var userId = User.GetUserId();
            if (userId == null)
                throw new AppException(401, "User not found in token");

            return userId.Value;
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateBusScheduleTemplateRequest dto)
        {
            var companyId = GetCompanyId();
            var userId = GetUserId();

            var result = await _service.CreateAsync(companyId, userId, dto);
            return Ok(new ApiResponse<BusScheduleTemplateResponseDto> { Data = result });
        }

        [HttpGet]
        public async Task<IActionResult> GetByCompany()
        {
            var companyId = GetCompanyId();
            var result = await _service.GetByCompanyAsync(companyId);

            return Ok(new ApiResponse<List<BusScheduleTemplateResponseDto>> { Data = result });
        }

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> GetById(Guid id)
        {
            var companyId = GetCompanyId();
            var result = await _service.GetByIdAsync(id, companyId);

            return Ok(new ApiResponse<BusScheduleTemplateResponseDto> { Data = result });
        }

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Update(
            Guid id,
            [FromBody] UpdateBusScheduleTemplateRequest dto)
        {
            var companyId = GetCompanyId();
            var userId = GetUserId();

            var result = await _service.UpdateAsync(id, companyId, userId, dto);
            return Ok(new ApiResponse<BusScheduleTemplateResponseDto> { Data = result });
        }

        [HttpPatch("{id:guid}/status")]
        public async Task<IActionResult> ToggleStatus(
            Guid id,
            [FromBody] ToggleScheduleTemplateStatusRequest dto)
        {
            var companyId = GetCompanyId();
            var userId = GetUserId();

            var result = await _service.ToggleStatusAsync(id, companyId, userId, dto);
            return Ok(new ApiResponse<BusScheduleTemplateResponseDto> { Data = result });
        }

        [HttpPost("{id:guid}/generate-now")]
        public async Task<IActionResult> GenerateNow(Guid id)
        {
            var companyId = GetCompanyId();
            var userId = GetUserId();

            var result = await _service.GenerateNowAsync(id, companyId, userId);
            return Ok(new ApiResponse<BusScheduleTemplateResponseDto> { Data = result });
        }

        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete(
            Guid id,
            [FromQuery] bool revokeUnbookedFutureShowtimes = true)
        {
            var companyId = GetCompanyId();
            var userId = GetUserId();

            var summary = await _service.DeleteAsync(id, companyId, userId, revokeUnbookedFutureShowtimes);
            return Ok(new ApiResponse<ScheduleGenerationResultDto> { Data = summary });
        }
    }
}
