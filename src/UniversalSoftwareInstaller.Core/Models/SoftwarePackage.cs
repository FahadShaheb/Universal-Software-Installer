namespace UniversalSoftwareInstaller.Core.Models;

public sealed record PackageMatch(string Id, string Name, string Version, string Query);

public sealed record SoftwarePackage(
    string Id,
    string Name,
    string Version,
    string Publisher,
    string? Description = null,
    string? Architecture = null,
    string? InstallerType = null,
    string? InstallerSha256 = null,
    string? InstallerUrl = null)
{
    public const string Provider = "WinGet";
    public const string SourceId = "winget";
    public string InstallerArchitecture => Architecture ?? "Selected by WinGet";
    public string Format => InstallerType ?? "Selected by WinGet";
    public string InstallerHost => Uri.TryCreate(InstallerUrl, UriKind.Absolute, out var address)
        ? address.IdnHost
        : "Provided by WinGet";
}

public enum InstallationStage { Verifying, Downloading, Installing, Completed, Failed, Cancelled }

public enum InstallationMode { Interactive, Automatic }

public sealed record InstallationProgress(InstallationStage Stage, string Message, double? Percentage = null);

public sealed record InstallationOutcome(
    InstallationStage Stage, string Message, int? ExitCode = null, bool AlreadyInstalled = false);
