using System.Text.RegularExpressions;

namespace WebhookGateway.Core.Services;

public static partial class SourceName
{
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string? source) => source is not null && Pattern().IsMatch(source);
}
