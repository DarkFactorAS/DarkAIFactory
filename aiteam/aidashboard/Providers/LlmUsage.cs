namespace AiDashboard.Usage;

/// <summary>One agent run's token usage (agent_runs), timed at its end.</summary>
public sealed record UsageEntry(DateTime At, long Input, long Output, long CacheWrite, long CacheRead);

/// <summary>Utilization a provider reported itself (llm_rate_limits). Utilization is 0-1.</summary>
public sealed record MeasuredWindow(string Window, double Utilization, DateTime? ResetsAt, DateTime MeasuredAt);

public sealed record UsageTokens(double Weighted, int Calls, long Output);

/// <summary>
/// One quota meter. Percent is 0-100 or null when nothing can be estimated. Basis: "measured" (reported by the
/// provider), "estimate" (last measurement plus usage since, or tokens against a calibrated budget) or "none".
/// </summary>
public sealed record UsageMeter(
    string Window,
    double? Percent,
    string Basis,
    DateTime? WindowStart,
    DateTime? ResetsAt,
    bool ResetKnown,
    DateTime? MeasuredAt,
    UsageTokens Tokens,
    long? Used = null,
    long? Entitlement = null);

public sealed record ProviderUsage(string Provider, IReadOnlyList<UsageMeter> Meters, DateTime? LastActivity, string? Note = null,
    bool Paused = false,
    bool AutoPaused = false,
    string? AutoPauseReason = null,
    DateTime? AutoPauseResetsAt = null);

/// <summary>
/// Pure logic of the usage meters (ported from ThorDashboard's usage/windows.ts): window bounds, weighted tokens and
/// estimates. Subscription limits are not public, so percentages are estimates except right after the provider has
/// reported its utilization.
/// </summary>
public static class UsageMeters
{
    public const string FiveHour = "five_hour";
    public const string Weekly = "weekly";
    public static readonly string[] Windows = [FiveHour, Weekly];

    /// <summary>How recent a measurement must be to show as "measured" instead of "estimate".</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(2);

    public static TimeSpan Length(string window) => window == FiveHour ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7);

    /// <summary>Tokens weighted roughly by cost (output dearest, cache reads cheapest). The scale is calibrated away.</summary>
    public static double Weighted(UsageEntry e) => e.Input + e.Output * 5 + e.CacheWrite * 1.25 + e.CacheRead * 0.1;

    public static UsageTokens Sum(IEnumerable<UsageEntry> entries, DateTime from, DateTime to)
    {
        double weighted = 0;
        var calls = 0;
        long output = 0;
        foreach (var e in entries)
        {
            if (e.At < from || e.At > to)
            {
                continue;
            }

            weighted += Weighted(e);
            output += e.Output;
            calls++;
        }

        return new UsageTokens(weighted, calls, output);
    }

    /// <summary>
    /// The 5-hour window starts at the first activity (rounded down to the hour) and lasts 5 hours; the next
    /// activity after that starts a new window. Returns the window active now, or null.
    /// </summary>
    public static (DateTime Start, DateTime End)? CurrentBlock(IEnumerable<UsageEntry> entries, DateTime now, DateTime? after = null)
    {
        (DateTime Start, DateTime End)? block = null;
        foreach (var e in entries.OrderBy(e => e.At))
        {
            if ((after is { } a && e.At < a) || e.At > now)
            {
                continue;
            }

            if (block is null || e.At >= block.Value.End)
            {
                var start = new DateTime(e.At.Year, e.At.Month, e.At.Day, e.At.Hour, 0, 0, DateTimeKind.Utc);
                block = (start, start + Length(FiveHour));
            }
        }

        return block is { } b && b.End > now ? b : null;
    }

    /// <summary>Bounds of the window that applies now; Known means the reset time was reported by the provider.</summary>
    public static (DateTime Start, DateTime End, bool Known)? Bounds(
        string window, DateTime now, IReadOnlyList<UsageEntry> entries, MeasuredWindow? measured)
    {
        var length = Length(window);
        if (measured?.ResetsAt is { } resetsAt)
        {
            if (resetsAt > now)
            {
                return (resetsAt - length, resetsAt, true);
            }

            if (window == Weekly)
            {
                // The weekly window resets at the same time every week.
                var end = resetsAt;
                while (end <= now)
                {
                    end += length;
                }

                return (end - length, end, true);
            }

            return CurrentBlock(entries, now, resetsAt) is { } after ? (after.Start, after.End, false) : null;
        }

        if (window == FiveHour)
        {
            return CurrentBlock(entries, now) is { } b ? (b.Start, b.End, false) : null;
        }

        return (now - length, now, false); // rolling week
    }

    public static UsageMeter Estimate(
        string window, DateTime now, IReadOnlyList<UsageEntry> entries, MeasuredWindow? measured, double? budget)
    {
        var bounds = Bounds(window, now, entries, measured);
        var tokens = bounds is { } b ? Sum(entries, b.Start, now) : new UsageTokens(0, 0, 0);
        // A rolling weekly window (no measurement) has no reset to show.
        var rolling = window == Weekly && bounds is { Known: false };
        var resetsAt = rolling ? null : bounds?.End;
        var known = bounds?.Known ?? false;
        static double Clamp(double p) => Math.Clamp(p, 0, 100);

        if (measured is not null && (measured.ResetsAt is null || measured.ResetsAt > now))
        {
            var since = Sum(entries, measured.MeasuredAt.AddTicks(1), now).Weighted;
            var fresh = now - measured.MeasuredAt < FreshFor || since == 0;
            var percent = measured.Utilization * 100 + (budget is > 0 && since > 0 ? since / budget.Value * 100 : 0);
            return new UsageMeter(window, Clamp(percent), fresh || budget is null ? "measured" : "estimate",
                bounds?.Start, resetsAt, known, measured.MeasuredAt, tokens);
        }

        if (bounds is null)
        {
            return new UsageMeter(window, budget is > 0 ? 0 : null, budget is > 0 ? "estimate" : "none",
                null, null, false, null, tokens);
        }

        return budget is > 0
            ? new UsageMeter(window, Clamp(tokens.Weighted / budget.Value * 100), "estimate", bounds.Value.Start, resetsAt, known, null, tokens)
            : new UsageMeter(window, null, "none", bounds.Value.Start, resetsAt, known, null, tokens);
    }

    /// <summary>
    /// New calibration point: how many weighted tokens equal 100 %, derived from a measurement. Needs at least 5 %
    /// utilization to avoid noise and is smoothed against the previous value.
    /// </summary>
    public static double? Calibrate(IReadOnlyList<UsageEntry> entries, MeasuredWindow measured, double? previous)
    {
        if (measured.Utilization < 0.05 || measured.ResetsAt is not { } resetsAt)
        {
            return previous;
        }

        var used = Sum(entries, resetsAt - Length(measured.Window), measured.MeasuredAt).Weighted;
        if (used <= 0)
        {
            return previous;
        }

        var budget = used / measured.Utilization;
        return previous is > 0 ? previous.Value * 0.7 + budget * 0.3 : budget;
    }
}
