namespace AiDashboard.Agents;

/// <summary>
/// Settings of the automatic provider pause, read from the <c>AutoPause</c> section: <c>Enabled</c> (default true),
/// <c>PauseAtPercent</c> (90), <c>IntervalSeconds</c> (60, minimum 10) and <c>ResumeFallbackHours</c> (1).
/// </summary>
public sealed record AutoPauseOptions(bool Enabled, double PauseAtPercent, int IntervalSeconds, double ResumeFallbackHours)
{
    public static AutoPauseOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("AutoPause");
        double Number(string key, double fallback) =>
            double.TryParse(section[key]?.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
        var enabled = !bool.TryParse(section["Enabled"]?.Trim(), out var e) || e;
        return new AutoPauseOptions(
            enabled,
            Number("PauseAtPercent", 90),
            Math.Max(10, (int)Number("IntervalSeconds", 60)),
            Number("ResumeFallbackHours", 1));
    }
}
