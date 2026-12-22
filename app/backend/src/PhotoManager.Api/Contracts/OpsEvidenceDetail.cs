using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>One piece of evidence with its (redacted) text, as the models saw it.</summary>
/// <param name="Ordinal">Its ordinal.</param>
/// <param name="Label">Its label (<c>E3</c>).</param>
/// <param name="Source">The snapshot section or tool.</param>
/// <param name="Title">What was queried.</param>
/// <param name="Status">Whether the query ran.</param>
/// <param name="Link">A link to the source.</param>
/// <param name="Detail">The result.</param>
/// <param name="CollectedAt">When it was collected.</param>
public sealed record OpsEvidenceDetail(int Ordinal, string Label, string Source, string Title, OpsEvidenceStatus Status, Uri? Link, string Detail, DateTimeOffset CollectedAt);
