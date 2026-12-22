using System.Collections.Generic;

namespace LauncherHub.Core.Manifests;

public enum ManifestIssueLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>One problem found while reading an app manifest.</summary>
public sealed record ManifestIssue(
    ManifestIssueLevel Level,
    string Message,
    string ManifestPath);

public sealed record AppCatalogSnapshot(
    string AppsDirectory,
    IReadOnlyList<AppManifest> Apps,
    IReadOnlyList<ManifestIssue> Issues)
{
    public static AppCatalogSnapshot Empty(string appsDirectory) =>
        new(appsDirectory, System.Array.Empty<AppManifest>(), System.Array.Empty<ManifestIssue>());
}

public interface IAppCatalog
{
    AppCatalogSnapshot Load();
}
