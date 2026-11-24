using AppGroupCar.Entities;
using AppGroupCar.Services.Common.CacheServices;
using Microsoft.AspNetCore.Identity;
using System.Security.Cryptography;

namespace AppGroupCar.Helpers;

public static class UserManagerExtensions
{
    public static async Task<(bool ShouldSendEmail, string Otp)> ProcessResetOtpWithRedisAsync(
        this UserManager<ApplicationUser> userManager,
        string email,
        ICacheService cache)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user == null)
        {
            return (false, string.Empty);
        }

        string normalizedEmail = email.Trim().ToLower();
        string cooldownKey = $"auth:cooldown:{normalizedEmail}";

        if (await cache.ExistsAsync(cooldownKey))
        {
            return (false, string.Empty);
        }

        var otp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        string otpKey = $"auth:otp:{normalizedEmail}";

        await cache.SetAsync(otpKey, otp, TimeSpan.FromMinutes(5));
        await cache.SetAsync(cooldownKey, "1", TimeSpan.FromSeconds(60));

        return (true, otp);
    }
}
