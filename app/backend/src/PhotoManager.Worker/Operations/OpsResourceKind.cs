namespace PhotoManager.Worker.Operations;

/// <summary>Kinds of Azure resources the operations agent knows how to read.</summary>
public enum OpsResourceKind
{
    /// <summary>An Azure Container App (<c>Microsoft.App/containerApps</c>).</summary>
    ContainerApp,

    /// <summary>An Azure Database for PostgreSQL flexible server.</summary>
    PostgresFlexibleServer,

    /// <summary>A Key Vault.</summary>
    KeyVault,

    /// <summary>A storage account.</summary>
    StorageAccount,
}
