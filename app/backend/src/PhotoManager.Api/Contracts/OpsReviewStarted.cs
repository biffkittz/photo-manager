namespace PhotoManager.Api.Contracts;

/// <summary>A review was started; the page follows it by id (it appears once the worker has recorded it).</summary>
/// <param name="Id">The review.</param>
public sealed record OpsReviewStarted(Guid Id);
