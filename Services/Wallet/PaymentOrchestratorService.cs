using System.Text.Json;
using System.Text.RegularExpressions;
using AppGroupCar.Data;
using AppGroupCar.DTO.Wallet;
using AppGroupCar.Entities.Bus;
using AppGroupCar.Entities.Market;
using AppGroupCar.Entities.Wallet;
using AppGroupCar.Exceptions;
using AppGroupCar.Hubs;
using AppGroupCar.Services.Bus.BookingServices;
using AppGroupCar.Services.Bus.SeatHoldServices;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AppGroupCar.Services.Wallet
{
    public class PaymentOrchestratorService : IPaymentOrchestratorService
    {
        private static readonly Regex TransferCodeRegex = new(
            @"(AGCNAP[A-Z0-9]+|AGCPAY[A-Z0-9]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly ApplicationDbContext _context;
        private readonly IWalletService _walletService;
        private readonly IEscrowService _escrowService;
        private readonly IBusBookingService _busBookingService;
        private readonly ISeatHoldService _seatHoldService;
        private readonly IHubContext<PaymentHub> _paymentHub;
        private readonly PaymentSettings _settings;
        private readonly ILogger<PaymentOrchestratorService> _logger;

        public PaymentOrchestratorService(
            ApplicationDbContext context,
            IWalletService walletService,
            IEscrowService escrowService,
            IBusBookingService busBookingService,
            ISeatHoldService seatHoldService,
            IHubContext<PaymentHub> paymentHub,
            IOptions<PaymentSettings> settings,
            ILogger<PaymentOrchestratorService> logger)
        {
            _context = context;
            _walletService = walletService;
            _escrowService = escrowService;
            _busBookingService = busBookingService;
            _seatHoldService = seatHoldService;
            _paymentHub = paymentHub;
            _settings = settings.Value;
            _logger = logger;
        }

        public async Task<PayOrderResponseDto> PayOrderAsync(Guid payerUserId, PayOrderRequestDto dto)
        {
            if (payerUserId == Guid.Empty)
                throw new AppException(401, "Người dùng không hợp lệ");

            if (dto == null || dto.OrderId == Guid.Empty)
                throw new AppException(400, "Thông tin đơn thanh toán không hợp lệ");

            if (!Enum.IsDefined(typeof(PaymentOrderType), dto.OrderType))
                throw new AppException(400, "Loại đơn hàng không hợp lệ");

            if (!Enum.IsDefined(typeof(PaymentMethod), dto.PaymentMethod))
                throw new AppException(400, "Phương thức thanh toán không hợp lệ");

            var orderCtx = await ResolveOrderForPaymentAsync(payerUserId, dto.OrderType, dto.OrderId);

            var alreadyHeld = await _context.EscrowHolds
                .AsNoTracking()
                .AnyAsync(e => e.OrderType == dto.OrderType
                            && e.OrderId == dto.OrderId
                            && e.Status == EscrowStatus.Held
                            && e.DeleteAt == null);

            if (alreadyHeld)
                throw new AppException(409, "Đơn hàng này đã được thanh toán và giữ tiền trung gian");

            var payerWallet = await _walletService.GetOrCreateUserWalletAsync(payerUserId);

            if (dto.PaymentMethod == PaymentMethod.Wallet)
            {
                if (payerWallet.Balance < orderCtx.TotalAmount)
                {
                    throw new AppException(
                        400,
                        $"Số dư ví không đủ ({payerWallet.Balance:N0}đ < {orderCtx.TotalAmount:N0}đ). Vui lòng nạp thêm hoặc chọn thanh toán kết hợp Ví + VietQR.");
                }

                return await ExecuteImmediateWalletPaymentAsync(
                    payerUserId,
                    payerWallet.Id,
                    orderCtx,
                    PaymentMethod.Wallet);
            }

            if (dto.PaymentMethod == PaymentMethod.WalletAndVietQr)
            {
                var shortfall = Math.Max(0m, orderCtx.TotalAmount - payerWallet.Balance);
                if (shortfall == 0m)
                {
                    return await ExecuteImmediateWalletPaymentAsync(
                        payerUserId,
                        payerWallet.Id,
                        orderCtx,
                        PaymentMethod.WalletAndVietQr);
                }

                var walletPortion = orderCtx.TotalAmount - shortfall;
                return await CreatePendingQrPaymentAsync(
                    payerUserId,
                    payerWallet.Id,
                    orderCtx,
                    PaymentMethod.WalletAndVietQr,
                    walletPortion,
                    shortfall);
            }

            return await CreatePendingQrPaymentAsync(
                payerUserId,
                payerWallet.Id,
                orderCtx,
                PaymentMethod.VietQr,
                0m,
                orderCtx.TotalAmount);
        }

        public async Task<PaymentStatusCheckResponseDto> GetPaymentOrDepositStatusByCodeAsync(Guid requesterUserId, string code)
        {
            if (requesterUserId == Guid.Empty)
                throw new AppException(401, "Người dùng không hợp lệ");

            if (string.IsNullOrWhiteSpace(code))
                throw new AppException(400, "Mã giao dịch không hợp lệ");

            var normalizedCode = code.Trim().ToUpperInvariant();

            var payment = await _context.Payments
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Code == normalizedCode && p.DeleteAt == null);

            if (payment != null)
            {
                if (payment.PayerUserId != requesterUserId)
                    throw new AppException(403, "Bạn không có quyền xem trạng thái giao dịch này");

                return new PaymentStatusCheckResponseDto
                {
                    Code = payment.Code,
                    Kind = "Payment",
                    Status = payment.Status.ToString(),
                    IsCompleted = payment.Status == PaymentRecordStatus.Succeeded,
                    OrderType = payment.OrderType,
                    OrderId = payment.BookingId,
                    Amount = payment.Amount,
                    PaidAt = payment.PaidAt
                };
            }

            var deposit = await _context.Deposits
                .AsNoTracking()
                .Include(d => d.Wallet)
                .FirstOrDefaultAsync(d => d.Code == normalizedCode && d.DeleteAt == null);

            if (deposit == null)
                throw new AppException(404, "Không tìm thấy giao dịch với mã này");

            if (deposit.Wallet.UserId != requesterUserId)
                throw new AppException(403, "Bạn không có quyền xem trạng thái giao dịch này");

            return new PaymentStatusCheckResponseDto
            {
                Code = deposit.Code,
                Kind = "Deposit",
                Status = deposit.Status.ToString(),
                IsCompleted = deposit.Status == DepositStatus.Paid,
                OrderType = null,
                OrderId = deposit.PaymentId,
                Amount = deposit.Amount,
                PaidAt = deposit.PaidAt
            };
        }

        public async Task<SePayWebhookResultDto> ProcessSePayWebhookAsync(
            SePayWebhookPayloadDto payload,
            string? authorizationHeader,
            bool isSimulatedDev = false)
        {
            if (payload == null)
                throw new AppException(400, "Payload webhook không hợp lệ");

            if (!isSimulatedDev)
            {
                ValidateSePayAuthorization(authorizationHeader);
            }

            if (!string.Equals(payload.TransferType?.Trim(), "in", StringComparison.OrdinalIgnoreCase))
            {
                return new SePayWebhookResultDto
                {
                    Success = true,
                    ProcessStatus = "IgnoredOutTransfer",
                    Message = "Bỏ qua giao dịch tiền ra (transferType != in)"
                };
            }

            if (payload.TransferAmount <= 0)
                throw new AppException(400, "Số tiền chuyển khoản phải lớn hơn 0");

            var existingLog = await _context.SePayWebhookLogs
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.SePayTransactionId == payload.Id && x.DeleteAt == null);

            if (existingLog != null)
            {
                return new SePayWebhookResultDto
                {
                    Success = true,
                    ProcessStatus = "DuplicateIgnored",
                    Message = "Giao dịch SePay này đã được xử lý trước đó (Idempotent)",
                    MatchedCode = existingLog.MatchedCode
                };
            }

            var matchedCode = ExtractTransferCode(payload.Content, payload.Code, payload.Description);
            var rawPayload = JsonSerializer.Serialize(payload);

            if (string.IsNullOrEmpty(matchedCode))
            {
                await SaveUnmatchedWebhookLogAsync(payload, rawPayload, null, "Unmatched", "Không tìm thấy mã AGCNAP/AGCPAY trong nội dung chuyển khoản");
                return new SePayWebhookResultDto
                {
                    Success = true,
                    ProcessStatus = "Unmatched",
                    Message = "Đã ghi nhận log nhưng không khớp mã giao dịch hệ thống"
                };
            }

            var postCommitNotifications = new List<(string GroupName, string EventName, object Payload)>();
            SePayWebhookResultDto? webhookResult = null;

            try
            {
                await ExecuteInTransactionAsync(async () =>
                {
                    postCommitNotifications.Clear();

                    var alreadyLoggedInTx = await _context.SePayWebhookLogs
                        .AnyAsync(x => x.SePayTransactionId == payload.Id && x.DeleteAt == null);

                    if (alreadyLoggedInTx)
                    {
                        webhookResult = new SePayWebhookResultDto
                        {
                            Success = true,
                            ProcessStatus = "DuplicateIgnored",
                            Message = "Giao dịch SePay này đã được xử lý trước đó (Idempotent)",
                            MatchedCode = matchedCode
                        };
                        return;
                    }

                    var deposit = await _context.Deposits
                        .FirstOrDefaultAsync(d => d.Code == matchedCode && d.DeleteAt == null);

                    if (deposit == null)
                    {
                        _context.SePayWebhookLogs.Add(BuildWebhookLog(payload, rawPayload, matchedCode, "DepositNotFound", "Không tìm thấy lệnh nạp/thanh toán khớp mã"));
                        await _context.SaveChangesAsync();

                        webhookResult = new SePayWebhookResultDto
                        {
                            Success = true,
                            ProcessStatus = "DepositNotFound",
                            Message = "Không tìm thấy lệnh nạp/thanh toán tương ứng",
                            MatchedCode = matchedCode
                        };
                        return;
                    }

                    if (deposit.Status == DepositStatus.Paid)
                    {
                        _context.SePayWebhookLogs.Add(BuildWebhookLog(payload, rawPayload, matchedCode, "DepositAlreadyPaid", "Lệnh nạp này đã được thanh toán trước đó"));
                        await _context.SaveChangesAsync();

                        webhookResult = new SePayWebhookResultDto
                        {
                            Success = true,
                            ProcessStatus = "DepositAlreadyPaid",
                            Message = "Lệnh nạp này đã được thanh toán trước đó",
                            MatchedCode = matchedCode,
                            DepositId = deposit.Id,
                            PaymentId = deposit.PaymentId
                        };
                        return;
                    }

                    var now = DateTime.UtcNow;

                    // 1. Luôn cộng 100% số tiền khách thực chuyển vào Ví của khách trước tiên để bảo toàn tiền tuyệt đối
                    var updatedWallet = await _walletService.CreditBalanceInTransactionAsync(
                        deposit.WalletId,
                        payload.TransferAmount,
                        WalletTransactionType.Deposit,
                        deposit.Id,
                        nameof(Deposit),
                        $"Nạp tiền qua VietQR ({deposit.Code})");

                    deposit.Status = DepositStatus.Paid;
                    deposit.ActualReceivedAmount = payload.TransferAmount;
                    deposit.PaidAt = now;
                    deposit.ProviderTransactionId = payload.Id.ToString();
                    deposit.LastUpdateAt = now;

                    // 2. Nếu chỉ là nạp tiền Ví thông thường
                    if (deposit.Purpose == DepositPurpose.WalletTopUp || !deposit.PaymentId.HasValue)
                    {
                        _context.SePayWebhookLogs.Add(BuildWebhookLog(
                            payload,
                            rawPayload,
                            matchedCode,
                            "TopUpSucceeded",
                            $"Đã cộng {payload.TransferAmount:N0}đ vào ví {deposit.WalletId}"));

                        await _context.SaveChangesAsync();

                        postCommitNotifications.Add((
                            $"payment-{deposit.Code.ToUpperInvariant()}",
                            "PaymentCompleted",
                            new
                            {
                                code = deposit.Code,
                                status = "Succeeded",
                                orderType = (PaymentOrderType?)null,
                                orderId = (Guid?)null,
                                amount = payload.TransferAmount
                            }));

                        webhookResult = new SePayWebhookResultDto
                        {
                            Success = true,
                            ProcessStatus = "TopUpSucceeded",
                            Message = "Nạp tiền vào ví thành công",
                            MatchedCode = matchedCode,
                            DepositId = deposit.Id
                        };
                        return;
                    }

                    // 3. Nếu là thanh toán đơn hàng (OrderPayment)
                    var payment = await _context.Payments
                        .FirstOrDefaultAsync(p => p.Id == deposit.PaymentId.Value && p.DeleteAt == null);

                    if (payment == null || payment.Status == PaymentRecordStatus.Succeeded)
                    {
                        _context.SePayWebhookLogs.Add(BuildWebhookLog(
                            payload,
                            rawPayload,
                            matchedCode,
                            "TopUpOnlyPaymentAlreadyHandled",
                            "Tiền đã nạp vào ví; đơn thanh toán không tồn tại hoặc đã hoàn tất trước đó"));

                        await _context.SaveChangesAsync();

                        webhookResult = new SePayWebhookResultDto
                        {
                            Success = true,
                            ProcessStatus = "TopUpOnlyPaymentAlreadyHandled",
                            Message = "Đã cộng tiền vào ví khách hàng",
                            MatchedCode = matchedCode,
                            DepositId = deposit.Id,
                            PaymentId = payment?.Id
                        };
                        return;
                    }

                    if (updatedWallet.Balance < payment.Amount)
                    {
                        _context.SePayWebhookLogs.Add(BuildWebhookLog(
                            payload,
                            rawPayload,
                            matchedCode,
                            "UnderpaidKeptInWallet",
                            $"Số dư ví sau nạp ({updatedWallet.Balance:N0}đ) chưa đủ tổng đơn ({payment.Amount:N0}đ). Tiền được giữ an toàn trong ví."));

                        await _context.SaveChangesAsync();

                        webhookResult = new SePayWebhookResultDto
                        {
                            Success = true,
                            ProcessStatus = "UnderpaidKeptInWallet",
                            Message = "Số tiền chuyển khoản chưa đủ giá trị đơn hàng; tiền đã được cộng vào ví khách hàng",
                            MatchedCode = matchedCode,
                            DepositId = deposit.Id,
                            PaymentId = payment.Id
                        };
                        return;
                    }

                    var webhookOrderCheck = await TryResolveOrderForWebhookFinalizationAsync(payment);
                    if (!webhookOrderCheck.CanFinalize)
                    {
                        payment.Status = PaymentRecordStatus.Cancelled;
                        payment.LastUpdateAt = now;

                        _context.SePayWebhookLogs.Add(BuildWebhookLog(
                            payload,
                            rawPayload,
                            matchedCode,
                            "ToppedUpOrderExpired",
                            webhookOrderCheck.ExpireReason ?? "Đơn hàng đã hết hạn giữ chỗ; tiền được giữ nguyên trong ví khách hàng"));

                        await _context.SaveChangesAsync();

                        var expiredEventPayload = new
                        {
                            code = payment.Code,
                            depositCode = deposit.Code,
                            status = "OrderExpiredToppedUpToWallet",
                            orderType = payment.OrderType,
                            orderId = payment.BookingId,
                            amount = payload.TransferAmount,
                            walletBalance = updatedWallet.Balance,
                            message = webhookOrderCheck.ExpireReason ?? "Phiên giữ chỗ đã hết hạn. Tiền đã được nạp vào Ví của bạn để đặt ghế mới chỉ với 1 chạm!"
                        };

                        foreach (var group in GetDistinctPaymentGroups(deposit.Code, payment.Code))
                        {
                            postCommitNotifications.Add((group, "PaymentToppedUpOrderExpired", expiredEventPayload));
                        }

                        webhookResult = new SePayWebhookResultDto
                        {
                            Success = true,
                            ProcessStatus = "ToppedUpOrderExpired",
                            Message = "Đơn giữ chỗ đã hết hạn; tiền chuyển khoản đã được giữ an toàn trong ví khách hàng",
                            MatchedCode = matchedCode,
                            DepositId = deposit.Id,
                            PaymentId = payment.Id
                        };
                        return;
                    }

                    // Khóa tiền sang Escrow và chốt đơn
                    payment.Status = PaymentRecordStatus.Succeeded;
                    payment.PaidAt = now;
                    payment.LastUpdateAt = now;

                    await _escrowService.CreateEscrowFromWalletInTransactionAsync(
                        payment,
                        updatedWallet.Id,
                        webhookOrderCheck.PayeeWalletId,
                        $"Thanh toán đơn {payment.OrderType} #{payment.BookingId}");

                    await FinalizeDomainOrderInTransactionAsync(payment.OrderType, payment.BookingId, payment.PayerUserId, now);

                    _context.SePayWebhookLogs.Add(BuildWebhookLog(
                        payload,
                        rawPayload,
                        matchedCode,
                        "OrderPaidAndEscrowed",
                        $"Đã nạp ví, khóa Escrow {payment.Amount:N0}đ và chốt đơn {payment.OrderType} #{payment.BookingId}"));

                    await _context.SaveChangesAsync();

                    var completedPayload = new
                    {
                        code = payment.Code,
                        depositCode = deposit.Code,
                        status = "Succeeded",
                        orderType = payment.OrderType,
                        orderId = payment.BookingId,
                        amount = payment.Amount
                    };

                    foreach (var group in GetDistinctPaymentGroups(deposit.Code, payment.Code))
                    {
                        postCommitNotifications.Add((group, "PaymentCompleted", completedPayload));
                    }

                    webhookResult = new SePayWebhookResultDto
                    {
                        Success = true,
                        ProcessStatus = "OrderPaidAndEscrowed",
                        Message = "Thanh toán đơn hàng và khóa tiền trung gian thành công",
                        MatchedCode = matchedCode,
                        DepositId = deposit.Id,
                        PaymentId = payment.Id
                    };
                });
            }
            catch (DbUpdateException ex)
            {
                var duplicateExists = await _context.SePayWebhookLogs
                    .AsNoTracking()
                    .AnyAsync(x => x.SePayTransactionId == payload.Id && x.DeleteAt == null);

                if (duplicateExists)
                {
                    _logger.LogInformation(ex, "Concurrent duplicate SePayTransactionId {SePayId} ignored safely.", payload.Id);
                    return new SePayWebhookResultDto
                    {
                        Success = true,
                        ProcessStatus = "DuplicateIgnored",
                        Message = "Giao dịch SePay trùng lặp đã được bỏ qua an toàn",
                        MatchedCode = matchedCode
                    };
                }

                throw;
            }

            foreach (var notification in postCommitNotifications)
            {
                await BroadcastPaymentEventSafeAsync(notification.GroupName, notification.EventName, notification.Payload);
            }

            return webhookResult ?? new SePayWebhookResultDto
            {
                Success = true,
                ProcessStatus = "Processed",
                MatchedCode = matchedCode
            };
        }

        public async Task<SePayWebhookResultDto> SimulateSePayWebhookAsync(SimulateSePayRequestDto dto)
        {
            if (!_settings.EnableDevWebhookSimulator)
                throw new AppException(403, "Chức năng giả lập Webhook SePay đang bị tắt trong cấu hình");

            if (dto == null || string.IsNullOrWhiteSpace(dto.TransferCode))
                throw new AppException(400, "Vui lòng nhập TransferCode (ví dụ AGCNAP... hoặc AGCPAY...)");

            var code = dto.TransferCode.Trim().ToUpperInvariant();

            var deposit = await _context.Deposits
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.Code == code && d.DeleteAt == null);

            if (deposit == null)
            {
                var payment = await _context.Payments
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Code == code && p.DeleteAt == null);

                if (payment != null)
                {
                    deposit = await _context.Deposits
                        .AsNoTracking()
                        .Where(d => d.PaymentId == payment.Id && d.DeleteAt == null)
                        .OrderByDescending(d => d.CreatedAt)
                        .FirstOrDefaultAsync();
                }
            }

            if (deposit == null)
                throw new AppException(404, $"Không tìm thấy giao dịch VietQR nào với mã '{code}'");

            var transferAmount = dto.Amount ?? deposit.Amount;
            if (transferAmount <= 0)
                throw new AppException(400, "Số tiền giả lập phải lớn hơn 0");

            var simulatedId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L + Random.Shared.Next(100, 999);

            var payload = new SePayWebhookPayloadDto
            {
                Id = simulatedId,
                Gateway = _settings.SePay.BankName,
                TransactionDate = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"),
                AccountNumber = _settings.SePay.AccountNumber,
                Code = deposit.Code,
                Content = $"CHUYEN KHOAN {deposit.Code}",
                TransferType = "in",
                TransferAmount = transferAmount,
                ReferenceCode = $"SIM-{simulatedId}",
                Description = $"Dev simulated SePay webhook for {deposit.Code}"
            };

            return await ProcessSePayWebhookAsync(payload, authorizationHeader: null, isSimulatedDev: true);
        }

        private async Task<PayOrderResponseDto> ExecuteImmediateWalletPaymentAsync(
            Guid payerUserId,
            Guid payerWalletId,
            ResolvedOrderPaymentContext orderCtx,
            PaymentMethod requestedMethod)
        {
            var now = DateTime.UtcNow;
            var paymentCode = VietQrHelper.GenerateTransferCode("AGCPAY");
            Payment? createdPayment = null;

            await ExecuteInTransactionAsync(async () =>
            {
                var payment = new Payment
                {
                    Id = Guid.NewGuid(),
                    BookingId = orderCtx.OrderId,
                    OrderType = orderCtx.OrderType,
                    PayerUserId = payerUserId,
                    Code = paymentCode,
                    PaymentMethod = requestedMethod,
                    Amount = orderCtx.TotalAmount,
                    WalletPaidAmount = orderCtx.TotalAmount,
                    QrAmount = 0m,
                    Status = PaymentRecordStatus.Succeeded,
                    PaidAt = now,
                    ExpiredAt = null,
                    CreatedAt = now,
                    LastUpdateAt = now
                };

                _context.Payments.Add(payment);
                await _context.SaveChangesAsync();

                await _escrowService.CreateEscrowFromWalletInTransactionAsync(
                    payment,
                    payerWalletId,
                    orderCtx.PayeeWalletId,
                    $"Thanh toán đơn {orderCtx.OrderType} #{orderCtx.OrderId}");

                await FinalizeDomainOrderInTransactionAsync(orderCtx.OrderType, orderCtx.OrderId, payerUserId, now);

                await _context.SaveChangesAsync();
                createdPayment = payment;
            });

            await BroadcastPaymentEventSafeAsync(
                $"payment-{paymentCode.ToUpperInvariant()}",
                "PaymentCompleted",
                new
                {
                    code = paymentCode,
                    status = "Succeeded",
                    orderType = orderCtx.OrderType,
                    orderId = orderCtx.OrderId,
                    amount = orderCtx.TotalAmount
                });

            return new PayOrderResponseDto
            {
                PaymentId = createdPayment!.Id,
                PaymentCode = createdPayment.Code,
                OrderType = orderCtx.OrderType,
                OrderId = orderCtx.OrderId,
                PaymentMethod = requestedMethod,
                Status = PaymentRecordStatus.Succeeded,
                TotalAmount = orderCtx.TotalAmount,
                WalletPaidAmount = orderCtx.TotalAmount,
                QrAmount = 0m,
                QrTransferInfo = null,
                Message = "Thanh toán bằng số dư Ví thành công"
            };
        }

        private async Task<PayOrderResponseDto> CreatePendingQrPaymentAsync(
            Guid payerUserId,
            Guid payerWalletId,
            ResolvedOrderPaymentContext orderCtx,
            PaymentMethod method,
            decimal walletPortion,
            decimal qrAmount)
        {
            var now = DateTime.UtcNow;
            var transferCode = VietQrHelper.GenerateTransferCode("AGCPAY");
            Payment? createdPayment = null;
            Deposit? createdDeposit = null;

            await ExecuteInTransactionAsync(async () =>
            {
                var stalePayments = await _context.Payments
                    .Where(p => p.OrderType == orderCtx.OrderType
                             && p.BookingId == orderCtx.OrderId
                             && p.PayerUserId == payerUserId
                             && p.Status == PaymentRecordStatus.Pending
                             && p.DeleteAt == null)
                    .ToListAsync();

                if (stalePayments.Count > 0)
                {
                    var staleIds = stalePayments.Select(p => p.Id).ToList();
                    foreach (var sp in stalePayments)
                    {
                        sp.Status = PaymentRecordStatus.Cancelled;
                        sp.LastUpdateAt = now;
                    }

                    var staleDeposits = await _context.Deposits
                        .Where(d => d.PaymentId.HasValue
                                 && staleIds.Contains(d.PaymentId.Value)
                                 && d.Status == DepositStatus.Pending
                                 && d.DeleteAt == null)
                        .ToListAsync();

                    foreach (var sd in staleDeposits)
                    {
                        sd.Status = DepositStatus.Cancelled;
                        sd.LastUpdateAt = now;
                    }
                }

                var payment = new Payment
                {
                    Id = Guid.NewGuid(),
                    BookingId = orderCtx.OrderId,
                    OrderType = orderCtx.OrderType,
                    PayerUserId = payerUserId,
                    Code = transferCode,
                    PaymentMethod = method,
                    Amount = orderCtx.TotalAmount,
                    WalletPaidAmount = walletPortion,
                    QrAmount = qrAmount,
                    Status = PaymentRecordStatus.Pending,
                    ExpiredAt = orderCtx.ExpiredAt,
                    CreatedAt = now,
                    LastUpdateAt = now
                };

                var deposit = new Deposit
                {
                    Id = Guid.NewGuid(),
                    WalletId = payerWalletId,
                    Purpose = DepositPurpose.OrderPayment,
                    PaymentId = payment.Id,
                    Amount = qrAmount,
                    Code = transferCode,
                    Provider = DepositProvider.VietQr,
                    Status = DepositStatus.Pending,
                    ExpiredAt = orderCtx.ExpiredAt,
                    CreatedAt = now,
                    LastUpdateAt = now
                };

                _context.Payments.Add(payment);
                _context.Deposits.Add(deposit);
                await _context.SaveChangesAsync();

                createdPayment = payment;
                createdDeposit = deposit;
            });

            var qrUrl = VietQrHelper.BuildQrImageUrl(
                _settings.SePay.BankCode,
                _settings.SePay.AccountNumber,
                qrAmount,
                transferCode,
                _settings.SePay.AccountName);

            return new PayOrderResponseDto
            {
                PaymentId = createdPayment!.Id,
                PaymentCode = createdPayment.Code,
                OrderType = orderCtx.OrderType,
                OrderId = orderCtx.OrderId,
                PaymentMethod = method,
                Status = PaymentRecordStatus.Pending,
                TotalAmount = orderCtx.TotalAmount,
                WalletPaidAmount = walletPortion,
                QrAmount = qrAmount,
                QrTransferInfo = new DepositQrResponseDto
                {
                    DepositId = createdDeposit!.Id,
                    Code = createdDeposit.Code,
                    Amount = createdDeposit.Amount,
                    BankCode = _settings.SePay.BankCode,
                    BankName = _settings.SePay.BankName,
                    AccountNumber = _settings.SePay.AccountNumber,
                    AccountName = _settings.SePay.AccountName,
                    QrImageUrl = qrUrl,
                    ExpiredAt = createdDeposit.ExpiredAt,
                    Status = createdDeposit.Status
                },
                Message = walletPortion > 0
                    ? $"Vui lòng quét mã VietQR thanh toán phần còn thiếu ({qrAmount:N0}đ)"
                    : $"Vui lòng quét mã VietQR thanh toán ({qrAmount:N0}đ)"
            };
        }

        private async Task<ResolvedOrderPaymentContext> ResolveOrderForPaymentAsync(
            Guid payerUserId,
            PaymentOrderType orderType,
            Guid orderId)
        {
            switch (orderType)
            {
                case PaymentOrderType.BusBooking:
                {
                    var hold = await _seatHoldService.GetActiveHoldAsync(orderId);
                    if (hold == null)
                    {
                        var existingDbBooking = await _context.BusBookings
                            .AsNoTracking()
                            .FirstOrDefaultAsync(b => b.Id == orderId && b.DeleteAt == null);

                        if (existingDbBooking != null && existingDbBooking.Status == BusBookingStatus.Paid)
                            throw new AppException(400, "Đơn vé xe khách này đã được thanh toán trước đó");

                        throw new AppException(400, "Phiên giữ ghế không tồn tại hoặc đã hết hạn 15 phút. Vui lòng chọn lại ghế.");
                    }

                    if (hold.UserId != payerUserId)
                        throw new AppException(403, "Bạn không có quyền thanh toán phiên giữ ghế này");

                    if (hold.TotalPrice <= 0)
                        throw new AppException(400, "Tổng tiền vé không hợp lệ");

                    var showtime = await _context.BusShowtimes
                        .AsNoTracking()
                        .FirstOrDefaultAsync(s => s.Id == hold.ShowtimeId && s.DeleteAt == null)
                        ?? throw new AppException(404, "Không tìm thấy chuyến xe");

                    if (showtime.Status is BusShowtimeStatus.Cancelled or BusShowtimeStatus.Hidden or BusShowtimeStatus.complete)
                        throw new AppException(400, "Chuyến xe không còn khả dụng để thanh toán");

                    var companyWallet = await _walletService.GetOrCreateCompanyWalletAsync(showtime.CompanyId);

                    return new ResolvedOrderPaymentContext(
                        orderType,
                        orderId,
                        hold.TotalPrice,
                        companyWallet.Id,
                        hold.ExpireAtUtc);
                }

                case PaymentOrderType.SharedRideBooking:
                {
                    var booking = await _context.Bookings
                        .AsNoTracking()
                        .Include(b => b.Offer)
                        .FirstOrDefaultAsync(b => b.Id == orderId && b.DeleteAt == null)
                        ?? throw new AppException(404, "Không tìm thấy đơn đặt xe ghép");

                    if (booking.CustomerId != payerUserId)
                        throw new AppException(403, "Bạn không có quyền thanh toán đơn đặt xe ghép này");

                    if (booking.PaymentStatus == PaymentStatus.Paid)
                        throw new AppException(400, "Đơn đặt xe ghép này đã được thanh toán");

                    if (booking.Status is BookingStatus.Cancelled or BookingStatus.Rejected or BookingStatus.Compelete)
                        throw new AppException(400, "Trạng thái đơn đặt xe ghép không hợp lệ để thanh toán");

                    if (booking.TotalPrice <= 0)
                        throw new AppException(400, "Tổng tiền đơn xe ghép không hợp lệ");

                    var driverWallet = await _walletService.GetOrCreateUserWalletAsync(booking.Offer.DriverId);

                    return new ResolvedOrderPaymentContext(
                        orderType,
                        orderId,
                        booking.TotalPrice,
                        driverWallet.Id,
                        DateTime.UtcNow.AddMinutes(30));
                }

                case PaymentOrderType.TruckShipment:
                {
                    var shipment = await _context.Shipments
                        .AsNoTracking()
                        .Include(s => s.ShipmentOffer)
                            .ThenInclude(so => so!.Request)
                        .FirstOrDefaultAsync(s => s.Id == orderId && s.DeleteAt == null)
                        ?? throw new AppException(404, "Không tìm thấy vận đơn xe tải");

                    if (shipment.ShipmentOffer == null || shipment.ShipmentOffer.Request == null)
                        throw new AppException(400, "Vận đơn xe tải thiếu thông tin đề nghị vận chuyển");

                    if (shipment.ShipmentOffer.Request.CustomerId != payerUserId)
                        throw new AppException(403, "Bạn không có quyền thanh toán vận đơn này");

                    if (shipment.PaymentStatus == PaymentStatus.Paid)
                        throw new AppException(400, "Vận đơn này đã được thanh toán");

                    if (shipment.ShipmentStatus is ShipmentStatus.Cancelled or ShipmentStatus.Delivered or ShipmentStatus.Return)
                        throw new AppException(400, "Trạng thái vận đơn không hợp lệ để thanh toán");

                    var totalAmount = shipment.Price > 0 ? shipment.Price : shipment.ShipmentOffer.ProposedPrice;
                    if (totalAmount <= 0)
                        throw new AppException(400, "Giá trị vận đơn không hợp lệ");

                    var driverWallet = await _walletService.GetOrCreateUserWalletAsync(shipment.ShipmentOffer.DriverId);

                    return new ResolvedOrderPaymentContext(
                        orderType,
                        orderId,
                        totalAmount,
                        driverWallet.Id,
                        DateTime.UtcNow.AddMinutes(30));
                }

                default:
                    throw new AppException(400, "Loại đơn hàng không được hỗ trợ");
            }
        }

        private async Task<(bool CanFinalize, Guid PayeeWalletId, string? ExpireReason)> TryResolveOrderForWebhookFinalizationAsync(Payment payment)
        {
            var alreadyHeld = await _context.EscrowHolds
                .AnyAsync(e => e.OrderType == payment.OrderType
                            && e.OrderId == payment.BookingId
                            && e.Status == EscrowStatus.Held
                            && e.DeleteAt == null);

            if (alreadyHeld)
            {
                return (false, Guid.Empty, "Đơn hàng đã được thanh toán bởi một giao dịch khác; tiền chuyển khoản được cộng vào Ví.");
            }

            switch (payment.OrderType)
            {
                case PaymentOrderType.BusBooking:
                {
                    var hold = await _seatHoldService.GetActiveHoldAsync(payment.BookingId);
                    if (hold == null)
                    {
                        return (false, Guid.Empty, "Phiên giữ ghế 15 phút trên hệ thống đã hết hạn. Tiền đã được nạp an toàn vào Ví của bạn!");
                    }

                    var showtime = await _context.BusShowtimes
                        .AsNoTracking()
                        .FirstOrDefaultAsync(s => s.Id == hold.ShowtimeId && s.DeleteAt == null);

                    if (showtime == null || showtime.Status is BusShowtimeStatus.Cancelled or BusShowtimeStatus.Hidden or BusShowtimeStatus.complete)
                    {
                        return (false, Guid.Empty, "Chuyến xe không còn khả dụng. Tiền đã được nạp an toàn vào Ví của bạn!");
                    }

                    var seatIds = hold.Seats.Select(s => s.SeatId).Distinct().ToList();
                    var availableSeatCount = await _context.Seats
                        .CountAsync(s => s.ShowtimeId == hold.ShowtimeId
                                      && seatIds.Contains(s.SeatId)
                                      && s.Status == SeatStatus.Available
                                      && s.DeleteAt == null);

                    if (availableSeatCount != seatIds.Count)
                    {
                        return (false, Guid.Empty, "Ghế đã không còn trống. Tiền đã được nạp an toàn vào Ví của bạn!");
                    }

                    var companyWallet = await _walletService.GetOrCreateCompanyWalletAsync(showtime.CompanyId);
                    return (true, companyWallet.Id, null);
                }

                case PaymentOrderType.SharedRideBooking:
                {
                    var booking = await _context.Bookings
                        .Include(b => b.Offer)
                        .FirstOrDefaultAsync(b => b.Id == payment.BookingId && b.DeleteAt == null);

                    if (booking == null || booking.Status is BookingStatus.Cancelled or BookingStatus.Rejected || booking.PaymentStatus == PaymentStatus.Paid)
                    {
                        return (false, Guid.Empty, "Đơn đặt xe ghép đã bị hủy hoặc thanh toán trước đó. Tiền được giữ nguyên trong Ví của bạn!");
                    }

                    var driverWallet = await _walletService.GetOrCreateUserWalletAsync(booking.Offer.DriverId);
                    return (true, driverWallet.Id, null);
                }

                case PaymentOrderType.TruckShipment:
                {
                    var shipment = await _context.Shipments
                        .Include(s => s.ShipmentOffer)
                        .FirstOrDefaultAsync(s => s.Id == payment.BookingId && s.DeleteAt == null);

                    if (shipment == null || shipment.ShipmentOffer == null || shipment.ShipmentStatus == ShipmentStatus.Cancelled || shipment.PaymentStatus == PaymentStatus.Paid)
                    {
                        return (false, Guid.Empty, "Vận đơn xe tải đã bị hủy hoặc thanh toán trước đó. Tiền được giữ nguyên trong Ví của bạn!");
                    }

                    var driverWallet = await _walletService.GetOrCreateUserWalletAsync(shipment.ShipmentOffer.DriverId);
                    return (true, driverWallet.Id, null);
                }

                default:
                    return (false, Guid.Empty, "Loại đơn hàng không hợp lệ");
            }
        }

        private async Task FinalizeDomainOrderInTransactionAsync(
            PaymentOrderType orderType,
            Guid orderId,
            Guid payerUserId,
            DateTime nowUtc)
        {
            switch (orderType)
            {
                case PaymentOrderType.BusBooking:
                    await _busBookingService.FinalizePaidHoldFromEscrowAsync(orderId, payerUserId);
                    break;

                case PaymentOrderType.SharedRideBooking:
                {
                    var booking = await _context.Bookings
                        .FirstOrDefaultAsync(b => b.Id == orderId && b.DeleteAt == null)
                        ?? throw new AppException(404, "Không tìm thấy đơn đặt xe ghép để xác nhận thanh toán");

                    booking.PaymentStatus = PaymentStatus.Paid;
                    booking.LastUpdateAt = nowUtc;
                    break;
                }

                case PaymentOrderType.TruckShipment:
                {
                    var shipment = await _context.Shipments
                        .FirstOrDefaultAsync(s => s.Id == orderId && s.DeleteAt == null)
                        ?? throw new AppException(404, "Không tìm thấy vận đơn xe tải để xác nhận thanh toán");

                    shipment.PaymentStatus = PaymentStatus.Paid;
                    shipment.LastUpdateAt = nowUtc;
                    break;
                }
            }
        }

        private void ValidateSePayAuthorization(string? authorizationHeader)
        {
            var expectedKey = _settings.SePay?.WebhookApiKey;
            if (string.IsNullOrWhiteSpace(expectedKey))
                throw new AppException(500, "Chưa cấu hình SePay WebhookApiKey");

            if (string.IsNullOrWhiteSpace(authorizationHeader))
                throw new AppException(401, "Missing SePay Authorization header");

            var trimmed = authorizationHeader.Trim();
            const string prefix = "Apikey ";
            if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new AppException(401, "Invalid SePay Authorization scheme (expected 'Apikey <key>')");

            var providedKey = trimmed[prefix.Length..].Trim();
            if (!string.Equals(providedKey, expectedKey, StringComparison.Ordinal))
                throw new AppException(401, "Invalid SePay Webhook API Key");
        }

        private static string? ExtractTransferCode(params string?[] candidates)
        {
            foreach (var text in candidates)
            {
                if (string.IsNullOrWhiteSpace(text))
                    continue;

                var match = TransferCodeRegex.Match(text);
                if (match.Success)
                    return match.Value.ToUpperInvariant();
            }

            return null;
        }

        private async Task SaveUnmatchedWebhookLogAsync(
            SePayWebhookPayloadDto payload,
            string rawPayload,
            string? matchedCode,
            string status,
            string note)
        {
            try
            {
                _context.SePayWebhookLogs.Add(BuildWebhookLog(payload, rawPayload, matchedCode, status, note));
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                _logger.LogWarning(ex, "Duplicate SePayWebhookLog ignored while saving unmatched log {SePayId}.", payload.Id);
            }
        }

        private static SePayWebhookLog BuildWebhookLog(
            SePayWebhookPayloadDto payload,
            string rawPayload,
            string? matchedCode,
            string processStatus,
            string? processNote)
        {
            var now = DateTime.UtcNow;
            return new SePayWebhookLog
            {
                Id = Guid.NewGuid(),
                SePayTransactionId = payload.Id,
                Gateway = payload.Gateway,
                TransactionDate = payload.TransactionDate,
                AccountNumber = payload.AccountNumber,
                TransferType = payload.TransferType ?? string.Empty,
                TransferAmount = payload.TransferAmount,
                Content = payload.Content ?? payload.Description,
                MatchedCode = matchedCode,
                ReferenceCode = payload.ReferenceCode,
                RawPayload = rawPayload,
                ProcessStatus = processStatus,
                ProcessNote = processNote,
                CreatedAt = now,
                LastUpdateAt = now
            };
        }

        private static IEnumerable<string> GetDistinctPaymentGroups(params string?[] codes)
        {
            return codes
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => $"payment-{c!.Trim().ToUpperInvariant()}")
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private async Task BroadcastPaymentEventSafeAsync(string groupName, string eventName, object payload)
        {
            try
            {
                await _paymentHub.Clients.Group(groupName).SendAsync(eventName, payload);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed broadcasting {EventName} to SignalR group {GroupName}.", eventName, groupName);
            }
        }

        private async Task ExecuteInTransactionAsync(Func<Task> action)
        {
            if (_context.Database.CurrentTransaction != null)
            {
                await action();
                return;
            }

            var strategy = _context.Database.CreateExecutionStrategy();
            var isRelational = _context.Database.IsRelational();

            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = isRelational
                    ? await _context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    await action();
                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }
                }
                catch
                {
                    if (transaction != null)
                    {
                        await transaction.RollbackAsync();
                    }
                    throw;
                }
            });
        }

        private sealed record ResolvedOrderPaymentContext(
            PaymentOrderType OrderType,
            Guid OrderId,
            decimal TotalAmount,
            Guid PayeeWalletId,
            DateTime? ExpiredAt);
    }
}
