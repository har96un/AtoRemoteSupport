namespace HizliBaglan.Core.Updates;

public sealed class UpdateArtifact
{
    public string Url { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
}

public sealed class UpdateManifest
{
    public string Version { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public bool Mandatory { get; set; }
    public UpdateArtifact? Client { get; set; }
    public UpdateArtifact? Technician { get; set; }
}

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string Notes,
    bool Mandatory,
    UpdateArtifact? Artifact,
    string? Error = null);
