using System.Text;
using System.Text.RegularExpressions;

namespace PhotoManager.Core.Operations;

/// <summary>
/// Removes personal data and secrets from text before the operations agent stores it or sends it to a model
/// (docs/adr/0016-operations-agent.md): logs hold family members' email addresses, IP addresses, photo file names
/// (which describe the photos) and, by mistake, could hold a token or key. Every piece of evidence, every model answer
/// and every value shown on the Operations page passes through here. Placeholders say what was removed (<c>[email]</c>,
/// <c>[ip]</c>, <c>[file].jpg</c>, <c>[token]</c>, <c>[key]</c>, <c>[redacted]</c>), so a model can still reason about
/// the shape of a log line.
/// </summary>
/// <remarks>
/// Redaction is best effort: it recognizes common shapes, not every secret. It is a second line of defence; the first
/// is that the app never logs secrets (app/backend/CLAUDE.md).
/// </remarks>
public static partial class OpsRedactor
{
    /// <summary>Redacts a piece of text; <see langword="null"/> becomes an empty string.</summary>
    /// <param name="text">The text (a log line, a query result, a model's answer).</param>
    /// <returns>The text with personal data and secrets replaced by placeholders, and control characters removed.</returns>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var cleaned = StripControlCharacters(text);
        try
        {
            return RedactCore(cleaned);
        }
        catch (RegexMatchTimeoutException)
        {
            // Pathological input: isolate by line so one crafted log line cannot blind an entire evidence block.
            if (!cleaned.Contains('\n', StringComparison.Ordinal))
            {
                return "[removed: the text could not be checked for personal data]";
            }

            var lines = cleaned.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                try
                {
                    lines[i] = RedactCore(lines[i]);
                }
                catch (RegexMatchTimeoutException)
                {
                    lines[i] = "[removed: line could not be checked for personal data]";
                }
            }

            return string.Join('\n', lines);
        }
    }

    private static string RedactCore(string text)
    {
        var result = PemPrivateKey().Replace(text, "[key]");
        result = Jwt().Replace(result, "[token]");
        result = Bearer().Replace(result, "Bearer [token]");
        result = AuthScheme().Replace(result, "$1 [token]");
        result = KnownKeys().Replace(result, "[key]");
        result = SecretQueryParameter().Replace(result, "$1[redacted]");
        result = CookieHeader().Replace(result, "$1$2[redacted]");
        result = QuotedSecretAssignment().Replace(result, "$1$2[redacted]$3");
        result = SecretAssignment().Replace(result, "$1$2[redacted]");
        result = Email().Replace(result, "[email]");
        result = IPv4().Replace(result, "[ip]");
        result = IPv6().Replace(result, m => LooksLikeIPv6(m.Value) ? "[ip]" : m.Value);
        result = QuotedOrPathMediaFileName().Replace(result, m => $"[file].{m.Groups["ext"].Value}");
        result = MediaFileName().Replace(result, m => $"[file].{m.Groups["ext"].Value}");
        return result;
    }

    private static string StripControlCharacters(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\n' or '\t' || !char.IsControl(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    // At least three colon-separated groups (a time such as 10:15:30 has two) or a "::", and a hex digit.
    private static bool LooksLikeIPv6(string value) =>
        (value.Count(c => c == ':') >= 3 || value.Contains("::", StringComparison.Ordinal)) && value.Any(char.IsAsciiHexDigit);

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex PemPrivateKey();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]*", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?i)\bbearer\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Bearer();

    // HTTP Authorization header schemes other than Bearer (Basic, Digest, ApiKey, Token, SharedKey, AWS SigV4).
    [GeneratedRegex(@"(?i)\b(authorization\s*[:=]\s*""?(?:basic|digest|apikey|token|sharedkey|aws4-hmac-sha256))\s+[^\s""',;]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex AuthScheme();

    // Anthropic, Google (AIza...), Gemini (AQ.), GitHub, AWS/Wasabi access key ids and Google OAuth tokens.
    [GeneratedRegex(@"\bsk-ant-[A-Za-z0-9_-]{8,}|\bAIza[0-9A-Za-z_-]{30,}|\bAQ\.[A-Za-z0-9_.-]{20,}|\bgh[opusr]_[A-Za-z0-9]{20,}|\bgithub_pat_[A-Za-z0-9_]{20,}|\bAKIA[0-9A-Z]{16}\b|\bya29\.[A-Za-z0-9._-]{16,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex KnownKeys();

    // Query-string values that are credentials: SAS signatures, OAuth codes and tokens, presigned S3 URLs, API keys.
    [GeneratedRegex(@"(?i)([?&](?:sig|se|skoid|sktid|skt|ske|token|access_token|id_token|refresh_token|code|state|key|api_key|apikey|signature|x-amz-signature|x-amz-credential|x-amz-security-token)=)[^&\s""'#]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex SecretQueryParameter();

    // Cookie / Set-Cookie headers often carry multiple semicolon-separated cookies; redact the entire value.
    [GeneratedRegex(@"(?i)\b(set-cookie|cookie)(""?\s*[:=]\s*""?)[^\r\n""]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex CookieHeader();

    // Quoted secret assignments (e.g. JSON or connection strings with spaces inside the secret value).
    [GeneratedRegex(@"(?i)\b([A-Za-z0-9_.-]*(?:api[_-]?key|x-goog-api-key|x-api-key|client[_-]?secret|secret[_-]?access[_-]?key|access[_-]?key(?:[_-]?id)?|account[_-]?key|shared[_-]?access[_-]?(?:key|signature)|private[_-]?key|(?:access|id|refresh|auth|csrf|session|bearer|api|security|canary)[_-]?token|secret|password|passwd|pwd|authorization))(""?\s*[:=]\s*"")[^""\r\n]+("")", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex QuotedSecretAssignment();

    // Unquoted name=value or name: value where the name says the value is a secret (connection strings, headers).
    [GeneratedRegex(@"(?i)\b([A-Za-z0-9_.-]*(?:api[_-]?key|x-goog-api-key|x-api-key|client[_-]?secret|secret[_-]?access[_-]?key|access[_-]?key(?:[_-]?id)?|account[_-]?key|shared[_-]?access[_-]?(?:key|signature)|private[_-]?key|(?:access|id|refresh|auth|csrf|session|bearer|api|security|canary)[_-]?token|secret|password|passwd|pwd|authorization))(\s*[:=]\s*)[^\s""',;&]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex SecretAssignment();

    [GeneratedRegex(@"(?i)[A-Za-z0-9._%+-]+(?:@|%40)[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Email();

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\d.])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex IPv4();

    [GeneratedRegex(@"(?<![\w:])(?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f]{0,4}(?![\w:])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex IPv6();

    // Quoted or path/assignment-bounded photo, video and album ZIP names that contain spaces ("Beach trip 2024.jpg").
    [GeneratedRegex(@"(?i)(?<=[""'/\\=])(?>[\w()'-]+(?: [\w()'-]+)+)\.(?<ext>jpe?g|png|gif|webp|heic|heif|tiff?|bmp|dng|raw|mp4|mov|m4v|avi|3gp|mkv|zip|encrypted|pmv2)\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex QuotedOrPathMediaFileName();

    // Photo, video and album ZIP file names (AI descriptions become file names, docs/adr/0014), legacy archive keys and v2 objects.
    // Atomic groups + matching lookbehind class prevent quadratic backtracking on long runs of parentheses.
    [GeneratedRegex(@"(?i)(?<![\w()-])(?>[\w()-]+)(?:\.(?>[\w()-]+))*\.(?<ext>jpe?g|png|gif|webp|heic|heif|tiff?|bmp|dng|raw|mp4|mov|m4v|avi|3gp|mkv|zip|encrypted|pmv2)\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex MediaFileName();
}
