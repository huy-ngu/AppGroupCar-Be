namespace AppGroupCar.Services.Common.CacheServices
{
    public static class SearchCacheKeys
    {
        public const string BusVersion = "search:version:bus";
        public const string SharedRideVersion = "search:version:shared";
        public const string TruckVersion = "search:version:truck";
    }

    public interface ICacheService
    {
        Task<T?> GetAsync<T>(string key);
        Task SetAsync<T>(string key, T value, TimeSpan? expiry = null);
        Task RemoveAsync(string key);
        Task<bool> ExistsAsync(string key);
        Task<T> GetOrSetAsync<T>(string key, Func<Task<T>> factory, TimeSpan? expiry = null);
        Task<long> GetVersionAsync(string versionKey);
        Task<long> IncrementVersionAsync(string versionKey);
    }
}
