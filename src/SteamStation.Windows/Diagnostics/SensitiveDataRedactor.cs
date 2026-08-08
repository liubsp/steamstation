using System.Text.RegularExpressions;

namespace SteamStation.Windows.Diagnostics;

public static partial class SensitiveDataRedactor
{
    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? string.Empty;
        string redacted = BearerPattern().Replace(value, "$1[REDACTED]");
        redacted = JsonSecretPattern().Replace(redacted, "$1[REDACTED]$2");
        redacted = UriCredentialsPattern().Replace(redacted, "$1[REDACTED]@");
        return QuerySecretPattern().Replace(redacted, "$1[REDACTED]");
    }

    [GeneratedRegex("(?i)(authorization\\s*[:=]\\s*bearer\\s+|bearer\\s+)[^\\s,;\\\"]+")]
    private static partial Regex BearerPattern();

    [GeneratedRegex("(?i)(\\\"[^\\\"]*(?:token|password|secret|api[_-]?key|authorization)[^\\\"]*\\\"\\s*:\\s*\\\")[^\\\"]*(\\\")")]
    private static partial Regex JsonSecretPattern();

    [GeneratedRegex("(?i)(https?://)[^/@\\s:]+(?::[^/@\\s]*)?@")]
    private static partial Regex UriCredentialsPattern();

    [GeneratedRegex("(?i)([?&][^=&#]*(?:token|password|secret|api[_-]?key|authorization)[^=&#]*=)[^&#\\s\\\"]+")]
    private static partial Regex QuerySecretPattern();
}
