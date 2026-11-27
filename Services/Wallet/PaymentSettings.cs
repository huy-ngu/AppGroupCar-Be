namespace AppGroupCar.Services.Wallet
{
    public class PaymentSettings
    {
        public decimal PlatformCommissionRate { get; set; } = 0.05m;
        public bool EnableDevWebhookSimulator { get; set; } = true;
        public int QrExpiryMinutes { get; set; } = 15;
        public SePaySettings SePay { get; set; } = new();
        public CancellationPolicySettings CancellationPolicy { get; set; } = new();
    }

    public class SePaySettings
    {
        public string WebhookApiKey { get; set; } = "SEPAY_SECRET_API_KEY_2026";
        public string BankCode { get; set; } = "MB";
        public string BankName { get; set; } = "MBBank";
        public string AccountNumber { get; set; } = "0123456789";
        public string AccountName { get; set; } = "CONG TY APPGROUPCAR";
    }

    public class CancellationPolicySettings
    {
        public int FullRefundHoursBeforeDeparture { get; set; } = 24;
        public int PartialRefundHoursBeforeDeparture { get; set; } = 4;
        public decimal PartialRefundCustomerRate { get; set; } = 0.80m;
    }
}
