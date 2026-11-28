using System.Text.Json;
using UniversalSoftwareInstaller.Core.Installation;
using UniversalSoftwareInstaller.Core.Models;
using UniversalSoftwareInstaller.Infrastructure.Diagnostics;
using UniversalSoftwareInstaller.Infrastructure.Windows;

namespace UniversalSoftwareInstaller.Infrastructure.PackageManagers;

public sealed class WinGetProvider(DesktopLog log) : IPackageProvider
{
    private const string Source = SoftwarePackage.SourceId;
    private const uint NoPackage = 0x8A150014;
    private static readonly TimeSpan CatalogTimeout = TimeSpan.FromSeconds(35);
    private readonly WinGetProcess _process = new(WinGetProcess.AppInstallerAlias);

    public async Task<IReadOnlyList<PackageMatch>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        string[] terms = query.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (terms.Length is < 1 or > 20 || terms.Any(term =>
                term.Length > 140 || term.StartsWith('-') || term.Any(char.IsControl)))
            throw new InvalidOperationException("Enter up to 20 software names, separated by commas or new lines.");

        await RequireMicrosoftSourceAsync(cancellationToken).ConfigureAwait(false);
        var matches = new Dictionary<string, PackageMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (string term in terms)
        {
            ProcessOutput result = await RunCatalogAsync(
                ["search", "--query", term, "--source", Source, "--count", "24", "--disable-interactivity"],
                cancellationToken).ConfigureAwait(false);
            if ((uint)result.ExitCode == NoPackage)
                continue;
            ThrowIfFailed(result, "Search the WinGet catalog");

            var rows = WinGetOutput.ParseSearch(result.Output, term);
            if (rows.Count == 0 && terms.Length == 1)
                throw new InvalidOperationException("WinGet returned a search table this app could not read. Try an exact package ID or update App Installer.");

            foreach (PackageMatch match in rows.OrderBy(match => Rank(match, term)))
                matches.TryAdd(match.Id, match);
        }
        return matches.Values.ToArray();
    }

    public async Task<SoftwarePackage> GetDetailsAsync(PackageMatch match, CancellationToken cancellationToken)
    {
        await RequireMicrosoftSourceAsync(cancellationToken).ConfigureAwait(false);
        return await ShowAsync(match, cancellationToken).ConfigureAwait(false);
    }

    public async Task DownloadAsync(SoftwarePackage package, string directory,
        IProgress<InstallationProgress> progress, CancellationToken cancellationToken)
    {
        await RevalidateAsync(package, progress, cancellationToken).ConfigureAwait(false);
        progress.Report(new(InstallationStage.Downloading, "WinGet is downloading the installer."));
        var arguments = Command("download", package.Id, package.Version);
        arguments.AddRange(["--download-directory", directory, "--skip-dependencies"]);
        var result = await _process.RunAsync(arguments, cancellationToken, line =>
        {
            if (WinGetOutput.ParsePercentage(line) is double percentage)
                progress.Report(new(InstallationStage.Downloading, "Downloading the installer", percentage));
            else if (line.Contains("verified installer hash", StringComparison.OrdinalIgnoreCase))
                progress.Report(new(InstallationStage.Verifying, "WinGet verified the installer checksum."));
        }).ConfigureAwait(false);
        ThrowIfFailed(result, "Download the installer");
    }

    public async Task<InstallationOutcome> InstallAsync(
        SoftwarePackage package, InstallationMode mode, IProgress<InstallationProgress> progress)
    {
        await RevalidateAsync(package, progress, CancellationToken.None).ConfigureAwait(false);
        var arguments = Command("install", package.Id, package.Version);
        arguments.AddRange([mode == InstallationMode.Automatic ? "--silent" : "--interactive",
            "--no-upgrade", "--dependency-source", Source]);

        progress.Report(new(InstallationStage.Downloading,
            "WinGet is preparing the download and installer. Follow any Windows setup prompts."));
        InstallationStage stage = InstallationStage.Downloading;
        var result = await _process.RunInstallAsync(arguments, log, line =>
        {
            string text = line.TrimStart();
            if (text.StartsWith("Downloading ", StringComparison.OrdinalIgnoreCase))
            {
                stage = InstallationStage.Downloading;
                progress.Report(new(stage, "Downloading the installer"));
            }
            else if (text.Contains("verified installer hash", StringComparison.OrdinalIgnoreCase))
            {
                stage = InstallationStage.Verifying;
                progress.Report(new(stage, "WinGet verified the installer checksum."));
            }
            else if (text.StartsWith("Starting package install", StringComparison.OrdinalIgnoreCase) ||
                     text.StartsWith("Extracting archive", StringComparison.OrdinalIgnoreCase))
            {
                stage = InstallationStage.Installing;
                progress.Report(new(stage, "Installing. Follow any prompts in the setup window."));
            }
            else if (stage == InstallationStage.Downloading && WinGetOutput.ParsePercentage(text) is double percentage)
            {
                progress.Report(new(stage, "Downloading the installer", percentage));
            }
        }).ConfigureAwait(false);

        uint code = (uint)result.ExitCode;
        InstallationOutcome outcome = code switch
        {
            0 when result.TemporaryFilesRemoved => new(InstallationStage.Completed,
                "Installed. Temporary installer files were cleaned up.", result.ExitCode),
            0 => new(InstallationStage.Completed, "Installed.", result.ExitCode),
            0x8A150061 => new(InstallationStage.Completed, "Already installed. WinGet skipped the app.",
                result.ExitCode, AlreadyInstalled: true),
            0x8A150109 or 3010 => new(InstallationStage.Completed, "Installed. Restart Windows to finish the setup.", result.ExitCode),
            0x8A150005 or 0x8A15010C or 0x800704C7 or 1223 or 1602 =>
                new(InstallationStage.Cancelled, "Setup was cancelled or the Windows permission request was declined.", result.ExitCode),
            _ => FailedInstallation(package, result)
        };
        return result.TemporaryFilesRemoved
            ? outcome
            : outcome with { Message = $"{outcome.Message} A temporary installer file could not be removed. See the diagnostic log." };
    }

    private InstallationOutcome FailedInstallation(SoftwarePackage package, ProcessOutput result)
    {
        RecordFailure($"Install {package.Id}", result);
        return new(InstallationStage.Failed, DescribeFailure(result.ExitCode, "Installation failed"), result.ExitCode);
    }

    private async Task RevalidateAsync(SoftwarePackage package, IProgress<InstallationProgress> progress,
        CancellationToken cancellationToken)
    {
        progress.Report(new(InstallationStage.Verifying, "Checking the Microsoft catalog and the reviewed package version."));
        await RequireMicrosoftSourceAsync(cancellationToken).ConfigureAwait(false);
        var current = await ShowAsync(new PackageMatch(package.Id, package.Name, package.Version, package.Name),
            cancellationToken).ConfigureAwait(false);
        if (!string.Equals(current.Version, package.Version, StringComparison.Ordinal) ||
            !string.Equals(current.InstallerSha256, package.InstallerSha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(current.InstallerUrl, package.InstallerUrl, StringComparison.Ordinal))
            throw new InvalidOperationException("The installer details changed. Search again and review the package before continuing.");
    }

    private async Task<SoftwarePackage> ShowAsync(PackageMatch match, CancellationToken cancellationToken)
    {
        if (!WinGetOutput.IsPackageId(match.Id))
            throw new InvalidOperationException("WinGet did not provide a complete package ID. Try a more specific search.");

        List<string> arguments = Command("show", match.Id, match.Version);
        ProcessOutput result = await RunCatalogAsync(arguments, cancellationToken).ConfigureAwait(false);
        ThrowIfFailed(result, "Read the package details");
        return WinGetOutput.ParseDetails(result.Output, match);
    }

    private async Task RequireMicrosoftSourceAsync(CancellationToken cancellationToken)
    {
        ProcessOutput result = await RunCatalogAsync(
            ["source", "export", Source, "--disable-interactivity"], cancellationToken).ConfigureAwait(false);
        ThrowIfFailed(result, "Read the WinGet source configuration");

        try
        {
            // Export is structured JSON. A source name alone does not identify a trusted catalog.
            using JsonDocument document = JsonDocument.Parse(result.Output);
            JsonElement source = document.RootElement;
            if (source.GetProperty("Name").GetString() == Source &&
                source.GetProperty("Type").GetString() == "Microsoft.PreIndexed.Package" &&
                source.GetProperty("Identifier").GetString() == "Microsoft.Winget.Source_8wekyb3d8bbwe" &&
                source.GetProperty("Arg").GetString()?.TrimEnd('/') == "https://cdn.winget.microsoft.com/cache" &&
                source.GetProperty("TrustLevel").EnumerateArray().Any(value => value.GetString() == "Trusted"))
                return;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log.RecordError("Verify WinGet source configuration", error);
        }
        throw new InvalidOperationException("The 'winget' source could not be verified as Microsoft's community catalog. Check the source in WinGet or update App Installer.");
    }

    private async Task<ProcessOutput> RunCatalogAsync(
        IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CatalogTimeout);
        try
        {
            return await _process.RunAsync(arguments, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("WinGet took too long to access its catalog. Check your connection and try again.");
        }
    }

    private static List<string> Command(string operation, string id, string version)
    {
        if (!WinGetOutput.IsPackageId(id))
            throw new InvalidOperationException("The selected package ID is invalid.");

        var arguments = new List<string> { operation, "--id", id, "--exact", "--source", Source, "--disable-interactivity" };
        if (WinGetOutput.IsVersion(version))
            arguments.AddRange(["--version", version]);
        else if (operation != "show")
            throw new InvalidOperationException("Review the package version before downloading or installing.");
        return arguments;
    }

    private void ThrowIfFailed(ProcessOutput result, string operation)
    {
        if (result.ExitCode == 0)
            return;

        RecordFailure(operation, result);
        throw new InvalidOperationException(DescribeFailure(result.ExitCode, operation + " failed"));
    }

    private void RecordFailure(string operation, ProcessOutput result)
    {
        string[] lines = (result.Output + "\n" + result.Error).Split('\n', StringSplitOptions.TrimEntries |
            StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Length is >= 7 and <= 400 && !line.Contains("://", StringComparison.Ordinal) &&
                (line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("exit code", StringComparison.OrdinalIgnoreCase)))
            .TakeLast(10).ToArray();
        log.RecordError(operation, new InvalidOperationException(
            $"WinGet exit code 0x{(uint)result.ExitCode:X8}.{Environment.NewLine}{string.Join(Environment.NewLine, lines)}"));
    }

    private static string DescribeFailure(int exitCode, string fallback) => (uint)exitCode switch
    {
        0x8A150008 or 0x8A15002E => "WinGet could not complete the download. Check the network and free disk space, then retry.",
        0x8A150010 => "WinGet found no installer for this version and this Windows device.",
        0x8A150011 or 0x8A15002D => "WinGet blocked the installer because it failed verification.",
        NoPackage or 0x8A150017 => "WinGet could not find this exact package or version. Search again and review the current version.",
        0x8A150019 or 0x80070005 => "Windows denied the required permission. Check the installer or UAC prompt and retry.",
        0x8A150041 => "This package has an agreement that requires review in WinGet. Open WinGet in Terminal to review it.",
        0x8A150046 => "WinGet requires you to review a source agreement in Terminal before using this catalog.",
        0x8A15010A => "Restart Windows before retrying the installation.",
        _ => $"{fallback}. WinGet code 0x{(uint)exitCode:X8}. See the diagnostic log for details."
    };

    private static int Rank(PackageMatch match, string term) =>
        string.Equals(match.Id, term, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(match.Name, term, StringComparison.OrdinalIgnoreCase) ? 0 :
        match.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
}
