namespace PhotoManager.Core.Workflows;

/// <summary>
/// Workflow type names. The API starts workflows by name so it never references worker code;
/// each workflow class declares the same name in its <c>[Workflow]</c> attribute.
/// </summary>
public static class WorkflowTypes
{
    /// <summary>Ingests one uploaded photo.</summary>
    public const string PhotoIngest = "PhotoIngest";

    /// <summary>Decrypts originals into a web-key-encrypted download (single file or ZIP).</summary>
    public const string PrepareDownload = "PrepareDownload";

    /// <summary>Generates thumbnail/preview renditions for an archived photo.</summary>
    public const string EnsureRenditions = "EnsureRenditions";

    /// <summary>(Re)generates the AI description of an archived photo.</summary>
    public const string DescribePhoto = "DescribePhoto";

    /// <summary>Synchronizes the database with the archive bucket.</summary>
    public const string ReindexArchive = "ReindexArchive";

    /// <summary>Generates missing renditions or descriptions in bulk.</summary>
    public const string Backfill = "Backfill";

    /// <summary>Reads a share of the originals back from the archive and verifies them.</summary>
    public const string CheckArchive = "CheckArchive";

    /// <summary>Started by the nightly schedule: starts <see cref="CheckArchive"/> unless one is already running.</summary>
    public const string NightlyArchiveCheck = "NightlyArchiveCheck";

    /// <summary>Accepts the content the archive health check found in a replaced legacy original (an admin's decision).</summary>
    public const string KeepArchiveFile = "KeepArchiveFile";

    /// <summary>An operations review: telemetry snapshot, Gemini's analysis and report, and Claude's second opinion when needed.</summary>
    public const string OpsReview = "OpsReview";

    /// <summary>Claude's second opinion on a completed operations review.</summary>
    public const string OpsSecondOpinion = "OpsSecondOpinion";

    /// <summary>The canary workflow, started every minute while the failing-workflow drill runs.</summary>
    public const string OpsCanary = "OpsCanary";
}
