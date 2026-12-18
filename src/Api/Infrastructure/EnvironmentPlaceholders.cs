using System.Text.RegularExpressions;

namespace Ims.Api.Infrastructure;

/// <summary>
/// Expands <c>${NAME}</c> or <c>${NAME:-fallback}</c> placeholders in configuration values so
/// development settings never need literal secrets. Values come from process environment variables;
/// fallbacks are only intended to keep local development one-command friendly.
/// </summary>
public static partial class EnvironmentPlaceholders
{
    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)(?::-([^}]*))?\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();

    public static string? Expand(string? value)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains("${", StringComparison.Ordinal)) return value;
        return PlaceholderPattern().Replace(value, match =>
        {
            var name = match.Groups[1].Value;
            var fallback = match.Groups[2].Success ? match.Groups[2].Value : null;
            var configured = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(configured)) return configured;
            if (fallback is not null) return fallback;
            throw new InvalidOperationException(
                $"Configuration references environment variable '{name}', but it is not set and no development fallback was provided.");
        });
    }
}
