using System.Text.RegularExpressions;

namespace OriHosts.Security;

/// <summary>
/// Text that is safe to show: secrets have been masked. Only <see cref="Redactor"/> can make one, so a command
/// line or log line cannot reach a screen or an API response without passing through it.
/// </summary>
public readonly record struct RedactedText
{
    internal RedactedText(string value) => Value = value;

    public string Value { get; }

    public override string ToString() => Value ?? "";
}

/// <summary>Masks values that look like secrets in command lines and log lines.</summary>
public static partial class Redactor
{
    public const string Mask = "***";

    // --password value, --token=value, /p:Password=value, -p value is left alone (too ambiguous).
    [GeneratedRegex(
        """(?ix) (?<key> (?:--|/|-)[\w.:-]* """ +
        """(?:password|passwd|pwd|secret|token|api[-_]?key|access[-_]?key|connection(?:[-_]?string)?|credential)[\w-]* ) """ +
        """(?<sep> \s+ | = | : ) (?<value> "[^"]*" | '[^']*' | \S+ )""")]
    private static partial Regex SecretOption();

    // Password=...; Pwd=...; AccountKey=...; SharedAccessKey=... inside connection strings.
    [GeneratedRegex(
        """(?ix) (?<key> \b """ +
        """(?:password|pwd|account\s?key|shared\s?access\s?key|shared\s?access\s?signature|client\s?secret|api\s?key|secret|token) ) """ +
        """\s* = \s* (?<value> "[^"]*" | '[^']*' | [^;\s"']+ )""")]
    private static partial Regex ConnectionPair();

    // NAME_SECRET=value, MyApp__ApiKey=value, and the like.
    [GeneratedRegex(
        """(?ix) (?<key> \b [\w.:-]* """ +
        """(?:secret|token|password|passwd|apikey|api_key|accesskey|access_key|private_key|credential) [\w.:-]* ) """ +
        """= (?<value> "[^"]*" | '[^']*' | [^;\s"']+ )""")]
    private static partial Regex NamedPair();

    // scheme://user:password@host
    [GeneratedRegex(@"(?i)(?<scheme>\b[a-z][a-z0-9+.-]*://)(?<user>[^/\s:@]+):(?<password>[^/\s@]+)@")]
    private static partial Regex UrlUserInfo();

    [GeneratedRegex(@"(?i)\b(?<kind>bearer|basic)\s+(?<value>[A-Za-z0-9._~+/=-]{8,})")]
    private static partial Regex AuthorizationValue();

    // "password": "value" and the like, as JSON and structured logs write them.
    [GeneratedRegex(
        """(?ix) (?<key> "[^"]* """ +
        """(?:password|passwd|pwd|secret|token|api[-_]?key|access[-_]?key|private[-_]?key|connection[-_]?string|credential) [^"]* " ) """ +
        """(?<sep> \s* : \s* ) " (?<value> (?: [^"\\] | \\. )* ) " """)]
    private static partial Regex JsonPair();

    // Three base64url parts joined by dots, starting the way every JSON web token does.
    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,}")]
    private static partial Regex JsonWebToken();

    public static RedactedText Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) {
            return new RedactedText("");
        }

        string result = UrlUserInfo().Replace(text, m => $"{m.Groups["scheme"].Value}{m.Groups["user"].Value}:{Mask}@");
        result = JsonWebToken().Replace(result, Mask);
        result = AuthorizationValue().Replace(result, m => $"{m.Groups["kind"].Value} {Mask}");
        result = JsonPair().Replace(result, m => $"{m.Groups["key"].Value}{m.Groups["sep"].Value}\"{Mask}\"");
        result = SecretOption().Replace(result, m => $"{m.Groups["key"].Value}{m.Groups["sep"].Value}{Mask}");
        result = ConnectionPair().Replace(result, m => $"{m.Groups["key"].Value}={Mask}");
        result = NamedPair().Replace(result, m => $"{m.Groups["key"].Value}={Mask}");
        return new RedactedText(result);
    }

    /// <summary>True when a variable's name says its value is a secret.</summary>
    public static bool IsSecretName(string name) =>
        NamedPair().IsMatch(name + "=x") ||
        ConnectionPair().IsMatch(name + "=x") ||
        name.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase);
}
