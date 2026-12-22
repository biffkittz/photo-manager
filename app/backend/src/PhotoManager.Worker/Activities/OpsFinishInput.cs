namespace PhotoManager.Worker.Activities;

/// <summary>Input of the activities that record how a review or second opinion ended.</summary>
/// <param name="ReviewId">The review.</param>
/// <param name="Succeeded">True when it completed.</param>
/// <param name="Message">Why it failed (our words, shown on the Operations page), or <see langword="null"/>.</param>
public sealed record OpsFinishInput(Guid ReviewId, bool Succeeded, string? Message);
