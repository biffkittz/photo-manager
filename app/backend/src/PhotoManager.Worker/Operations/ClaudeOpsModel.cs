using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// Claude through Anthropic's C# SDK, as the operations agent's second opinion. Uses the Messages API with the workers'
/// own tool loop (each call is a Temporal activity), adaptive thinking (always on for this model) at the configured
/// effort, structured output for the report, prompt caching, and the server-side refusal fallback. The SDK's retries are
/// off: Temporal retries the activity. The conversation is kept as plain message JSON; thinking blocks go back
/// unchanged, as the model requires.
/// </summary>
public sealed class ClaudeOpsModel : IOpsModel, IDisposable
{
    private const string FallbackBeta = "server-side-fallback-2026-07-01";
    private readonly OpsClaudeOptions _options;
    private readonly Lazy<AnthropicClient> _client;

    /// <summary>Initializes a new instance of the <see cref="ClaudeOpsModel"/> class.</summary>
    /// <param name="options">Agent settings.</param>
    public ClaudeOpsModel(IOptions<OpsOptions> options)
        : this(options, httpClient: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ClaudeOpsModel"/> class with its own HTTP client (tests).</summary>
    /// <param name="options">Agent settings.</param>
    /// <param name="httpClient">The SDK's HTTP client, or <see langword="null"/> for the SDK's own.</param>
    internal ClaudeOpsModel(IOptions<OpsOptions> options, HttpClient? httpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.Claude;
        _client = new Lazy<AnthropicClient>(() => httpClient is null
            ? new AnthropicClient { ApiKey = _options.ApiKey, MaxRetries = 0, Timeout = _options.RequestTimeout }
            : new AnthropicClient { ApiKey = _options.ApiKey, MaxRetries = 0, Timeout = _options.RequestTimeout, HttpClient = httpClient });
    }

    /// <inheritdoc />
    public OpsAgent Agent => OpsAgent.Claude;

    /// <inheritdoc />
    public string ModelId => _options.Model;

    /// <inheritdoc />
    public async Task<OpsModelTurn> TurnAsync(OpsModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var messages = string.IsNullOrWhiteSpace(request.Transcript) ? new JsonArray() : JsonNode.Parse(request.Transcript)!.AsArray();

        // Tool results first, then any text, in one user message (as the API requires).
        var content = new JsonArray();
        foreach (var result in request.ToolResults)
        {
            content.Add(new JsonObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = result.CallId,
                ["content"] = result.Content,
                ["is_error"] = result.IsError,
            });
        }

        if (!string.IsNullOrEmpty(request.UserText))
        {
            content.Add(new JsonObject { ["type"] = "text", ["text"] = request.UserText });
        }

        messages.Add(new JsonObject { ["role"] = "user", ["content"] = content });

        var outputConfig = new BetaOutputConfig { Effort = Effort(_options.Effort) };
        if (request.ResponseSchema is not null)
        {
            outputConfig = new BetaOutputConfig
            {
                Effort = Effort(_options.Effort),
                Format = new BetaJsonOutputFormat { Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.ResponseSchema)! },
            };
        }

        var parameters = new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            System = request.SystemPrompt,
            Messages = messages.Select(m => new BetaMessageParam(JsonSerializer.SerializeToElement(m))).ToList(),
            Tools = request.Tools.Select(t => (BetaToolUnion)new BetaTool
            {
                Name = t.Name,
                Description = t.Description,
                InputSchema = InputSchema.FromRawUnchecked(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(t.ParametersSchema)!),
            }).ToList(),
            ToolChoice = request.AllowTools ? new BetaToolChoiceAuto() : new BetaToolChoiceNone(),
            OutputConfig = outputConfig,

            // Cache the system prompt, tools and conversation so far: each call resends them.
            CacheControl = new BetaCacheControlEphemeral(),

            // A refusal by the safety classifiers is answered by a fallback model within the same call.
            Betas = [FallbackBeta],
            Fallbacks = new BetaFallbacksParam(new Default()),
        };

        BetaMessage message;
        try
        {
            message = await _client.Value.Beta.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (AnthropicRateLimitException ex)
        {
            throw new OpsModelException("Claude is rate limited.", transient: true, ex, TimeSpan.FromSeconds(30));
        }
        catch (Exception ex) when (ex is Anthropic5xxException or AnthropicIOException or AnthropicRequestTimeoutException)
        {
            throw new OpsModelException("Claude is unavailable.", transient: true, ex);
        }
        catch (AnthropicApiException ex)
        {
            throw new OpsModelException($"Claude refused the request ({(int)ex.StatusCode} {ex.StatusCode}).", transient: false, ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OpsModelException("Claude did not answer in time.", transient: true, ex);
        }

        var stopReason = message.StopReason?.Raw();
        if (string.Equals(stopReason, "refusal", StringComparison.Ordinal))
        {
            throw new OpsModelException("Claude declined to answer.", transient: false);
        }

        var assistant = new JsonArray();
        var calls = new List<OpsRequestedCall>();
        var text = new System.Text.StringBuilder();
        foreach (var block in message.Content)
        {
            if (block.TryPickText(out var t))
            {
                assistant.Add(new JsonObject { ["type"] = "text", ["text"] = t.Text });
                text.Append(t.Text);
            }
            else if (block.TryPickThinking(out var thinking))
            {
                assistant.Add(new JsonObject { ["type"] = "thinking", ["thinking"] = thinking.Thinking, ["signature"] = thinking.Signature });
            }
            else if (block.TryPickRedactedThinking(out var redacted))
            {
                assistant.Add(new JsonObject { ["type"] = "redacted_thinking", ["data"] = redacted.Data });
            }
            else if (block.TryPickToolUse(out var use))
            {
                var arguments = JsonSerializer.SerializeToNode(use.Input) ?? new JsonObject();
                assistant.Add(new JsonObject { ["type"] = "tool_use", ["id"] = use.ID, ["name"] = use.Name, ["input"] = arguments });
                calls.Add(new OpsRequestedCall(use.ID, use.Name, arguments.ToJsonString()));
            }
        }

        if (calls.Count == 0 && string.Equals(stopReason, "max_tokens", StringComparison.Ordinal))
        {
            throw new OpsModelException("Claude's answer was cut off at the output token limit.", transient: true);
        }

        if (assistant.Count > 0)
        {
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = assistant });
        }

        var usage = message.Usage;
        var input = usage.InputTokens + (usage.CacheCreationInputTokens ?? 0) + (usage.CacheReadInputTokens ?? 0);
        return new OpsModelTurn(messages.ToJsonString(), calls, text.ToString(), input, usage.OutputTokens);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }

    private static Anthropic.Models.Beta.Messages.Effort Effort(string effort) => effort.ToLowerInvariant() switch
    {
        "low" => Anthropic.Models.Beta.Messages.Effort.Low,
        "medium" => Anthropic.Models.Beta.Messages.Effort.Medium,
        "max" => Anthropic.Models.Beta.Messages.Effort.Max,
        "xhigh" => Anthropic.Models.Beta.Messages.Effort.Xhigh,
        _ => Anthropic.Models.Beta.Messages.Effort.High,
    };
}
