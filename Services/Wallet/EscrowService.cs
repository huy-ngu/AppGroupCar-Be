using AppGroupCar.Data;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Entities.Bus;
using AppGroupCar.Entities.Wallet;
using AppGroupCar.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AppGroupCar.Services.Wallet
{
    public class EscrowService : IEscrowService
    {
        private readonly ApplicationDbContext _context;
        private readonly IWalletService _walletService;
        private readonly PaymentSettings _settings;
        private readonly ILogger<EscrowService> _logger;

        public EscrowService(
            ApplicationDbContext context,
            IWalletService walletService,
            IOptions<PaymentSettings> settings,
            ILogger<EscrowService> logger)
        {
            _context = context;
            _walletService = walletService;
            _settings = settings?.Value ?? new PaymentSettings();
            _logger = logger;
        }

        public async Task<EscrowHold> CreateEscrowFromWalletInTransactionAsync(
            Payment payment,
            Guid payerWalletId,
            Guid payeeWalletId,
            string description)
        {
            if (payment == null)
            {
                throw new AppException(400, "Thông tin thanh toán không hợp lệ");
            }

            if (payment.Amount <= 0)
            {
                throw new AppException(400, "Số tiền thanh toán phải lớn hơn 0");
            }

            var existingByPayment = await _context.EscrowHolds
                .FirstOrDefaultAsync(e => e.PaymentId == payment.Id && e.DeleteAt == null);

            if (existingByPayment != null)
            {
                return existingByPayment;
            }

            var existingActiveOrderEscrow = await _context.EscrowHolds
                .AnyAsync(e =>
                    e.OrderType == payment.OrderType &&
                    e.OrderId == payment.BookingId &&
                    e.Status == EscrowStatus.Held &&
                    e.DeleteAt == null);

            if (existingActiveOrderEscrow)
            {
                throw new AppException(400, "Đơn hàng này đã được thanh toán và đang giữ tiền tạm ứng");
            }

            await _walletService.DebitBalanceInTransactionAsync(
                payerWalletId,
                payment.Amount,
                WalletTransactionType.Payment,
                payment.Id,
                payment.OrderType.ToString(),
                description);

            var feeRate = Math.Clamp(_settings.PlatformCommissionRate, 0m, 1m);
            var feeAmount = Math.Round(payment.Amount * feeRate, 2, MidpointRounding.AwayFromZero);
            var netAmount = payment.Amount - feeAmount;

            var escrow = new EscrowHold
            {
                Id = Guid.NewGuid(),
                PaymentId = payment.Id,
                OrderType = payment.OrderType,
                OrderId = payment.BookingId,
                PayerWalletId = payerWalletId,
                PayeeWalletId = payeeWalletId,
                GrossAmount = payment.Amount,
                PlatformFeeRate = feeRate,
                PlatformFeeAmount = feeAmount,
                PayeeNetAmount = netAmount,
                RefundedAmount = 0m,
                Status = EscrowStatus.Held,
                Note = description,
                CreatedAt = DateTime.UtcNow
            };

            _context.EscrowHolds.Add(escrow);
            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "Created EscrowHold {EscrowId} for {OrderType} {OrderId}: Gross={Gross}, Fee={Fee}, PayeeNet={Net}",
                escrow.Id,
                escrow.OrderType,
                escrow.OrderId,
                escrow.GrossAmount,
                escrow.PlatformFeeAmount,
                escrow.PayeeNetAmount);

            return escrow;
        }

        public async Task<EscrowHold?> ReleaseEscrowByOrderAsync(PaymentOrderType orderType, Guid orderId, string? note = null)
        {
            return await ExecuteInTransactionAsync(async () =>
            {
                var escrow = await _context.EscrowHolds
                    .FirstOrDefaultAsync(e =>
                        e.OrderType == orderType &&
                        e.OrderId == orderId &&
                        e.Status == EscrowStatus.Held &&
                        e.DeleteAt == null);

                if (escrow == null)
                {
                    return null;
                }

                if (escrow.PayeeNetAmount > 0)
                {
                    await _walletService.CreditBalanceInTransactionAsync(
                        escrow.PayeeWalletId,
                        escrow.PayeeNetAmount,
                        WalletTransactionType.Receive,
                        escrow.OrderId,
                        orderType.ToString(),
                        string.IsNullOrWhiteSpace(note)
                            ? $"Giải ngân doanh thu đơn hàng {orderType}"
                            : note);
                }

                if (escrow.PlatformFeeAmount > 0)
                {
                    var platformWallet = await _walletService.GetOrCreatePlatformWalletAsync();
                    await _walletService.CreditBalanceInTransactionAsync(
                        platformWallet.Id,
                        escrow.PlatformFeeAmount,
                        WalletTransactionType.PlatformCommission,
                        escrow.OrderId,
                        orderType.ToString(),
                        $"Hoa hồng sàn ({escrow.PlatformFeeRate * 100:0.##}%) từ đơn hàng {orderType}");
                }

                escrow.Status = EscrowStatus.Released;
                escrow.ReleasedAt = DateTime.UtcNow;
                escrow.LastUpdateAt = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(note))
                {
                    escrow.Note = note;
                }

                await _context.SaveChangesAsync();

                _logger.LogInformation(
                    "Released EscrowHold {EscrowId} for {OrderType} {OrderId}: PayeeNet={Net}, PlatformFee={Fee}",
                    escrow.Id,
                    orderType,
                    orderId,
                    escrow.PayeeNetAmount,
                    escrow.PlatformFeeAmount);

                return escrow;
            });
        }

        public async Task<int> ReleaseAllBusShowtimeEscrowsAsync(Guid showtimeId)
        {
            var paidBookingIds = await _context.BusBookings
                .AsNoTracking()
                .Where(b => b.ShowtimeId == showtimeId && b.Status == BusBookingStatus.Paid && b.DeleteAt == null)
                .Select(b => b.Id)
                .ToListAsync();

            if (paidBookingIds.Count == 0)
            {
                return 0;
            }

            var releasedCount = 0;
            foreach (var bookingId in paidBookingIds)
            {
                var released = await ReleaseEscrowByOrderAsync(
                    PaymentOrderType.BusBooking,
                    bookingId,
                    "Giải ngân doanh thu vé xe khách sau khi hoàn thành chuyến");

                if (released != null)
                {
                    releasedCount++;
                }
            }

            return releasedCount;
        }

        public async Task<EscrowHold?> RefundFullByProviderCancelAsync(PaymentOrderType orderType, Guid orderId, string reason)
        {
            return await ExecuteInTransactionAsync(async () =>
            {
                var escrow = await _context.EscrowHolds
                    .Include(e => e.Payment)
                    .FirstOrDefaultAsync(e =>
                        e.OrderType == orderType &&
                        e.OrderId == orderId &&
                        e.Status == EscrowStatus.Held &&
                        e.DeleteAt == null);

                if (escrow == null)
                {
                    return null;
                }

                if (escrow.GrossAmount > 0)
                {
                    await _walletService.CreditBalanceInTransactionAsync(
                        escrow.PayerWalletId,
                        escrow.GrossAmount,
                        WalletTransactionType.Refund,
                        escrow.OrderId,
                        orderType.ToString(),
                        $"Hoàn tiền 100% do nhà cung cấp hủy chuyến: {reason}");
                }

                escrow.RefundedAmount = escrow.GrossAmount;
                escrow.Status = EscrowStatus.RefundedFull;
                escrow.ReleasedAt = DateTime.UtcNow;
                escrow.LastUpdateAt = DateTime.UtcNow;
                escrow.Note = reason;

                if (escrow.Payment != null)
                {
                    escrow.Payment.Status = PaymentRecordStatus.Refunded;
                    escrow.Payment.LastUpdateAt = DateTime.UtcNow;
                }

                await _context.SaveChangesAsync();

                _logger.LogInformation(
                    "Full provider refund processed for EscrowHold {EscrowId} ({OrderType} {OrderId}): Amount={Amount}",
                    escrow.Id,
                    orderType,
                    orderId,
                    escrow.GrossAmount);

                return escrow;
            });
        }

        public async Task<int> RefundAllBusShowtimeEscrowsOnCancelAsync(Guid showtimeId, string reason)
        {
            var showtimeBookingIds = await _context.BusBookings
                .AsNoTracking()
                .Where(b => b.ShowtimeId == showtimeId && b.DeleteAt == null)
                .Select(b => b.Id)
                .ToListAsync();

            if (showtimeBookingIds.Count == 0)
            {
                return 0;
            }

            var heldOrderIds = await _context.EscrowHolds
                .AsNoTracking()
                .Where(e =>
                    e.OrderType == PaymentOrderType.BusBooking &&
                    showtimeBookingIds.Contains(e.OrderId) &&
                    e.Status == EscrowStatus.Held &&
                    e.DeleteAt == null)
                .Select(e => e.OrderId)
                .Distinct()
                .ToListAsync();

            var refundedCount = 0;
            foreach (var bookingId in heldOrderIds)
            {
                var refunded = await RefundFullByProviderCancelAsync(
                    PaymentOrderType.BusBooking,
                    bookingId,
                    reason);

                if (refunded != null)
                {
                    refundedCount++;
                }
            }

            return refundedCount;
        }

        public async Task<EscrowRefundResultDto?> RefundByCustomerCancelAsync(
            PaymentOrderType orderType,
            Guid orderId,
            DateTime departureTimeUtc,
            string reason)
        {
            var normalizedDepartureUtc = departureTimeUtc.Kind == DateTimeKind.Local
                ? departureTimeUtc.ToUniversalTime()
                : DateTime.SpecifyKind(departureTimeUtc, DateTimeKind.Utc);

            var hoursUntilDeparture = (normalizedDepartureUtc - DateTime.UtcNow).TotalHours;
            var minPartialHours = _settings.CancellationPolicy.PartialRefundHoursBeforeDeparture;
            var fullRefundHours = _settings.CancellationPolicy.FullRefundHoursBeforeDeparture;

            if (hoursUntilDeparture < minPartialHours)
            {
                throw new AppException(400, $"Không thể hủy đơn trong vòng {minPartialHours} giờ trước giờ khởi hành");
            }

            return await ExecuteInTransactionAsync(async () =>
            {
                var escrow = await _context.EscrowHolds
                    .Include(e => e.Payment)
                    .FirstOrDefaultAsync(e =>
                        e.OrderType == orderType &&
                        e.OrderId == orderId &&
                        e.Status == EscrowStatus.Held &&
                        e.DeleteAt == null);

                if (escrow == null)
                {
                    return null;
                }

                decimal customerRefund;
                decimal providerCompensation;

                if (hoursUntilDeparture >= fullRefundHours)
                {
                    customerRefund = escrow.GrossAmount;
                    providerCompensation = 0m;

                    if (customerRefund > 0)
                    {
                        await _walletService.CreditBalanceInTransactionAsync(
                            escrow.PayerWalletId,
                            customerRefund,
                            WalletTransactionType.Refund,
                            escrow.OrderId,
                            orderType.ToString(),
                            $"Hoàn tiền 100% do hủy đơn trước {fullRefundHours} giờ: {reason}");
                    }

                    escrow.Status = EscrowStatus.RefundedFull;
                }
                else
                {
                    var customerRate = Math.Clamp(_settings.CancellationPolicy.PartialRefundCustomerRate, 0m, 1m);
                    customerRefund = Math.Round(escrow.GrossAmount * customerRate, 2, MidpointRounding.AwayFromZero);
                    providerCompensation = escrow.GrossAmount - customerRefund;

                    if (customerRefund > 0)
                    {
                        await _walletService.CreditBalanceInTransactionAsync(
                            escrow.PayerWalletId,
                            customerRefund,
                            WalletTransactionType.Refund,
                            escrow.OrderId,
                            orderType.ToString(),
                            $"Hoàn tiền {customerRate * 100:0.##}% do hủy đơn trong khung {minPartialHours}h-{fullRefundHours}h: {reason}");
                    }

                    if (providerCompensation > 0)
                    {
                        await _walletService.CreditBalanceInTransactionAsync(
                            escrow.PayeeWalletId,
                            providerCompensation,
                            WalletTransactionType.CancellationCompensation,
                            escrow.OrderId,
                            orderType.ToString(),
                            $"Đền bù hủy đơn sát giờ ({(1m - customerRate) * 100:0.##}%): {reason}");
                    }

                    escrow.Status = EscrowStatus.RefundedPartial;
                }

                escrow.RefundedAmount = customerRefund;
                escrow.ReleasedAt = DateTime.UtcNow;
                escrow.LastUpdateAt = DateTime.UtcNow;
                escrow.Note = reason;

                if (escrow.Payment != null)
                {
                    escrow.Payment.Status = PaymentRecordStatus.Refunded;
                    escrow.Payment.LastUpdateAt = DateTime.UtcNow;
                }

                await _context.SaveChangesAsync();

                _logger.LogInformation(
                    "Customer cancellation refund processed for EscrowHold {EscrowId}: CustomerRefund={Refund}, Compensation={Comp}, Status={Status}",
                    escrow.Id,
                    customerRefund,
                    providerCompensation,
                    escrow.Status);

                return new EscrowRefundResultDto
                {
                    EscrowId = escrow.Id,
                    OrderType = escrow.OrderType,
                    OrderId = escrow.OrderId,
                    GrossAmount = escrow.GrossAmount,
                    CustomerRefundAmount = customerRefund,
                    ProviderCompensationAmount = providerCompensation,
                    Status = escrow.Status
                };
            });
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
