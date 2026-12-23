using System.Collections.Concurrent;
using System.Threading.RateLimiting;

namespace Enhance.Api.Features.Viewings;

/// <summary>
/// Who may book what, counted per hour. The route's own policy counts requests from one address, which is the right
/// backstop and the wrong boundary on its own: an address can be shared by a whole office or by every visitor behind
/// one proxy, and a script does not need to be clever to put thirty appointments on a calendar in a minute.
///
/// <para>These two ceilings count the thing that actually books - the email address on the form. One address therefore
/// books once per window per email rather than as often as it likes, and the pair of email and workspace keeps one
/// visitor from filling one brokerage's diary while leaving every other workspace untouched.</para>
///
/// <para>The check sits after the field validation in the handler on purpose: a request that never carried a valid
/// email address must not be able to spend somebody else's budget.</para>
/// </summary>
public sealed class ViewingBookingLimiter : IDisposable
{
    /// <summary>The code a screen turns into its own sentence, and the one the tests assert on.</summary>
    public const string TooManyBookings = "viewing.too_many_bookings";

    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly int _perEmail;
    private readonly int _perEmailInWorkspace;
    private readonly ConcurrentDictionary<string, Entry> _windows = new(StringComparer.Ordinal);

    public ViewingBookingLimiter(IConfiguration configuration)
    {
        _perEmail = configuration.GetValue("RateLimiting:ViewingsPerEmailPerHour", 3);
        _perEmailInWorkspace = configuration.GetValue("RateLimiting:ViewingsPerEmailPerWorkspacePerHour", 2);
    }

    /// <summary>
    /// The ceiling this booking would hit, or null when it may go ahead. A booking that is allowed takes a permit from
    /// both ceilings; a booking refused by the second has already taken from the first, which errs towards refusing a
    /// script rather than towards letting one through.
    /// </summary>
    public string? CeilingFor(string email, Guid workspaceId)
    {
        var address = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (address.Length == 0) return null;

        if (!Take($"workspace:{workspaceId:N}:{address}", _perEmailInWorkspace)) return "workspace";
        return Take($"email:{address}", _perEmail) ? null : "email";
    }

    private bool Take(string key, int permits)
    {
        var entry = _windows.GetOrAdd(key, _ => new Entry(NewLimiter(permits), DateTimeOffset.UtcNow));
        entry.Touched = DateTimeOffset.UtcNow;
        using var lease = entry.Limiter.AttemptAcquire();
        SweepIfCrowded();
        return lease.IsAcquired;
    }

    private static FixedWindowRateLimiter NewLimiter(int permits) =>
        new(new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = Window,
            QueueLimit = 0,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });

    /// <summary>
    /// One window per email address is small, but a product that runs for years meets a lot of addresses. Windows that
    /// nothing has touched for a whole window have refilled anyway, so forgetting them changes no answer.
    /// </summary>
    private void SweepIfCrowded()
    {
        if (_windows.Count < 5_000) return;
        var cutoff = DateTimeOffset.UtcNow - Window;
        foreach (var pair in _windows)
            if (pair.Value.Touched < cutoff && _windows.TryRemove(pair.Key, out var gone))
                gone.Limiter.Dispose();
    }

    public void Dispose()
    {
        foreach (var pair in _windows)
            if (_windows.TryRemove(pair.Key, out var gone))
                gone.Limiter.Dispose();
    }

    private sealed class Entry(FixedWindowRateLimiter limiter, DateTimeOffset touched)
    {
        public FixedWindowRateLimiter Limiter { get; } = limiter;
        public DateTimeOffset Touched { get; set; } = touched;
    }
}
