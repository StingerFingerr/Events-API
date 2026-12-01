namespace Events.Application.Caching;

public static class CacheKeys
{
    public static string Event(Guid id) => $"event:{id}";

    public const string Top10 = "events:top10";
}
