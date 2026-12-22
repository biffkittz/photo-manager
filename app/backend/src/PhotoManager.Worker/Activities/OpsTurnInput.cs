using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Activities;

/// <summary>Input of the activity that makes one model call of the analysis.</summary>
/// <param name="ReviewId">The review.</param>
/// <param name="Agent">The model.</param>
/// <param name="Round">Which call (0 for the first).</param>
public sealed record OpsTurnInput(Guid ReviewId, OpsAgent Agent, int Round);
