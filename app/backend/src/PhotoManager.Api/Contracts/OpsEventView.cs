using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>A line of a review's timeline.</summary>
/// <param name="Id">Increasing id.</param>
/// <param name="At">When it happened.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Message">The workers' message.</param>
public sealed record OpsEventView(long Id, DateTimeOffset At, OpsEventKind Kind, string Message);
