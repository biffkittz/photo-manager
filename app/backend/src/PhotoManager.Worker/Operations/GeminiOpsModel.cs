using System.Globalization;
using System.Text.Json;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// Gemini through Google's Gen AI SDK, as the operations agent's reviewer. Function calling is manual (the workers run
/// the tools as separate activities), the SDK's retries are off (Temporal retries the activity), and the model's answer
/// is kept as it came, thought signatures included: Gemini needs them back with the next request.
/// </summary>
public sealed class GeminiOpsModel : IOpsModel, IDisposable
{
    private readonly OpsGeminiOptions _options;
    private readonly Lazy<Client> _client;

    /// <summary>Initializes a new instance of the <see cref="GeminiOpsModel"/> class.</summary>
    /// <param name="options">Agent settings.</param>
    public GeminiOpsModel(IOptions<OpsOptions> options)
        : this(options, httpClientFactory: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="GeminiOpsModel"/> class with its own HTTP client (tests).</summary>
    /// <param name="options">Agent settings.</param>
    /// <param name="httpClientFactory">Creates the SDK's HTTP client, or <see langword="null"/> for the SDK's own.</param>
    internal GeminiOpsModel(IOptions<OpsOptions> options, Func<HttpClient>? httpClientFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.Gemini;
        _client = new Lazy<Client>(() => new Client(
            apiKey: _options.ApiKey,
            httpOptions: new HttpOptions
            {
                Timeout = (int)_options.RequestTimeout.TotalMilliseconds,
                RetryOptions = new HttpRetryOptions { Attempts = 1 },
            },
            clientOptions: httpClientFactory is null ? null : new ClientOptions { HttpClientFactory = httpClientFactory }));
    }

    /// <inheritdoc />
    public OpsAgent Agent => OpsAgent.Gemini;

    /// <inheritdoc />
    public string ModelId => _options.Model;

    /// <inheritdoc />
    public async Task<OpsModelTurn> TurnAsync(OpsModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var contents = Read(request.Transcript);
        var parts = new List<Part>();
        foreach (var result in request.ToolResults)
        {
            parts.Add(new Part
            {
                FunctionResponse = new FunctionResponse
                {
                    Id = result.CallId.StartsWith(GeneratedIdPrefix, StringComparison.Ordinal) ? null : result.CallId,
                    Name = result.Name,
                    Response = new Dictionary<string, object> { [result.IsError ? "error" : "output"] = result.Content },
                },
            });
        }

        if (!string.IsNullOrEmpty(request.UserText))
        {
            parts.Add(new Part { Text = request.UserText });
        }

        contents.Add(new Content { Role = "user", Parts = parts });
        var config = new GenerateContentConfig
        {
            SystemInstruction = new Content { Parts = [new Part { Text = request.SystemPrompt }] },
            Tools =
            [
                new Tool
                {
                    FunctionDeclarations = request.Tools.Select(t => new FunctionDeclaration
                    {
                        Name = t.Name,
                        Description = t.Description,
                        ParametersJsonSchema = JsonSerializer.Deserialize<JsonElement>(t.ParametersSchema),
                    }).ToList(),
                },
            ],
            ToolConfig = new ToolConfig
            {
                FunctionCallingConfig = new FunctionCallingConfig { Mode = request.AllowTools ? FunctionCallingConfigMode.Auto : FunctionCallingConfigMode.None },
            },
            ThinkingConfig = new ThinkingConfig { ThinkingLevel = Level(_options.ThinkingLevel) },
            MaxOutputTokens = _options.MaxOutputTokens,
        };
        if (request.ResponseSchema is not null)
        {
            config.ResponseMimeType = "application/json";
            config.ResponseJsonSchema = JsonSerializer.Deserialize<JsonElement>(request.ResponseSchema);
        }

        GenerateContentResponse response;
        try
        {
            response = await _client.Value.Models.GenerateContentAsync(_options.Model, contents, config, cancellationToken).ConfigureAwait(false);
        }
        catch (ClientError ex)
        {
            var transient = ex.StatusCode is 408 or 429;
            throw new OpsModelException($"Gemini refused the request ({ex.StatusCode} {ex.Status}).", transient, ex, transient ? TimeSpan.FromSeconds(30) : null);
        }
        catch (ServerError ex)
        {
            throw new OpsModelException($"Gemini is unavailable ({ex.StatusCode} {ex.Status}).", transient: true, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new OpsModelException("Gemini could not be reached.", transient: true, ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OpsModelException("Gemini did not answer in time.", transient: true, ex);
        }

        if (response.PromptFeedback?.BlockReason is { } blockReason && blockReason != BlockedReason.BlockedReasonUnspecified)
        {
            throw new OpsModelException($"Gemini blocked the prompt ({blockReason}).", transient: false);
        }

        var candidate = response.Candidates?.FirstOrDefault()
            ?? throw new OpsModelException("Gemini gave no answer (the request may have been blocked).", transient: false);
        if (IsBlocked(candidate.FinishReason))
        {
            throw new OpsModelException($"Gemini blocked the response ({candidate.FinishReason}).", transient: false);
        }

        var answer = candidate.Content ?? new Content { Role = "model", Parts = [] };
        answer.Role ??= "model";
        answer.Parts ??= [];
        contents.Add(answer);

        var calls = new List<OpsRequestedCall>();
        foreach (var part in answer.Parts.Where(p => p.FunctionCall is not null))
        {
            var call = part.FunctionCall!;
            calls.Add(new OpsRequestedCall(
                call.Id ?? string.Create(CultureInfo.InvariantCulture, $"{GeneratedIdPrefix}{contents.Count}-{calls.Count}"),
                call.Name ?? string.Empty,
                JsonSerializer.Serialize(call.Args ?? [])));
        }

        var text = string.Concat(answer.Parts.Where(p => p.Thought != true && p.Text is not null).Select(p => p.Text));
        if (calls.Count == 0 && candidate.FinishReason == FinishReason.MaxTokens)
        {
            throw new OpsModelException("Gemini's answer was cut off at the output token limit.", transient: true);
        }

        var usage = response.UsageMetadata;
        return new OpsModelTurn(
            JsonSerializer.Serialize(contents),
            calls,
            text,
            usage?.PromptTokenCount ?? 0,
            (usage?.CandidatesTokenCount ?? 0) + (usage?.ThoughtsTokenCount ?? 0));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }

    // Gemini may leave call ids out; the workers then make one up, and send the response by name (and in order) only.
    private const string GeneratedIdPrefix = "gemini-call-";

    private static List<Content> Read(string transcript) =>
        string.IsNullOrWhiteSpace(transcript) ? [] : JsonSerializer.Deserialize<List<Content>>(transcript) ?? [];

    private static ThinkingLevel Level(string level) => level.ToLowerInvariant() switch
    {
        "low" => ThinkingLevel.Low,
        "high" => ThinkingLevel.High,
        "xhigh" => ThinkingLevel.Xhigh,
        _ => ThinkingLevel.Medium,
    };

    private static bool IsBlocked(FinishReason? reason) =>
        reason == FinishReason.Safety
        || reason == FinishReason.ProhibitedContent
        || reason == FinishReason.Blocklist
        || reason == FinishReason.Recitation
        || reason == FinishReason.Spii
        || reason == FinishReason.ImageSafety
        || reason == FinishReason.ImageProhibitedContent
        || reason == FinishReason.ModelArmor;
}
