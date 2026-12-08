using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Alusekis.Api.Labels;

/// <summary>
/// Allows <see cref="LabelRecognitionOptions.RequestsPerHour"/> recognition requests per user in any
/// hour. State is in memory (single server instance); it resets on restart.
/// </summary>
public sealed class LabelRateLimiter(TimeProvider clock, IOptions<LabelRecognitionOptions> options)
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    // One entry per user who has used recognition, each holding at most the limit.
    private readonly ConcurrentDictionary<long, Queue<DateTime>> _requests = new();

    /// <summary>Counts this request, unless the user is already at the limit.</summary>
    public bool TryAcquire(long userId, out TimeSpan retryAfter)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var used = _requests.GetOrAdd(userId, _ => new Queue<DateTime>());
        lock (used)
        {
            while (used.TryPeek(out var oldest) && now - oldest >= Window)
            {
                used.Dequeue();
            }

            if (used.Count >= options.Value.RequestsPerHour)
            {
                retryAfter = used.Peek() + Window - now;
                return false;
            }

            used.Enqueue(now);
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }
}
