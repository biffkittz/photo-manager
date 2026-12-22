using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;
using Azure;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// <see cref="IOpsAzureReader"/> over the Log Analytics and Resource Manager REST APIs, with the worker's managed identity.
/// Deliberately small: one POST (a log query, which reads) and GET requests to paths under <c>/subscriptions/</c>, so it
/// is easy to see that the agent cannot change anything.
/// </summary>
/// <param name="http">HTTP client (timeout set at registration).</param>
/// <param name="credential">The worker's Azure credential.</param>
/// <param name="options">Agent settings.</param>
public sealed class AzureRestReader(HttpClient http, TokenCredential credential, IOptions<OpsOptions> options) : IOpsAzureReader
{
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private static readonly Uri LogsEndpoint = new("https://api.loganalytics.io/");
    private static readonly Uri ArmEndpoint = new("https://management.azure.com/");
    private static readonly string[] LogsScope = ["https://api.loganalytics.io/.default"];
    private static readonly string[] ArmScope = ["https://management.azure.com/.default"];

    /// <inheritdoc />
    public async Task<OpsLogTable> QueryLogsAsync(OpsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var workspace = options.Value.Azure.LogAnalyticsWorkspaceId;
        if (!Guid.TryParse(workspace, out var workspaceId))
        {
            throw new OpsSourceException("Ops:Azure:LogAnalyticsWorkspaceId is not configured.", transient: false);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(LogsEndpoint, $"v1/workspaces/{workspaceId:D}/query"))
        {
            Content = JsonContent.Create(new LogQueryBody(query.Kql, XmlConvert.ToString(query.Window))),
        };
        using var document = await SendAsync(request, LogsScope, cancellationToken).ConfigureAwait(false);
        return ReadTable(document.RootElement);
    }

    /// <inheritdoc />
    public async Task<JsonDocument> GetAsync(string path, string apiVersion, string? query, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentException.ThrowIfNullOrEmpty(apiVersion);

        // Only resource paths built from configuration reach here; refuse anything that could leave Resource Manager's
        // subscription tree or smuggle in a query.
        if (!path.StartsWith("/subscriptions/", StringComparison.OrdinalIgnoreCase)
            || path.Contains("..", StringComparison.Ordinal)
            || path.Contains("//", StringComparison.Ordinal)
            || path.IndexOfAny(['?', '#', '\\', '%', ' ']) >= 0)
        {
            throw new ArgumentException("Not a Resource Manager resource path.", nameof(path));
        }

        var uri = new Uri(ArmEndpoint, $"{path.TrimStart('/')}?api-version={Uri.EscapeDataString(apiVersion)}{(query is null ? string.Empty : "&" + query)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        return await SendAsync(request, ArmScope, cancellationToken).ConfigureAwait(false);
    }

    private static OpsLogTable ReadTable(JsonElement root)
    {
        if (!root.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Array || tables.GetArrayLength() == 0)
        {
            return new OpsLogTable([], []);
        }

        var table = tables[0];
        var columns = table.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString() ?? string.Empty).ToList();
        var rows = new List<IReadOnlyList<string>>();
        foreach (var row in table.GetProperty("rows").EnumerateArray())
        {
            rows.Add(row.EnumerateArray().Select(Text).ToList());
        }

        return new OpsLogTable(columns, rows);
    }

    private static string Text(JsonElement cell) => cell.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        JsonValueKind.String => cell.GetString() ?? string.Empty,
        _ => cell.GetRawText(),
    };

    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, string[] scope, CancellationToken cancellationToken)
    {
        AccessToken token;
        try
        {
            token = await credential.GetTokenAsync(new TokenRequestContext(scope), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationFailedException ex)
        {
            throw new OpsSourceException("Azure authentication failed.", ex, transient: true);
        }
        catch (RequestFailedException ex)
        {
            throw new OpsSourceException("Azure token service could not be reached.", ex, transient: true);
        }
        catch (HttpRequestException ex)
        {
            throw new OpsSourceException("Azure token service could not be reached.", ex, transient: true);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OpsSourceException("Azure authentication did not finish in time.", ex, transient: true);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new OpsSourceException("Azure could not be reached.", ex, transient: true);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OpsSourceException("Azure did not answer in time.", ex, transient: true);
        }

        using (response)
        {
            byte[] body;
            try
            {
                body = await ReadBoundedAsync(response.Content, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                throw new OpsSourceException("Azure's response could not be read.", ex, transient: true);
            }
            catch (HttpRequestException ex)
            {
                throw new OpsSourceException("Azure's response could not be read.", ex, transient: true);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new OpsSourceException("Azure did not finish answering in time.", ex, transient: true);
            }

            if (response.IsSuccessStatusCode)
            {
                try
                {
                    return JsonDocument.Parse(body);
                }
                catch (JsonException ex)
                {
                    throw new OpsSourceException("Azure answered with something that is not JSON.", ex);
                }
            }

            var status = (int)response.StatusCode;
            var transient = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || status >= 500;
            throw new OpsSourceException($"Azure answered {status} {response.StatusCode}{ErrorCode(body)}.", transient);
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new OpsSourceException("Azure's answer was too large.", transient: false);
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    // The service's short error code and message (for example "BadArgumentError: 'ContainerAppSystemLogs_CL' could not be
    // resolved"), redacted and cut short: it explains to the model why a source is unavailable.
    private static string ErrorCode(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            var code = error.TryGetProperty("code", out var c) ? c.GetString() : null;
            var message = error.TryGetProperty("message", out var m) ? m.GetString() : null;
            if (error.TryGetProperty("innererror", out var inner) && inner.TryGetProperty("message", out var innerMessage))
            {
                message = innerMessage.GetString() ?? message;
            }

            var text = OpsReportParser.Clean($"{code}: {message}", 300, singleLine: true);
            return text.Length > 2 ? $" ({text})" : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private sealed record LogQueryBody(
        [property: System.Text.Json.Serialization.JsonPropertyName("query")] string Query,
        [property: System.Text.Json.Serialization.JsonPropertyName("timespan")] string Timespan);
}
