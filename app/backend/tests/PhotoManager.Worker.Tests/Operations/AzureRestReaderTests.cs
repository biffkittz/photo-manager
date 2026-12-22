using System.Net;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using PhotoManager.Worker.Operations;

namespace PhotoManager.Worker.Tests.Operations;

/// <summary>The Azure client reads, and only reads, under the subscription; failures are classified for retries.</summary>
public sealed class AzureRestReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AzureRestReader Reader(RecordingHandler handler) =>
        new(new HttpClient(handler), new StaticCredential(), Options.Create(OpsToolboxTests.Settings()));

    [Theory]
    [InlineData("/providers/Microsoft.Authorization/roleAssignments")]
    [InlineData("/subscriptions/x/../../providers/y")]
    [InlineData("/subscriptions/x?api-version=1&evil=1")]
    [InlineData("/subscriptions//x")]
    [InlineData("/subscriptions/x%2F..%2Fy")]
    public async Task Refuses_paths_outside_the_subscription_tree(string path)
    {
        var handler = new RecordingHandler();
        await Assert.ThrowsAsync<ArgumentException>(() => Reader(handler).GetAsync(path, "2024-03-01", null, Ct));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Reads_with_get_and_a_bearer_token()
    {
        var handler = new RecordingHandler().Respond("""{"properties":{}}""");
        using var document = await Reader(handler).GetAsync("/subscriptions/s/resourceGroups/rg/providers/Microsoft.App/containerApps/ca", "2024-03-01", null, Ct);

        var (method, uri, _, headers) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, method);
        Assert.Equal("https://management.azure.com/subscriptions/s/resourceGroups/rg/providers/Microsoft.App/containerApps/ca?api-version=2024-03-01", uri.ToString());
        Assert.Equal("Bearer test-token", headers["authorization"]);
    }

    [Fact]
    public async Task Queries_the_configured_workspace_and_reads_the_first_table()
    {
        var handler = new RecordingHandler().Respond("""{"tables":[{"name":"PrimaryResult","columns":[{"name":"A","type":"string"},{"name":"N","type":"long"}],"rows":[["x",3],[null,4]]}]}""");
        var table = await Reader(handler).QueryLogsAsync(new OpsQuery("t", "AppTraces | take 1", TimeSpan.FromDays(1)), Ct);

        Assert.Equal(["A", "N"], table.Columns);
        Assert.Equal(["x", "3"], table.Rows[0]);
        Assert.Equal(string.Empty, table.Cell(table.Rows[1], "A"));
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.loganalytics.io/v1/workspaces/00000000-0000-0000-0000-000000000002/query", request.Uri.ToString());
        Assert.Contains("\"timespan\":\"P1D\"", request.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task Failures_are_classified_with_the_services_error_code(HttpStatusCode status, bool transient)
    {
        var handler = new RecordingHandler().Respond("""{"error":{"code":"BadArgumentError","message":"x","innererror":{"message":"'ContainerAppSystemLogs_CL' could not be resolved"}}}""", status);
        var ex = await Assert.ThrowsAsync<OpsSourceException>(() => Reader(handler).QueryLogsAsync(new OpsQuery("t", "q", TimeSpan.FromHours(1)), Ct));

        Assert.Equal(transient, ex.Transient);
        Assert.Contains("could not be resolved", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Token_acquisition_failures_become_transient_source_exceptions()
    {
        var reader = new AzureRestReader(new HttpClient(new RecordingHandler()), new FailingCredential(), Options.Create(OpsToolboxTests.Settings()));

        var ex = await Assert.ThrowsAsync<OpsSourceException>(() => reader.QueryLogsAsync(new OpsQuery("t", "q", TimeSpan.FromHours(1)), Ct));
        Assert.True(ex.Transient);
    }

    [Fact]
    public async Task Body_read_failures_become_transient_source_exceptions()
    {
        var reader = new AzureRestReader(new HttpClient(new BrokenBodyHandler()), new StaticCredential(), Options.Create(OpsToolboxTests.Settings()));

        var ex = await Assert.ThrowsAsync<OpsSourceException>(() => reader.QueryLogsAsync(new OpsQuery("t", "q", TimeSpan.FromHours(1)), Ct));
        Assert.True(ex.Transient);
    }

    private sealed class StaticCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("test-token", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class FailingCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new AuthenticationFailedException("IMDS unavailable");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new AuthenticationFailedException("IMDS unavailable");
    }

    private sealed class BrokenBodyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) });
    }

    private sealed class BrokenStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => 0;

        public override long Position { get; set; }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection reset");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("connection reset");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
