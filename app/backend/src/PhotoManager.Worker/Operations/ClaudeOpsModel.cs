using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// Claude through Anthropic's C# SDK, as the operations agent's second opinion. Uses the GA Messages API with the
/// workers' own tool loop (each call is a Temporal activity), adaptive thinking (always on for this model) at the
/// configured effort, structured output for the report, and top-level prompt caching. The SDK's retries are off:
/// Temporal retries the activity. The conversation is kept as plain message JSON; thinking blocks go back unchanged,
/// as the model requires.
/// </summary>
public sealed class ClaudeOpsModel : IOpsModel, IDisposable
{
    private readonly OpsClaudeOptions _options;
    private readonly ILogger<ClaudeOpsModel> _logger;
    private readonly Lazy<AnthropicClient> _client;

    /// <summary>Initializes a new instance of the <see cref="ClaudeOpsModel"/> class.</summary>
    /// <param name="options">Agent settings.</param>
    /// <param name="logger">Logger.</param>
    public ClaudeOpsModel(IOptions<OpsOptions> options, ILogger<ClaudeOpsModel> logger)
        : this(options, httpClient: null, logger)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ClaudeOpsModel"/> class with its own HTTP client (tests).</summary>
    /// <param name="options">Agent settings.</param>
    /// <param name="httpClient">The SDK's HTTP client, or <see langword="null"/> for the SDK's own.</param>
    /// <param name="logger">Logger, or <see langword="null"/> for a no-op logger.</param>
    internal ClaudeOpsModel(IOptions<OpsOptions> options, HttpClient? httpClient, ILogger<ClaudeOpsModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.Claude;
        _logger = logger ?? NullLogger<ClaudeOpsModel>.Instance;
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

        if (content.Count == 0)
        {
            throw new InvalidOperationException("A Claude turn requires tool results or user text.");
        }

        messages.Add(new JsonObject { ["role"] = "user", ["content"] = content });

        var outputConfig = request.ResponseSchema is null
            ? new OutputConfig { Effort = Effort(_options.Effort) }
            : new OutputConfig
            {
                Effort = Effort(_options.Effort),
                Format = new JsonOutputFormat { Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.ResponseSchema)! },
            };

        // Include tool definitions only when tool calling is allowed or prior turns in the transcript already contain
        // tool_use/tool_result blocks (Anthropic requires tools to stay declared when tool blocks are in history).
        var includeTools = request.Tools.Count > 0 && (request.AllowTools || HasToolHistory(messages));
        var parameters = new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            System = request.SystemPrompt,
            Messages = messages.Select(m => JsonSerializer.Deserialize<MessageParam>(JsonSerializer.SerializeToElement(m))!).ToList(),
            Tools = includeTools
                ? request.Tools.Select(t => (ToolUnion)new Tool
                {
                    Name = t.Name,
                    Description = t.Description,
                    InputSchema = InputSchema.FromRawUnchecked(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(t.ParametersSchema)!),
                }).ToList()
                : null,
            ToolChoice = includeTools ? (request.AllowTools ? new ToolChoiceAuto() : new ToolChoiceNone()) : null,
            OutputConfig = outputConfig,

            // Cache the system prompt, tools and conversation so far: each call resends them.
            CacheControl = new CacheControlEphemeral(),
        };

        Message message;
        try
        {
            message = await _client.Value.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (AnthropicRateLimitException ex)
        {
            LogApiFailure("rate limited", ex, request, includeTools);
            throw new OpsModelException("Claude is rate limited.", transient: true, ex, TimeSpan.FromSeconds(30));
        }
        catch (Exception ex) when (ex is Anthropic5xxException or AnthropicIOException or AnthropicRequestTimeoutException)
        {
            if (ex is AnthropicApiException api)
            {
                LogApiFailure("unavailable", api, request, includeTools);
            }
            else
            {
                _logger.LogWarning(ex, "Claude API call failed transiently for model {Model}", _options.Model);
            }

            throw new OpsModelException("Claude is unavailable.", transient: true, ex);
        }
        catch (AnthropicApiException ex)
        {
            LogApiFailure("rejected", ex, request, includeTools);
            var detail = SafeErrorDetail(ex as AnthropicServiceException);
            throw new OpsModelException($"Claude refused the request ({(int)ex.StatusCode} {ex.StatusCode}{detail}).", transient: false, ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Claude API call timed out for model {Model} after {Timeout}", _options.Model, _options.RequestTimeout);
            throw new OpsModelException("Claude did not answer in time.", transient: true, ex);
        }

        var stopReason = message.StopReason?.Raw();
        if (string.Equals(stopReason, "refusal", StringComparison.Ordinal))
        {
            _logger.LogWarning("Claude declined to answer for model {Model} (message {MessageId})", _options.Model, message.ID);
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
            else if (block.TryPickThinking(out _) || block.TryPickRedactedThinking(out _))
            {
                // Preserve thinking blocks verbatim so signature verification on subsequent turns cannot break.
                assistant.Add(JsonSerializer.SerializeToNode(block));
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

        if (assistant.Count == 0)
        {
            _logger.LogWarning("Claude returned no usable content blocks for model {Model} (stop_reason={StopReason}, message={MessageId})", _options.Model, stopReason ?? "none", message.ID);
            throw new OpsModelException("Claude gave an empty answer.", transient: false);
        }

        messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = assistant });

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

    private static Effort Effort(string effort) => effort.ToLowerInvariant() switch
    {
        "low" => Anthropic.Models.Messages.Effort.Low,
        "medium" => Anthropic.Models.Messages.Effort.Medium,
        "max" => Anthropic.Models.Messages.Effort.Max,
        "xhigh" => Anthropic.Models.Messages.Effort.Xhigh,
        _ => Anthropic.Models.Messages.Effort.High,
    };

    private static bool HasToolHistory(JsonArray messages)
    {
        foreach (var message in messages)
        {
            if (message?["content"] is not JsonArray blocks)
            {
                continue;
            }

            foreach (var block in blocks)
            {
                if (block?["type"]?.GetValue<string>() is "tool_use" or "tool_result")
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string SafeErrorDetail(AnthropicServiceException? service)
    {
        if (service is null)
        {
            return string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(service.ErrorCode))
        {
            return $", {service.Type ?? "error"}: {service.ErrorCode}";
        }

        if (service.ApiMessage?.Contains("credit balance", StringComparison.OrdinalIgnoreCase) == true)
        {
            return ", invalid_request_error: credit balance too low";
        }

        return string.IsNullOrWhiteSpace(service.Type) ? string.Empty : $", {service.Type}";
    }

    private void LogApiFailure(string outcome, AnthropicApiException ex, OpsModelRequest request, bool includeTools)
    {
        var service = ex as AnthropicServiceException;
        var message = OpsReportParser.Clean(service?.ApiMessage ?? ex.Message, 500, singleLine: true);
        _logger.LogWarning(
            "Claude API {Outcome} for model {Model} (allowTools={AllowTools}, includeTools={IncludeTools}, structuredOutput={HasSchema}): HTTP {StatusCode} type={ErrorType} code={ErrorCode} requestId={RequestId} message={ApiMessage}",
            outcome,
            _options.Model,
            request.AllowTools,
            includeTools,
            request.ResponseSchema is not null,
            (int)ex.StatusCode,
            service?.Type ?? "unknown",
            service?.ErrorCode ?? "none",
            ex.RequestID ?? "none",
            message);
    }
}
