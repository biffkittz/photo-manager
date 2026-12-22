using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>A piece of evidence in a review's list (its text is fetched on its own).</summary>
/// <param name="Ordinal">Its ordinal.</param>
/// <param name="Label">Its label (<c>E3</c>), as the models cite it.</param>
/// <param name="Source">The snapshot section or tool.</param>
/// <param name="Title">What was queried.</param>
/// <param name="Status">Whether the query ran.</param>
/// <param name="Link">A link to the source in the Azure portal or Temporal Cloud.</param>
public sealed record OpsEvidenceView(int Ordinal, string Label, string Source, string Title, OpsEvidenceStatus Status, Uri? Link);
