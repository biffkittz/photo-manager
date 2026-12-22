using PhotoManager.Core.Operations;

namespace PhotoManager.Core.Tests.Operations;

/// <summary>Personal data and secrets never reach a model or the Operations page (docs/adr/0016-operations-agent.md).</summary>
public sealed class OpsRedactorTests
{
    [Theory]
    [InlineData("Sign-in by grandma.smith@example.com failed", "Sign-in by [email] failed")]
    [InlineData("client 203.0.113.42 sent 3 requests", "client [ip] sent 3 requests")]
    [InlineData("from 2001:db8::8a2e:370:7334 at noon", "from [ip] at noon")]
    [InlineData("Authorization: Bearer abcdefghijklmnop123", "Authorization: [redacted] [token]")]
    [InlineData("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U here", "token [token] here")]
    [InlineData("key sk-ant-api03-abcdefghijklmnop in a log", "key [key] in a log")]
    [InlineData("key AIzaSyA1234567890abcdefghijklmnopqrstuv0 in a log", "key [key] in a log")]
    [InlineData("GET https://acct.blob.core.windows.net/c/b?sv=2024&sig=abc%2Fdef&se=2026", "GET https://acct.blob.core.windows.net/c/b?sv=2024&sig=[redacted]&se=[redacted]")]
    [InlineData("/signin-google?code=4/0AbcDEF&state=xyz", "/signin-google?code=[redacted]&state=[redacted]")]
    [InlineData("Host=db;Password=hunter2;Port=5432", "Host=db;Password=[redacted];Port=5432")]
    [InlineData("{\"api_key\": \"abc123\"}", "{\"api_key\": \"[redacted]\"}")]
    [InlineData("Described woman_and_boy_smiling_on_the_beach.jpg in 80 s", "Described [file].jpg in 80 s")]
    [InlineData("Read 2024-05-01/IMG_1234.JPG.encrypted", "Read 2024-05-01/[file].encrypted")]
    [InlineData("Authorization: Basic dXNlcjpwYXNz", "Authorization: [redacted] [token]")]
    [InlineData("Cookie: __Host-session=abc123; theme=dark", "Cookie: [redacted]")]
    [InlineData("ArchivePassword=supersecret;User=admin", "ArchivePassword=[redacted];User=admin")]
    [InlineData("password=\"my secret phrase\" done", "password=\"[redacted]\" done")]
    [InlineData("token ghp_1234567890abcdefghij1234567890abcdef", "token [key]")]
    [InlineData("aws AKIAIOSFODNN7EXAMPLE in log", "aws [key] in log")]
    [InlineData("oauth ya29.a0AfH6SMBx1234567890abcdefghij", "oauth [key]")]
    [InlineData("GET /invite?user=grandma%40example.com", "GET /invite?user=[email]")]
    [InlineData("Exported \"family beach photo 2024.jpg\" ok", "Exported \"[file].jpg\" ok")]
    [InlineData("Created /tmp/summer vacation.zip", "Created /tmp/[file].zip")]
    public void Removes_personal_data_and_secrets(string text, string expected) =>
        Assert.Equal(expected, OpsRedactor.Redact(text));

    [Fact]
    public void Removes_pem_private_keys()
    {
        var input = "before\n-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcw\n-----END PRIVATE KEY-----\nafter";
        Assert.Equal("before\n[key]\nafter", OpsRedactor.Redact(input));
    }

    [Fact]
    public void Handles_pathological_parentheses_without_catastrophic_backtracking()
    {
        var input = new string('(', 10_000) + "photo.jpg";
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = OpsRedactor.Redact(input);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Redaction took {stopwatch.Elapsed}");
        Assert.DoesNotContain("photo.jpg", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GET /api/photos answered 500 in 1234 ms")]
    [InlineData("2026-12-01T10:15:30.123Z ContainerTerminated (exit code 137)")]
    [InlineData("photo 0199a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b, operation 4bf92f3577b34da6a3ce929d0e0e4736")]
    [InlineData("revision ca-photo-web--0000012 at 12:30:45")]
    [InlineData("statusCode: 503, token_count: 12")]
    [InlineData("token expired while refreshing session")]
    public void Keeps_what_a_diagnosis_needs(string text) =>
        Assert.Equal(text, OpsRedactor.Redact(text));

    [Fact]
    public void Removes_control_characters_but_keeps_line_breaks() =>
        Assert.Equal("a\nb\tc", OpsRedactor.Redact("a\nb\tc\u0007\u001b"));

    [Fact]
    public void Null_and_empty_are_empty()
    {
        Assert.Equal(string.Empty, OpsRedactor.Redact(null));
        Assert.Equal(string.Empty, OpsRedactor.Redact(string.Empty));
    }
}
