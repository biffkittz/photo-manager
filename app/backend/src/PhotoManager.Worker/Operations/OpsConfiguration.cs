namespace PhotoManager.Worker.Operations;

/// <summary>Startup checks of the operations agent's settings.</summary>
public static class OpsConfiguration
{
    /// <summary>Whether the Azure settings are complete and safe to put into queries and paths.</summary>
    /// <param name="azure">The settings.</param>
    /// <returns>True when valid.</returns>
    public static bool AzureIsValid(OpsAzureOptions azure)
    {
        ArgumentNullException.ThrowIfNull(azure);
        return Guid.TryParse(azure.SubscriptionId, out _)
            && Kql.IsSafeText(azure.ResourceGroup) && !string.IsNullOrEmpty(azure.ResourceGroup)
            && Guid.TryParse(azure.LogAnalyticsWorkspaceId, out _)
            && azure.Resources.Count > 0
            && azure.Resources.Any(r => r.Value.Kind == OpsResourceKind.ContainerApp)
            && azure.Resources.All(r => IsResource(r.Key, r.Value));
    }

    /// <summary>Whether the limits are usable.</summary>
    /// <param name="options">The settings.</param>
    /// <returns>True when valid.</returns>
    public static bool LimitsAreValid(OpsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.MaxReviewsPerDay > 0
            && options.MaxSecondOpinionsPerDay > 0
            && options.MaxToolRounds >= 0
            && options.MaxSecondOpinionToolRounds >= 0
            && options.MaxToolCallsPerRound > 0
            && options.MaxInputTokensPerReview > 0
            && options.MaxInputTokensPerSecondOpinion > 0
            && options.MaxEvidenceCharacters >= 1000
            && options.MaxConcurrentActivities > 0
            && options.CanaryInterval >= TimeSpan.FromSeconds(10);
    }

    private static bool IsResource(string key, OpsResourceOptions resource) =>
        Kql.IsSafeText(key) && key.Length is > 0 and <= 40
        && resource.Id.StartsWith("/subscriptions/", StringComparison.OrdinalIgnoreCase)
        && Kql.IsSafeText(OpsCatalog.NameOf(resource))
        && !resource.Id.Contains("..", StringComparison.Ordinal)
        && resource.Id.Length <= 400
        && (resource.Kind != OpsResourceKind.ContainerApp || (resource.RoleName is { Length: > 0 } role && Kql.IsSafeText(role)));
}
