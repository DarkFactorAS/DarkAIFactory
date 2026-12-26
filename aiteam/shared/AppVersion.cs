using System.Reflection;
using System.Text.RegularExpressions;

namespace AiTeam.Tasks;

/// <summary>
/// The running application's version, expected to be the short (7-character) commit SHA. It is read
/// from the assembly informational version or the <c>APP_VERSION</c> environment variable, but only
/// if the build or deployment supplies one of them (for example the short <c>GITHUB_SHA</c> passed
/// as a Docker build argument / runtime env var, or set as the informational version during publish).
/// Nothing in the Dockerfile or deploy workflows does this yet. Without it, the default SDK
/// informational version is rejected and the value is <c>dev</c>.
/// Depends only on built-in .NET so that single file can be linked into other projects.
/// </summary>
public sealed class AppVersion
{
    private const string DevVersion = "dev";
    private static readonly Regex ShortSha = new("^[0-9a-f]{7}$", RegexOptions.Compiled);
    private static readonly Lazy<AppVersion> CurrentVersion = new(FromEntryAssembly);

    /// <summary>The short commit SHA (7 characters), or <c>dev</c> for local builds.</summary>
    public string Value { get; }

    /// <summary>
    /// Resolves the version from the assembly informational version first, then the environment
    /// value. A '+' suffix (build metadata) is removed. Falls back to <c>dev</c>.
    /// </summary>
    public AppVersion(string? informationalVersion, string? environmentVersion)
    {
        Value = Normalize(informationalVersion) ?? Normalize(environmentVersion) ?? DevVersion;
    }

    /// <summary>Version of the entry assembly, falling back to the <c>APP_VERSION</c> environment variable.</summary>
    public static AppVersion FromEntryAssembly() =>
        FromAssembly(Assembly.GetEntryAssembly(), Environment.GetEnvironmentVariable);

    /// <summary>
    /// Test seam for <see cref="FromEntryAssembly"/>: resolves the version from the given assembly's
    /// informational version, falling back to <c>APP_VERSION</c> read through <paramref name="getEnvironmentVariable"/>.
    /// </summary>
    public static AppVersion FromAssembly(Assembly? assembly, Func<string, string?> getEnvironmentVariable)
    {
        var informational = assembly
            ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return new AppVersion(informational, getEnvironmentVariable("APP_VERSION"));
    }

    /// <summary>Lazily created <see cref="FromEntryAssembly"/> instance for code without DI.</summary>
    public static AppVersion Current => CurrentVersion.Value;

    /// <inheritdoc />
    public override string ToString() => Value;

    private static string? Normalize(string? raw)
    {
        if (raw is null) return null;
        var plus = raw.IndexOf('+');
        var candidate = (plus >= 0 ? raw[..plus] : raw).Trim();
        return ShortSha.IsMatch(candidate) ? candidate : null;
    }
}
