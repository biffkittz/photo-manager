using System.Collections.Concurrent;
using PhotoManager.Core.Operations;
using PhotoManager.Worker.Activities;
using Temporalio.Activities;

namespace PhotoManager.Worker.Tests.Workflows;

/// <summary>Scripted stand-ins for the operations agent's activities, registered under the real names.</summary>
public sealed class FakeOpsActivities
{
    public ConcurrentQueue<string> Calls { get; } = new();

    public bool ReviewAllowed { get; set; } = true;

    public bool SecondOpinionAllowed { get; set; } = true;

    /// <summary>The model's answers per agent, in order: the tool calls it asks for (empty: done).</summary>
    public Dictionary<OpsAgent, Queue<Guid[]>> Turns { get; } = new()
    {
        [OpsAgent.Gemini] = new(),
        [OpsAgent.Claude] = new(),
    };

    public Dictionary<OpsAgent, OpsSeverity?> Highest { get; } = new() { [OpsAgent.Gemini] = null, [OpsAgent.Claude] = null };

    public Dictionary<OpsAgent, Exception?> ReportFailure { get; } = new() { [OpsAgent.Gemini] = null, [OpsAgent.Claude] = null };

    public ConcurrentQueue<OpsFinishInput> FinishedReviews { get; } = new();

    public ConcurrentQueue<OpsFinishInput> FinishedSecondOpinions { get; } = new();

    public ConcurrentQueue<OpsBeginInput> SecondOpinionStarts { get; } = new();

    public Exception? CanaryFailure { get; set; }

    [Activity("BeginOpsReview")]
    public OpsBeginResult Begin(OpsBeginInput input)
    {
        Calls.Enqueue("begin");
        return new OpsBeginResult(ReviewAllowed);
    }

    [Activity("SetOpsStage")]
    public void Stage(OpsStageInput input) => Calls.Enqueue($"stage:{input.Stage}");

    [Activity("CollectOpsSnapshot")]
    public void Snapshot(OpsSnapshotInput input) => Calls.Enqueue($"snapshot:{input.Section}");

    [Activity("TakeOpsTurn")]
    public OpsTurnResult Turn(OpsTurnInput input)
    {
        Calls.Enqueue($"turn:{input.Agent}:{input.Round}");
        var queue = Turns[input.Agent];
        var calls = queue.Count > 0 ? queue.Dequeue() : [];
        return new OpsTurnResult(calls, Done: calls.Length == 0);
    }

    [Activity("RunOpsTool")]
    public void Tool(OpsToolInput input) => Calls.Enqueue($"tool:{input.ToolCallId}");

    [Activity("WriteOpsReport")]
    public OpsReportResult Report(OpsReportInput input)
    {
        Calls.Enqueue($"report:{input.Agent}");
        if (ReportFailure[input.Agent] is { } failure)
        {
            throw failure;
        }

        return new OpsReportResult(Highest[input.Agent], Highest[input.Agent] is null ? 0 : 1);
    }

    [Activity("FinishOpsReview")]
    public void FinishReview(OpsFinishInput input)
    {
        Calls.Enqueue("finish-review");
        FinishedReviews.Enqueue(input);
    }

    [Activity("BeginOpsSecondOpinion")]
    public OpsBeginResult BeginSecondOpinion(OpsBeginInput input)
    {
        Calls.Enqueue("begin-second-opinion");
        SecondOpinionStarts.Enqueue(input);
        return new OpsBeginResult(SecondOpinionAllowed);
    }

    [Activity("FinishOpsSecondOpinion")]
    public void FinishSecondOpinion(OpsFinishInput input)
    {
        Calls.Enqueue("finish-second-opinion");
        FinishedSecondOpinions.Enqueue(input);
    }

    [Activity("CheckOpsCanary")]
    public void Canary()
    {
        Calls.Enqueue("canary");
        if (CanaryFailure is not null)
        {
            throw CanaryFailure;
        }
    }
}
