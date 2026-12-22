using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;
using PhotoManager.Worker.Operations;

namespace PhotoManager.Worker.Tests.Operations;

/// <summary>
/// The model adapters against canned API answers: what they send (tools, tool results, schemas, the conversation with
/// thought signatures and thinking blocks kept), what they return, and how failures are classified. No real API is called.
/// </summary>
public sealed class OpsModelTests
{
    private static readonly IReadOnlyList<OpsToolSpec> Tools =
        [new("search_logs", "Log lines.", """{"type":"object","properties":{"app":{"type":"string","enum":["web","worker"]}},"required":["app"],"additionalProperties":false}""")];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IOptions<OpsOptions> Options() => Microsoft.Extensions.Options.Options.Create(new OpsOptions
    {
        Gemini = { ApiKey = "test-gemini-key", Model = "gemini-4-neon" },
        Claude = { ApiKey = "test-claude-key", Model = "claude-opus-5-5" },
    });

    [Fact]
    public async Task Gemini_sends_tools_and_keeps_thought_signatures_for_the_next_call()
    {
        var handler = new RecordingHandler()
            .Respond("""{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"search_logs","args":{"app":"web"}},"thoughtSignature":"c2lnbmF0dXJl"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":1200,"candidatesTokenCount":30,"thoughtsTokenCount":100}}""")
            .Respond("""{"candidates":[{"content":{"role":"model","parts":[{"text":"Nothing more to check."}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":1500,"candidatesTokenCount":10}}""");
        using var model = new GeminiOpsModel(Options(), () => new HttpClient(handler, disposeHandler: false));

        var first = await model.TurnAsync(new OpsModelRequest("system", "[]", "the snapshot", [], Tools, AllowTools: true, ResponseSchema: null), Ct);

        var call = Assert.Single(first.ToolCalls);
        Assert.Equal("search_logs", call.Name);
        Assert.Equal("web", JsonElement.Parse(call.Arguments).GetProperty("app").GetString());
        Assert.Equal(1200, first.InputTokens);
        Assert.Equal(130, first.OutputTokens);
        var sent = JsonElement.Parse(handler.Requests[0].Body);
        Assert.Equal("search_logs", sent.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].GetProperty("name").GetString());
        Assert.Contains("gemini-4-neon", handler.Requests[0].Uri.ToString(), StringComparison.Ordinal);
        Assert.Equal("test-gemini-key", handler.Requests[0].Headers["x-goog-api-key"]);

        var second = await model.TurnAsync(new OpsModelRequest("system", first.Transcript, null, [new OpsToolResult(call.CallId, "search_logs", "<evidence id=\"E11\">rows</evidence>", IsError: false)], Tools, AllowTools: true, ResponseSchema: null), Ct);

        Assert.Empty(second.ToolCalls);
        Assert.Equal("Nothing more to check.", second.Text);
        var history = handler.Requests[1].Body;
        Assert.Contains("c2lnbmF0dXJl", history, StringComparison.Ordinal); // the thought signature went back
        Assert.Contains("functionResponse", history, StringComparison.Ordinal);
        Assert.Contains("E11", history, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gemini_writes_the_report_without_tools_in_json()
    {
        var handler = new RecordingHandler().Respond("""{"candidates":[{"content":{"role":"model","parts":[{"text":"{\"overall\":\"healthy\"}"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":5}}""");
        using var model = new GeminiOpsModel(Options(), () => new HttpClient(handler, disposeHandler: false));

        var turn = await model.TurnAsync(new OpsModelRequest("system", "[]", "write it", [], Tools, AllowTools: false, OpsReportParser.ReportSchema), Ct);

        Assert.Equal("{\"overall\":\"healthy\"}", turn.Text);
        var config = JsonElement.Parse(handler.Requests[0].Body);
        Assert.Equal("application/json", config.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
        Assert.Equal("NONE", config.GetProperty("toolConfig").GetProperty("functionCallingConfig").GetProperty("mode").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    public async Task Gemini_failures_are_classified(HttpStatusCode status, bool transient)
    {
        var handler = new RecordingHandler().Respond("""{"error":{"code":1,"message":"no","status":"X"}}""", status);
        using var model = new GeminiOpsModel(Options(), () => new HttpClient(handler, disposeHandler: false));

        var ex = await Assert.ThrowsAsync<OpsModelException>(() => model.TurnAsync(new OpsModelRequest("s", "[]", "u", [], Tools, true, null), Ct));
        Assert.Equal(transient, ex.Transient);
        Assert.Single(handler.Requests); // the SDK's own retries are off: Temporal retries
    }

    [Theory]
    [InlineData("""{"promptFeedback":{"blockReason":"SAFETY"}}""")]
    [InlineData("""{"candidates":[{"content":{"role":"model","parts":[{"text":"partial"}]},"finishReason":"SAFETY"}]}""")]
    [InlineData("""{"candidates":[{"content":{"role":"model","parts":[]},"finishReason":"PROHIBITED_CONTENT"}]}""")]
    public async Task Gemini_blocked_responses_are_not_retried(string body)
    {
        var handler = new RecordingHandler().Respond(body);
        using var model = new GeminiOpsModel(Options(), () => new HttpClient(handler, disposeHandler: false));

        var ex = await Assert.ThrowsAsync<OpsModelException>(() => model.TurnAsync(new OpsModelRequest("s", "[]", "u", [], Tools, true, null), Ct));
        Assert.False(ex.Transient);
    }

    [Fact]
    public async Task Claude_uses_the_ga_messages_api_and_returns_thinking_unchanged()
    {
        var handler = new RecordingHandler()
            .Respond("""{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"thinking","thinking":"","signature":"sig-1"},{"type":"tool_use","id":"toolu_1","name":"search_logs","input":{"app":"worker"}}],"stop_reason":"tool_use","stop_sequence":null,"usage":{"input_tokens":1000,"output_tokens":50,"cache_creation_input_tokens":0,"cache_read_input_tokens":200}}""")
            .Respond("""{"id":"msg_2","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"text","text":"Done."}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1500,"output_tokens":5}}""");
        using var http = new HttpClient(handler);
        using var model = new ClaudeOpsModel(Options(), http);

        var first = await model.TurnAsync(new OpsModelRequest("system", "[]", "the brief", [], Tools, AllowTools: true, ResponseSchema: null), Ct);

        var call = Assert.Single(first.ToolCalls);
        Assert.Equal(("toolu_1", "search_logs"), (call.CallId, call.Name));
        Assert.Equal(1200, first.InputTokens); // cached input counts
        var body = JsonElement.Parse(handler.Requests[0].Body);
        Assert.Equal("claude-opus-5-5", body.GetProperty("model").GetString());
        Assert.Equal("auto", body.GetProperty("tool_choice").GetProperty("type").GetString());
        Assert.Equal("high", body.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("ephemeral", body.GetProperty("cache_control").GetProperty("type").GetString());
        Assert.False(body.TryGetProperty("fallbacks", out _));
        Assert.False(handler.Requests[0].Headers.ContainsKey("anthropic-beta"));
        Assert.DoesNotContain("beta=true", handler.Requests[0].Uri.ToString(), StringComparison.Ordinal);
        Assert.False(body.TryGetProperty("temperature", out _));
        Assert.False(body.TryGetProperty("thinking", out _)); // always on for this model; effort controls depth

        await model.TurnAsync(new OpsModelRequest("system", first.Transcript, null, [new OpsToolResult("toolu_1", "search_logs", "rows", IsError: false)], Tools, AllowTools: false, OpsReportParser.SecondOpinionSchema), Ct);

        var next = JsonElement.Parse(handler.Requests[1].Body);
        var messages = next.GetProperty("messages");
        var assistant = messages[1].GetProperty("content");
        Assert.Equal("thinking", assistant[0].GetProperty("type").GetString());
        Assert.Equal("sig-1", assistant[0].GetProperty("signature").GetString());
        Assert.Equal("tool_use", assistant[1].GetProperty("type").GetString());
        var result = messages[2].GetProperty("content")[0];
        Assert.Equal(("tool_result", "toolu_1"), (result.GetProperty("type").GetString(), result.GetProperty("tool_use_id").GetString()));
        Assert.Equal("none", next.GetProperty("tool_choice").GetProperty("type").GetString());
        Assert.Equal("json_schema", next.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Claude_omits_tools_and_tool_choice_on_report_turns_without_tool_history()
    {
        var handler = new RecordingHandler()
            .Respond("""{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"text","text":"{\"overall\":\"healthy\",\"summary\":\"ok\",\"reviews\":[],\"additionalFindings\":[]}"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":500,"output_tokens":20}}""");
        using var http = new HttpClient(handler);
        using var model = new ClaudeOpsModel(Options(), http);

        await model.TurnAsync(new OpsModelRequest("system", "[]", "write report", [], Tools, AllowTools: false, OpsReportParser.SecondOpinionSchema), Ct);

        var body = JsonElement.Parse(handler.Requests[0].Body);
        Assert.False(body.TryGetProperty("tools", out _));
        Assert.False(body.TryGetProperty("tool_choice", out _));
        Assert.Equal("json_schema", body.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Claude_surfaces_safe_error_type_and_logs_api_message_on_400()
    {
        var handler = new RecordingHandler().Respond("""{"type":"error","error":{"type":"invalid_request_error","message":"Your credit balance is too low to access the Anthropic API."}}""", HttpStatusCode.BadRequest);
        var logger = new RecordingLogger<ClaudeOpsModel>();
        using var http = new HttpClient(handler);
        using var model = new ClaudeOpsModel(Options(), http, logger);

        var ex = await Assert.ThrowsAsync<OpsModelException>(() => model.TurnAsync(new OpsModelRequest("s", "[]", "u", [], Tools, true, null), Ct));

        Assert.False(ex.Transient);
        Assert.Contains("credit balance too low", ex.Message, StringComparison.Ordinal);
        var entry = Assert.Single(logger.Entries);
        Assert.Contains("invalid_request_error", entry, StringComparison.Ordinal);
        Assert.Contains("Your credit balance is too low", entry, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Claude_rejects_an_empty_assistant_response()
    {
        var handler = new RecordingHandler().Respond("""{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":0}}""");
        using var http = new HttpClient(handler);
        using var model = new ClaudeOpsModel(Options(), http);

        var ex = await Assert.ThrowsAsync<OpsModelException>(() => model.TurnAsync(new OpsModelRequest("s", "[]", "u", [], Tools, true, null), Ct));
        Assert.False(ex.Transient);
        Assert.Contains("empty answer", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData((HttpStatusCode)529, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task Claude_failures_are_classified(HttpStatusCode status, bool transient)
    {
        var handler = new RecordingHandler().Respond("""{"type":"error","error":{"type":"x","message":"no"}}""", status);
        using var http = new HttpClient(handler);
        using var model = new ClaudeOpsModel(Options(), http);

        var ex = await Assert.ThrowsAsync<OpsModelException>(() => model.TurnAsync(new OpsModelRequest("s", "[]", "u", [], Tools, true, null), Ct));
        Assert.Equal(transient, ex.Transient);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_refusal_is_not_retried()
    {
        var handler = new RecordingHandler().Respond("""{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":"refusal","stop_sequence":null,"stop_details":{"type":"refusal","category":null,"explanation":null},"usage":{"input_tokens":10,"output_tokens":0}}""");
        using var http = new HttpClient(handler);
        using var model = new ClaudeOpsModel(Options(), http);

        var ex = await Assert.ThrowsAsync<OpsModelException>(() => model.TurnAsync(new OpsModelRequest("s", "[]", "u", [], Tools, true, null), Ct));
        Assert.False(ex.Transient);
    }

    private sealed class RecordingLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(formatter(state, exception));
    }
}
