using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Activities;

/// <summary>Input of the activity that records a review's stage.</summary>
/// <param name="ReviewId">The review.</param>
/// <param name="Stage">The stage it moves to.</param>
public sealed record OpsStageInput(Guid ReviewId, OpsStage Stage);
