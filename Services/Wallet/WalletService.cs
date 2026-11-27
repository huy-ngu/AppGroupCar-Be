using AppGroupCar.Data;
using AppGroupCar.DTO;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Entities.Wallet;
using AppGroupCar.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AppGroupCar.Services.Wallet
{
    public class WalletService : IWalletService
    {
        private readonly ApplicationDbContext _context;
        private readonly PaymentSettings _settings;
        private readonly ILogger<WalletService> _logger;

        public WalletService(
            ApplicationDbContext context,
            IOptions<PaymentSettings> settings,
            ILogger<WalletService> logger)
        {
            _context = context;
            _settings = settings?.Value ?? new PaymentSettings();
            _logger = logger;
        }

        public async Task<Entities.Wallet.Wallet> GetOrCreateUserWalletAsync(Guid userId)
        {
            if (userId == Guid.Empty)
            {
                throw new AppException(400, "UserId không hợp lệ");
            }

            var existing = await _context.Wallets
                .FirstOrDefaultAsync(w => w.OwnerType == WalletOwnerType.User && w.UserId == userId && w.DeleteAt == null);

            if (existing != null)
            {
                return existing;
            }

            var userExists = await _context.Users.AnyAsync(u => u.Id == userId && u.DeleteAt == null);
            if (!userExists)
            {
                throw new AppException(404, "Không tìm thấy người dùng");
            }

            var wallet = new Entities.Wallet.Wallet
            {
                Id = Guid.NewGuid(),
                OwnerType = WalletOwnerType.User,
                UserId = userId,
                CompanyId = null,
                Status = WalletStatus.Active,
                CreatedAt = DateTime.UtcNow
            };

            _context.Wallets.Add(wallet);
            try
            {
                await _context.SaveChangesAsync();
                return wallet;
            }
            catch (DbUpdateException ex)
            {
                _logger.LogWarning(ex, "Concurrent wallet creation detected for UserId {UserId}, loading existing wallet.", userId);
                _context.Entry(wallet).State = EntityState.Detached;
                return await _context.Wallets
                    .FirstAsync(w => w.OwnerType == WalletOwnerType.User && w.UserId == userId && w.DeleteAt == null);
            }
        }

        public async Task<Entities.Wallet.Wallet> GetOrCreateCompanyWalletAsync(Guid companyId)
        {
            if (companyId == Guid.Empty)
            {
                throw new AppException(400, "CompanyId không hợp lệ");
            }

            var existing = await _context.Wallets
                .FirstOrDefaultAsync(w => w.OwnerType == WalletOwnerType.Company && w.CompanyId == companyId && w.DeleteAt == null);

            if (existing != null)
            {
                return existing;
            }

            var companyExists = await _context.Companies.AnyAsync(c => c.Id == companyId && c.DeleteAt == null);
            if (!companyExists)
            {
                throw new AppException(404, "Không tìm thấy nhà xe");
            }

            var wallet = new Entities.Wallet.Wallet
            {
                Id = Guid.NewGuid(),
                OwnerType = WalletOwnerType.Company,
                UserId = null,
                CompanyId = companyId,
                Status = WalletStatus.Active,
                CreatedAt = DateTime.UtcNow
            };

            _context.Wallets.Add(wallet);
            try
            {
                await _context.SaveChangesAsync();
                return wallet;
            }
            catch (DbUpdateException ex)
            {
                _logger.LogWarning(ex, "Concurrent wallet creation detected for CompanyId {CompanyId}, loading existing wallet.", companyId);
                _context.Entry(wallet).State = EntityState.Detached;
                return await _context.Wallets
                    .FirstAsync(w => w.OwnerType == WalletOwnerType.Company && w.CompanyId == companyId && w.DeleteAt == null);
            }
        }

        public async Task<Entities.Wallet.Wallet> GetOrCreatePlatformWalletAsync()
        {
            var existing = await _context.Wallets
                .FirstOrDefaultAsync(w => w.OwnerType == WalletOwnerType.Platform && w.DeleteAt == null);

            if (existing != null)
            {
                return existing;
            }

            var wallet = new Entities.Wallet.Wallet
            {
                Id = Guid.NewGuid(),
                OwnerType = WalletOwnerType.Platform,
                UserId = null,
                CompanyId = null,
                Status = WalletStatus.Active,
                CreatedAt = DateTime.UtcNow
            };

            _context.Wallets.Add(wallet);
            try
            {
                await _context.SaveChangesAsync();
                return wallet;
            }
            catch (DbUpdateException ex)
            {
                _logger.LogWarning(ex, "Concurrent platform wallet creation detected, loading existing platform wallet.");
                _context.Entry(wallet).State = EntityState.Detached;
                return await _context.Wallets
                    .FirstAsync(w => w.OwnerType == WalletOwnerType.Platform && w.DeleteAt == null);
            }
        }

        public async Task<WalletSummaryResponseDto> GetUserWalletSummaryAsync(Guid userId)
        {
            var wallet = await GetOrCreateUserWalletAsync(userId);
            return await BuildSummaryAsync(wallet);
        }

        public async Task<WalletSummaryResponseDto> GetCompanyWalletSummaryAsync(Guid companyId, Guid requesterUserId)
        {
            await EnsureCompanyAdminAccessAsync(_context, companyId, requesterUserId);
            var wallet = await GetOrCreateCompanyWalletAsync(companyId);
            return await BuildSummaryAsync(wallet);
        }

        public async Task<WalletSummaryResponseDto> GetPlatformWalletSummaryAsync()
        {
            var wallet = await GetOrCreatePlatformWalletAsync();

            var pendingPlatformFees = await _context.EscrowHolds
                .AsNoTracking()
                .Where(e => e.Status == EscrowStatus.Held && e.DeleteAt == null)
                .SumAsync(e => (decimal?)e.PlatformFeeAmount) ?? 0m;

            return new WalletSummaryResponseDto
            {
                WalletId = wallet.Id,
                OwnerType = wallet.OwnerType,
                UserId = wallet.UserId,
                CompanyId = wallet.CompanyId,
                Balance = wallet.Balance,
                FrozenBalance = wallet.FrozenBalance,
                PendingEscrowIncoming = pendingPlatformFees,
                PendingEscrowOutgoing = 0m,
                Status = wallet.Status
            };
        }

        public async Task<PagedResult<WalletTransactionResponseDto>> GetUserTransactionsAsync(Guid userId, int pageNumber, int pageSize)
        {
            var wallet = await GetOrCreateUserWalletAsync(userId);
            return await GetTransactionsByWalletIdAsync(wallet.Id, pageNumber, pageSize);
        }

        public async Task<PagedResult<WalletTransactionResponseDto>> GetCompanyTransactionsAsync(Guid companyId, Guid requesterUserId, int pageNumber, int pageSize)
        {
            await EnsureCompanyAdminAccessAsync(_context, companyId, requesterUserId);
            var wallet = await GetOrCreateCompanyWalletAsync(companyId);
            return await GetTransactionsByWalletIdAsync(wallet.Id, pageNumber, pageSize);
        }

        public async Task<DepositQrResponseDto> CreateTopUpDepositAsync(Guid userId, CreateTopUpDepositRequestDto dto)
        {
            if (dto == null || dto.Amount <= 0)
            {
                throw new AppException(400, "Số tiền nạp vào ví phải lớn hơn 0");
            }

            var wallet = await GetOrCreateUserWalletAsync(userId);
            if (wallet.Status != WalletStatus.Active)
            {
                throw new AppException(400, "Ví đang bị khóa hoặc ngừng hoạt động");
            }

            string code;
            do
            {
                code = VietQrHelper.GenerateTransferCode("AGCNAP");
            }
            while (await _context.Deposits.AnyAsync(d => d.Code == code));

            var expiryMinutes = _settings.QrExpiryMinutes > 0 ? _settings.QrExpiryMinutes : 15;
            var expiredAt = DateTime.UtcNow.AddMinutes(expiryMinutes);
            var roundedAmount = Math.Ceiling(dto.Amount);

            var deposit = new Deposit
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                Amount = roundedAmount,
                Code = code,
                Provider = DepositProvider.VietQr,
                Status = DepositStatus.Pending,
                Purpose = DepositPurpose.WalletTopUp,
                PaymentId = null,
                ExpiredAt = expiredAt,
                CreatedAt = DateTime.UtcNow
            };

            _context.Deposits.Add(deposit);
            await _context.SaveChangesAsync();

            var qrUrl = VietQrHelper.BuildQrImageUrl(
                _settings.SePay.BankCode,
                _settings.SePay.AccountNumber,
                roundedAmount,
                code,
                _settings.SePay.AccountName);

            return new DepositQrResponseDto
            {
                DepositId = deposit.Id,
                Code = deposit.Code,
                Amount = deposit.Amount,
                BankCode = _settings.SePay.BankCode,
                BankName = _settings.SePay.BankName,
                AccountNumber = _settings.SePay.AccountNumber,
                AccountName = _settings.SePay.AccountName,
                QrImageUrl = qrUrl,
                ExpiredAt = deposit.ExpiredAt,
                Status = deposit.Status
            };
        }

        public async Task<Entities.Wallet.Wallet> CreditBalanceInTransactionAsync(
            Guid walletId,
            decimal amount,
            WalletTransactionType type,
            Guid referenceId,
            string referenceType,
            string description)
        {
            if (amount <= 0)
            {
                throw new AppException(400, "Số tiền cộng vào ví phải lớn hơn 0");
            }

            var wallet = await _context.Wallets
                .FirstOrDefaultAsync(w => w.Id == walletId && w.DeleteAt == null)
                ?? throw new AppException(404, "Không tìm thấy ví");

            if (wallet.Status != WalletStatus.Active)
            {
                throw new AppException(400, "Ví đang bị khóa, không thể nhận giao dịch");
            }

            var balanceBefore = wallet.Balance;
            var balanceAfter = balanceBefore + amount;
            wallet.ApplyBalance(balanceAfter);

            var transaction = new WalletTransaction
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                Type = type,
                Status = WalletTransactionStatus.Succeeded,
                ReferenceId = referenceId,
                ReferenceType = referenceType,
                Description = description,
                Amount = Math.Abs(amount),
                BalanceBefore = balanceBefore,
                BalanceAfter = balanceAfter,
                CreatedAt = DateTime.UtcNow
            };

            _context.WalletTransactions.Add(transaction);
            await _context.SaveChangesAsync();

            return wallet;
        }

        public async Task<Entities.Wallet.Wallet> DebitBalanceInTransactionAsync(
            Guid walletId,
            decimal amount,
            WalletTransactionType type,
            Guid referenceId,
            string referenceType,
            string description)
        {
            if (amount <= 0)
            {
                throw new AppException(400, "Số tiền trừ ví phải lớn hơn 0");
            }

            var wallet = await _context.Wallets
                .FirstOrDefaultAsync(w => w.Id == walletId && w.DeleteAt == null)
                ?? throw new AppException(404, "Không tìm thấy ví");

            if (wallet.Status != WalletStatus.Active)
            {
                throw new AppException(400, "Ví đang bị khóa, không thể thực hiện thanh toán");
            }

            if (wallet.Balance < amount)
            {
                throw new AppException(400, $"Số dư ví không đủ (Hiện có: {wallet.Balance:N0}đ, Cần: {amount:N0}đ)");
            }

            var balanceBefore = wallet.Balance;
            var balanceAfter = balanceBefore - amount;
            wallet.ApplyBalance(balanceAfter);

            var transaction = new WalletTransaction
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                Type = type,
                Status = WalletTransactionStatus.Succeeded,
                ReferenceId = referenceId,
                ReferenceType = referenceType,
                Description = description,
                Amount = Math.Abs(amount),
                BalanceBefore = balanceBefore,
                BalanceAfter = balanceAfter,
                CreatedAt = DateTime.UtcNow
            };

            _context.WalletTransactions.Add(transaction);
            await _context.SaveChangesAsync();

            return wallet;
        }

        internal static async Task EnsureCompanyAdminAccessAsync(ApplicationDbContext context, Guid companyId, Guid requesterUserId)
        {
            if (companyId == Guid.Empty)
            {
                throw new AppException(400, "CompanyId không hợp lệ");
            }

            if (requesterUserId == Guid.Empty)
            {
                throw new AppException(401, "Người dùng chưa xác thực");
            }

            var companyExists = await context.Companies.AnyAsync(c => c.Id == companyId && c.DeleteAt == null);
            if (!companyExists)
            {
                throw new AppException(404, "Không tìm thấy nhà xe");
            }

            var roleNames = await (from ur in context.UserRoles
                                   join r in context.Roles on ur.RoleId equals r.Id
                                   where ur.UserId == requesterUserId
                                   select r.Name).ToListAsync();

            if (roleNames.Any(r => string.Equals(r, "Admin", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var isCompanyMember = await context.CompanyUsers.AnyAsync(cu =>
                cu.CompanyId == companyId &&
                cu.UserId == requesterUserId &&
                cu.IsActive &&
                cu.DeleteAt == null);

            if (!isCompanyMember)
            {
                throw new AppException(403, "Bạn không có quyền truy cập ví của nhà xe này");
            }

            if (roleNames.Count > 0 &&
                !roleNames.Any(r => string.Equals(r, "ADMIN_COMPANY", StringComparison.OrdinalIgnoreCase)))
            {
                throw new AppException(403, "Chỉ quản trị viên nhà xe (ADMIN_COMPANY) mới có quyền thao tác ví nhà xe");
            }
        }

        private async Task<WalletSummaryResponseDto> BuildSummaryAsync(Entities.Wallet.Wallet wallet)
        {
            var pendingIncoming = await _context.EscrowHolds
                .AsNoTracking()
                .Where(e => e.PayeeWalletId == wallet.Id && e.Status == EscrowStatus.Held && e.DeleteAt == null)
                .SumAsync(e => (decimal?)e.PayeeNetAmount) ?? 0m;

            var pendingOutgoing = await _context.EscrowHolds
                .AsNoTracking()
                .Where(e => e.PayerWalletId == wallet.Id && e.Status == EscrowStatus.Held && e.DeleteAt == null)
                .SumAsync(e => (decimal?)e.GrossAmount) ?? 0m;

            return new WalletSummaryResponseDto
            {
                WalletId = wallet.Id,
                OwnerType = wallet.OwnerType,
                UserId = wallet.UserId,
                CompanyId = wallet.CompanyId,
                Balance = wallet.Balance,
                FrozenBalance = wallet.FrozenBalance,
                PendingEscrowIncoming = pendingIncoming,
                PendingEscrowOutgoing = pendingOutgoing,
                Status = wallet.Status
            };
        }

        private async Task<PagedResult<WalletTransactionResponseDto>> GetTransactionsByWalletIdAsync(Guid walletId, int pageNumber, int pageSize)
        {
            var safePage = Math.Max(1, pageNumber);
            var safeSize = Math.Clamp(pageSize <= 0 ? 20 : pageSize, 1, 100);

            var query = _context.WalletTransactions
                .AsNoTracking()
                .Where(t => t.WalletId == walletId && t.DeleteAt == null)
                .OrderByDescending(t => t.CreatedAt);

            var totalCount = await query.CountAsync();
            var items = await query
                .Skip((safePage - 1) * safeSize)
                .Take(safeSize)
                .Select(t => new WalletTransactionResponseDto
                {
                    Id = t.Id,
                    Type = t.Type,
                    TypeName = t.Type.ToString(),
                    Status = t.Status,
                    Amount = t.Amount,
                    BalanceBefore = t.BalanceBefore,
                    BalanceAfter = t.BalanceAfter,
                    ReferenceId = t.ReferenceId,
                    ReferenceType = t.ReferenceType,
                    Description = t.Description,
                    CreatedAt = t.CreatedAt
                })
                .ToListAsync();

            return new PagedResult<WalletTransactionResponseDto>
            {
                Items = items,
                TotalCount = totalCount,
                PageNumber = safePage,
                PageSize = safeSize
            };
        }
    }
}
