using AppGroupCar.Data;
using AppGroupCar.DTO;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Entities.Wallet;
using AppGroupCar.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AppGroupCar.Services.Wallet
{
    public class WithdrawService : IWithdrawService
    {
        private readonly ApplicationDbContext _context;
        private readonly IWalletService _walletService;
        private readonly ILogger<WithdrawService> _logger;

        public WithdrawService(
            ApplicationDbContext context,
            IWalletService walletService,
            ILogger<WithdrawService> logger)
        {
            _context = context;
            _walletService = walletService;
            _logger = logger;
        }

        public async Task<WithdrawResponseDto> CreateUserWithdrawAsync(Guid userId, CreateWithdrawRequestDto dto)
        {
            ValidateWithdrawRequest(dto);
            var userWallet = await _walletService.GetOrCreateUserWalletAsync(userId);
            return await CreateWithdrawForWalletAsync(userWallet.Id, dto);
        }

        public async Task<WithdrawResponseDto> CreateCompanyWithdrawAsync(Guid companyId, Guid requesterUserId, CreateWithdrawRequestDto dto)
        {
            ValidateWithdrawRequest(dto);
            await WalletService.EnsureCompanyAdminAccessAsync(_context, companyId, requesterUserId);
            var companyWallet = await _walletService.GetOrCreateCompanyWalletAsync(companyId);
            return await CreateWithdrawForWalletAsync(companyWallet.Id, dto);
        }

        public async Task<List<WithdrawResponseDto>> GetMyWithdrawalsAsync(Guid userId)
        {
            var wallet = await _walletService.GetOrCreateUserWalletAsync(userId);
            return await GetWithdrawalsByWalletIdAsync(wallet.Id);
        }

        public async Task<List<WithdrawResponseDto>> GetCompanyWithdrawalsAsync(Guid companyId, Guid requesterUserId)
        {
            await WalletService.EnsureCompanyAdminAccessAsync(_context, companyId, requesterUserId);
            var wallet = await _walletService.GetOrCreateCompanyWalletAsync(companyId);
            return await GetWithdrawalsByWalletIdAsync(wallet.Id);
        }

        public async Task<PagedResult<AdminWithdrawResponseDto>> GetAllWithdrawalsForAdminAsync(WithdrawStatus? status, int pageNumber, int pageSize)
        {
            var safePage = Math.Max(1, pageNumber);
            var safeSize = Math.Clamp(pageSize <= 0 ? 20 : pageSize, 1, 100);

            var query = _context.Withdrawals
                .AsNoTracking()
                .Include(w => w.Wallet)
                    .ThenInclude(wl => wl.User)
                .Include(w => w.Wallet)
                    .ThenInclude(wl => wl.Company)
                .Where(w => w.DeleteAt == null);

            if (status.HasValue)
            {
                query = query.Where(w => w.Status == status.Value);
            }

            var orderedQuery = query
                .OrderBy(w => w.Status == WithdrawStatus.Pending ? 0 : 1)
                .ThenByDescending(w => w.CreatedAt);

            var totalCount = await orderedQuery.CountAsync();
            var entities = await orderedQuery
                .Skip((safePage - 1) * safeSize)
                .Take(safeSize)
                .ToListAsync();

            var items = entities.Select(MapToAdminDto).ToList();

            return new PagedResult<AdminWithdrawResponseDto>
            {
                Items = items,
                TotalCount = totalCount,
                PageNumber = safePage,
                PageSize = safeSize
            };
        }

        public async Task<AdminWithdrawResponseDto> ApproveAndMarkPaidAsync(Guid adminUserId, Guid withdrawId, ApproveWithdrawRequestDto dto)
        {
            return await ExecuteInTransactionAsync(async () =>
            {
                var withdraw = await _context.Withdrawals
                    .Include(w => w.Wallet)
                        .ThenInclude(wl => wl.User)
                    .Include(w => w.Wallet)
                        .ThenInclude(wl => wl.Company)
                    .FirstOrDefaultAsync(w => w.Id == withdrawId && w.DeleteAt == null)
                    ?? throw new AppException(404, "Không tìm thấy yêu cầu rút tiền");

                if (withdraw.Status != WithdrawStatus.Pending &&
                    withdraw.Status != WithdrawStatus.Approved &&
                    withdraw.Status != WithdrawStatus.Processing)
                {
                    throw new AppException(400, $"Yêu cầu rút tiền đang ở trạng thái {withdraw.Status}, không thể duyệt");
                }

                if (withdraw.Wallet.FrozenBalance < withdraw.Amount)
                {
                    throw new AppException(400, "Số dư đóng băng không khớp với yêu cầu rút tiền");
                }

                withdraw.Wallet.ApplyFrozenBalance(withdraw.Wallet.FrozenBalance - withdraw.Amount);

                withdraw.Status = WithdrawStatus.Paid;
                withdraw.ProcessedBy = adminUserId;
                withdraw.ProcessedAt = DateTime.UtcNow;
                withdraw.LastUpdateAt = DateTime.UtcNow;
                withdraw.TransferReference = dto?.TransferReference?.Trim();

                if (!string.IsNullOrWhiteSpace(dto?.Note))
                {
                    withdraw.Note = string.IsNullOrWhiteSpace(withdraw.Note)
                        ? dto.Note.Trim()
                        : $"{withdraw.Note} | Admin: {dto.Note.Trim()}";
                }

                var tx = new WalletTransaction
                {
                    Id = Guid.NewGuid(),
                    WalletId = withdraw.WalletId,
                    Type = WalletTransactionType.Withdraw,
                    Status = WalletTransactionStatus.Succeeded,
                    ReferenceId = withdraw.Id,
                    ReferenceType = "Withdraw",
                    Description = $"Đã chuyển khoản rút tiền thành công ({withdraw.BankCode} - {withdraw.BankAcc})",
                    Amount = Math.Abs(withdraw.Amount),
                    BalanceBefore = withdraw.Wallet.Balance,
                    BalanceAfter = withdraw.Wallet.Balance,
                    CreatedAt = DateTime.UtcNow
                };

                _context.WalletTransactions.Add(tx);
                await _context.SaveChangesAsync();

                _logger.LogInformation(
                    "Admin {AdminId} approved & paid Withdraw {WithdrawId} ({Amount})",
                    adminUserId,
                    withdraw.Id,
                    withdraw.Amount);

                return MapToAdminDto(withdraw);
            });
        }

        public async Task<AdminWithdrawResponseDto> RejectWithdrawAsync(Guid adminUserId, Guid withdrawId, RejectWithdrawRequestDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Reason))
            {
                throw new AppException(400, "Vui lòng nhập lý do từ chối yêu cầu rút tiền");
            }

            return await ExecuteInTransactionAsync(async () =>
            {
                var withdraw = await _context.Withdrawals
                    .Include(w => w.Wallet)
                        .ThenInclude(wl => wl.User)
                    .Include(w => w.Wallet)
                        .ThenInclude(wl => wl.Company)
                    .FirstOrDefaultAsync(w => w.Id == withdrawId && w.DeleteAt == null)
                    ?? throw new AppException(404, "Không tìm thấy yêu cầu rút tiền");

                if (withdraw.Status != WithdrawStatus.Pending &&
                    withdraw.Status != WithdrawStatus.Approved &&
                    withdraw.Status != WithdrawStatus.Processing)
                {
                    throw new AppException(400, $"Yêu cầu rút tiền đang ở trạng thái {withdraw.Status}, không thể từ chối");
                }

                if (withdraw.Wallet.FrozenBalance < withdraw.Amount)
                {
                    throw new AppException(400, "Số dư đóng băng không hợp lệ");
                }

                var balanceBefore = withdraw.Wallet.Balance;
                var balanceAfter = balanceBefore + withdraw.Amount;

                withdraw.Wallet.ApplyFrozenBalance(withdraw.Wallet.FrozenBalance - withdraw.Amount);
                withdraw.Wallet.ApplyBalance(balanceAfter);

                withdraw.Status = WithdrawStatus.Rejected;
                withdraw.RejectReason = dto.Reason.Trim();
                withdraw.ProcessedBy = adminUserId;
                withdraw.ProcessedAt = DateTime.UtcNow;
                withdraw.LastUpdateAt = DateTime.UtcNow;

                var tx = new WalletTransaction
                {
                    Id = Guid.NewGuid(),
                    WalletId = withdraw.WalletId,
                    Type = WalletTransactionType.WithdrawUnfreeze,
                    Status = WalletTransactionStatus.Succeeded,
                    ReferenceId = withdraw.Id,
                    ReferenceType = "Withdraw",
                    Description = $"Hoàn lại số dư do từ chối lệnh rút tiền: {withdraw.RejectReason}",
                    Amount = Math.Abs(withdraw.Amount),
                    BalanceBefore = balanceBefore,
                    BalanceAfter = balanceAfter,
                    CreatedAt = DateTime.UtcNow
                };

                _context.WalletTransactions.Add(tx);
                await _context.SaveChangesAsync();

                _logger.LogInformation(
                    "Admin {AdminId} rejected Withdraw {WithdrawId}, restored {Amount} to Wallet {WalletId}",
                    adminUserId,
                    withdraw.Id,
                    withdraw.Amount,
                    withdraw.WalletId);

                return MapToAdminDto(withdraw);
            });
        }

        private async Task<WithdrawResponseDto> CreateWithdrawForWalletAsync(Guid walletId, CreateWithdrawRequestDto dto)
        {
            return await ExecuteInTransactionAsync(async () =>
            {
                var wallet = await _context.Wallets
                    .FirstOrDefaultAsync(w => w.Id == walletId && w.DeleteAt == null)
                    ?? throw new AppException(404, "Không tìm thấy ví");

                if (wallet.Status != WalletStatus.Active)
                {
                    throw new AppException(400, "Ví đang bị khóa, không thể tạo yêu cầu rút tiền");
                }

                if (wallet.Balance < dto.Amount)
                {
                    throw new AppException(400, $"Số dư khả dụng không đủ để rút (Hiện có: {wallet.Balance:N0}đ, Yêu cầu: {dto.Amount:N0}đ)");
                }

                var balanceBefore = wallet.Balance;
                var balanceAfter = balanceBefore - dto.Amount;

                wallet.ApplyBalance(balanceAfter);
                wallet.ApplyFrozenBalance(wallet.FrozenBalance + dto.Amount);

                var cleanBankCode = dto.BankCode.Trim().ToUpperInvariant();
                var cleanBankName = string.IsNullOrWhiteSpace(dto.BankName) ? cleanBankCode : dto.BankName.Trim();
                var cleanBankAcc = dto.BankAcc.Trim();
                var cleanAccName = dto.AccName.Trim().ToUpperInvariant();

                var withdraw = new Withdraw
                {
                    Id = Guid.NewGuid(),
                    WalletId = wallet.Id,
                    Amount = dto.Amount,
                    BankCode = cleanBankCode,
                    BankName = cleanBankName,
                    BankAcc = cleanBankAcc,
                    AccName = cleanAccName,
                    Status = WithdrawStatus.Pending,
                    Note = dto.Note?.Trim(),
                    CreatedAt = DateTime.UtcNow
                };

                _context.Withdrawals.Add(withdraw);

                var freezeTx = new WalletTransaction
                {
                    Id = Guid.NewGuid(),
                    WalletId = wallet.Id,
                    Type = WalletTransactionType.WithdrawFreeze,
                    Status = WalletTransactionStatus.Succeeded,
                    ReferenceId = withdraw.Id,
                    ReferenceType = "Withdraw",
                    Description = $"Đóng băng số dư chờ duyệt rút tiền ({cleanBankCode} - {cleanBankAcc})",
                    Amount = Math.Abs(dto.Amount),
                    BalanceBefore = balanceBefore,
                    BalanceAfter = balanceAfter,
                    CreatedAt = DateTime.UtcNow
                };

                _context.WalletTransactions.Add(freezeTx);
                await _context.SaveChangesAsync();

                return MapToDto(withdraw);
            });
        }

        private async Task<List<WithdrawResponseDto>> GetWithdrawalsByWalletIdAsync(Guid walletId)
        {
            var items = await _context.Withdrawals
                .AsNoTracking()
                .Where(w => w.WalletId == walletId && w.DeleteAt == null)
                .OrderByDescending(w => w.CreatedAt)
                .ToListAsync();

            return items.Select(MapToDto).ToList();
        }

        private static void ValidateWithdrawRequest(CreateWithdrawRequestDto dto)
        {
            if (dto == null || dto.Amount <= 0)
            {
                throw new AppException(400, "Số tiền rút phải lớn hơn 0");
            }

            if (string.IsNullOrWhiteSpace(dto.BankCode) ||
                string.IsNullOrWhiteSpace(dto.BankAcc) ||
                string.IsNullOrWhiteSpace(dto.AccName))
            {
                throw new AppException(400, "Vui lòng nhập đầy đủ mã ngân hàng (BankCode), số tài khoản và tên chủ tài khoản");
            }
        }

        private static WithdrawResponseDto MapToDto(Withdraw w)
        {
            return new WithdrawResponseDto
            {
                Id = w.Id,
                WalletId = w.WalletId,
                Amount = w.Amount,
                BankCode = w.BankCode,
                BankName = w.BankName,
                BankAcc = w.BankAcc,
                AccName = w.AccName,
                Status = w.Status,
                StatusName = w.Status.ToString(),
                Note = w.Note,
                RejectReason = w.RejectReason,
                TransferReference = w.TransferReference,
                CreatedAt = w.CreatedAt,
                ProcessedAt = w.ProcessedAt
            };
        }

        private static AdminWithdrawResponseDto MapToAdminDto(Withdraw w)
        {
            var ownerType = w.Wallet.OwnerType;
            var ownerId = ownerType == WalletOwnerType.Company ? w.Wallet.CompanyId : w.Wallet.UserId;
            var ownerName = ownerType == WalletOwnerType.Company
                ? (w.Wallet.Company?.CompanyName ?? "Nhà xe")
                : (w.Wallet.User?.FullName ?? w.AccName);

            var transferCode = $"AGCRUT{w.Id.ToString("N")[..8].ToUpperInvariant()}";
            var adminVietQrUrl = VietQrHelper.BuildQrImageUrl(
                w.BankCode,
                w.BankAcc,
                w.Amount,
                transferCode,
                w.AccName);

            return new AdminWithdrawResponseDto
            {
                Id = w.Id,
                WalletId = w.WalletId,
                Amount = w.Amount,
                BankCode = w.BankCode,
                BankName = w.BankName,
                BankAcc = w.BankAcc,
                AccName = w.AccName,
                Status = w.Status,
                StatusName = w.Status.ToString(),
                Note = w.Note,
                RejectReason = w.RejectReason,
                TransferReference = w.TransferReference,
                CreatedAt = w.CreatedAt,
                ProcessedAt = w.ProcessedAt,
                OwnerType = ownerType,
                OwnerId = ownerId,
                OwnerName = ownerName,
                AdminVietQrUrl = adminVietQrUrl
            };
        }

        private async Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> operation)
        {
            if (_context.Database.CurrentTransaction != null || !_context.Database.IsRelational())
            {
                return await operation();
            }

            var strategy = _context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync();
                var result = await operation();
                await transaction.CommitAsync();
                return result;
            });
        }
    }
}
