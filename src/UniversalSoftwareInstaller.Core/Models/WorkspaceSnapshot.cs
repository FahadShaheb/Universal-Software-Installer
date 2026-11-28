namespace UniversalSoftwareInstaller.Core.Models;

public enum ThemePreference { System, Light, Dark }

public sealed record QueueEntry(
    string Name, string Publisher, string Provider, string Status,
    string Id, string SourceId, string PackageId, string? Version, string? Architecture,
    bool IsSelected, string? InstallerSha256, string? InstallerUrl, string? LastMessage)
{
    public bool CanInstall => Status is "Waiting" or "Failed" or "Cancelled";

    public SoftwarePackage ToPackage() =>
        new(PackageId, Name, Version ?? "", Publisher, Architecture: Architecture,
            InstallerSha256: InstallerSha256, InstallerUrl: InstallerUrl);
}

public sealed record InstalledApplication(
    string Name, string Publisher, string Provider, string? Version, DateTimeOffset InstalledAt)
{
    public DateTimeOffset InstalledLocallyAt => InstalledAt.ToLocalTime();
    public string DisplayVersion => Version ?? "Unknown";
}

public sealed record ProfileItem(string Category, string Name);

public sealed record SoftwareProfile(string Name, string Description, IReadOnlyList<ProfileItem> Items);

public sealed record WorkspaceSnapshot(
    ThemePreference Theme,
    IReadOnlyList<QueueEntry> Queue,
    IReadOnlyList<InstalledApplication> Installed,
    IReadOnlyList<SoftwareProfile> Profiles,
    int PendingCount,
    int FailedCount);
