using System.Security.Cryptography;

namespace AppGroupCar.Services.Wallet
{
    public static class VietQrHelper
    {
        public static string BuildQrImageUrl(
            string bankCode,
            string accountNumber,
            decimal amount,
            string transferCode,
            string accountName)
        {
            var safeBankCode = Uri.EscapeDataString((bankCode ?? string.Empty).Trim());
            var safeAccountNumber = Uri.EscapeDataString((accountNumber ?? string.Empty).Trim());
            var safeTransferCode = Uri.EscapeDataString((transferCode ?? string.Empty).Trim());
            var safeAccountName = Uri.EscapeDataString((accountName ?? string.Empty).Trim());
            var roundedAmount = Math.Max(0m, Math.Ceiling(amount));

            return $"https://img.vietqr.io/image/{safeBankCode}-{safeAccountNumber}-compact2.png?amount={roundedAmount:0}&addInfo={safeTransferCode}&accountName={safeAccountName}";
        }

        public static string GenerateTransferCode(string prefix)
        {
            var cleanPrefix = new string((prefix ?? "AGCPAY")
                .Trim()
                .ToUpperInvariant()
                .Where(char.IsLetterOrDigit)
                .ToArray());

            if (string.IsNullOrEmpty(cleanPrefix))
            {
                cleanPrefix = "AGCPAY";
            }

            // Pure digits after uppercase alphanumeric prefix so every bank preserves it intact
            // and both AGCNAP\d+ and AGCNAP[A-Z0-9]+ regex patterns match 100%.
            var timePart = DateTime.UtcNow.ToString("HHmmss");
            var randomPart = RandomNumberGenerator.GetInt32(1000, 10000);
            return $"{cleanPrefix}{timePart}{randomPart}";
        }
    }
}
