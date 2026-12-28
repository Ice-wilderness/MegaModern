using System.Globalization;
using System.Net.Http.Headers;

namespace MegaModern.Core;

public enum QuotaState { Unknown, Sufficient, Low, Insufficient }
public sealed record QuotaSelection(RemoteFile File, long Transferred = 0);
public sealed record QuotaEstimate(QuotaState State, DateTimeOffset CheckedAt, string Detail);

public static class QuotaTiming
{
    public static int? ValidSeconds(int? value) => value is > 0 and <= 31_536_000 ? value : null;
    public static int? FromHeaders(HttpResponseHeaders headers)
        => headers.TryGetValues("X-MEGA-Time-Left", out var values) &&
           int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
           ? ValidSeconds(seconds) : null;
}

// A retry deadline is a server hint, not proof that quota has recovered. Only a successful probe clears it.
public sealed class QuotaWait(TimeProvider? time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    public bool IsBlocked { get; private set; }
    public DateTimeOffset? ExpectedRetryAt { get; private set; }
    public DateTimeOffset NextCheckAt { get; private set; }
    public bool CheckDue => IsBlocked && clock.GetUtcNow() >= NextCheckAt;
    public TimeSpan Remaining => ExpectedRetryAt is { } at ? TimeSpan.FromTicks(Math.Max(0, (at - clock.GetUtcNow()).Ticks)) : TimeSpan.Zero;
    public void Block(int? serverSeconds)
    {
        IsBlocked = true;
        ExpectedRetryAt = QuotaTiming.ValidSeconds(serverSeconds) is int seconds ? clock.GetUtcNow().AddSeconds(seconds) : null;
        NextCheckAt = ExpectedRetryAt ?? clock.GetUtcNow().AddMinutes(5);
    }
    public void DeferCheck() => NextCheckAt = clock.GetUtcNow().AddMinutes(5);
    public void InvalidateNetwork() { ExpectedRetryAt = null; if (IsBlocked) NextCheckAt = clock.GetUtcNow(); }
    public void Clear() { IsBlocked = false; ExpectedRetryAt = null; NextCheckAt = default; }
}
