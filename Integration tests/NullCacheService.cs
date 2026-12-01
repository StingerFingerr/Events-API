using Events.Application.Caching;

namespace Integration_tests;

internal sealed class NullCacheService : ICacheService
{
    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    public Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
