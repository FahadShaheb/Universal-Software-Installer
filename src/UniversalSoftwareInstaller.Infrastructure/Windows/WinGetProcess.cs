using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using UniversalSoftwareInstaller.Infrastructure.Diagnostics;

namespace UniversalSoftwareInstaller.Infrastructure.Windows;

internal sealed partial class WinGetProcess(string executable)
{
    public static string AppInstallerAlias => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "WindowsApps", "winget.exe");

    public async Task<ProcessOutput> RunInstallAsync(
        IReadOnlyList<string> arguments, DesktopLog log, Action<string> observe)
    {
        DirectoryInfo workspace = Directory.CreateTempSubdirectory("usi-install-");
        string expectedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (!string.Equals(workspace.Parent?.FullName, expectedParent, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The installer staging folder is outside the Windows temporary directory.");

        ProcessOutput result;
        bool cleaned;
        try
        {
            result = await RunAsync(arguments, CancellationToken.None, observe, workspace.FullName).ConfigureAwait(false);
        }
        finally
        {
            cleaned = await CleanInstallWorkspaceAsync(workspace, log).ConfigureAwait(false);
        }
        return result with { TemporaryFilesRemoved = cleaned };
    }

    public async Task<ProcessOutput> RunAsync(
        IReadOnlyList<string> arguments, CancellationToken cancellationToken, Action<string>? observe = null,
        string? temporaryDirectory = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);

        if (temporaryDirectory is not null)
        {
            // WinGet stages downloads under the child process's Windows temporary directory.
            start.Environment["TEMP"] = temporaryDirectory;
            start.Environment["TMP"] = temporaryDirectory;
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3 or 5 or 1920)
        {
            throw new InvalidOperationException(
                "Windows Package Manager is unavailable. Install or update Microsoft App Installer and enable its winget.exe app execution alias.",
                error);
        }

        process.StandardInput.Close();
        Task<string> output = ReadAsync(process.StandardOutput, observe);
        Task<string> errors = ReadAsync(process.StandardError, null);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            // An installer can launch a child that keeps the inherited output pipes open.
            await Task.WhenAll(output, errors).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return new ProcessOutput(process.ExitCode,
                output.IsCompletedSuccessfully ? output.Result : "",
                errors.IsCompletedSuccessfully ? errors.Result : "");
        }
        catch (OperationCanceledException)
        {
            // Only the read-only catalog commands and the download command receive a cancellable token.
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) when (process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }

        return new ProcessOutput(process.ExitCode, output.Result, errors.Result);
    }

    private static async Task<bool> CleanInstallWorkspaceAsync(DirectoryInfo workspace, DesktopLog log)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                workspace.Delete(recursive: true);
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == 3)
                {
                    log.RecordError($"Remove temporary installer files from {workspace.FullName}", error);
                    return false;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt)).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string> ReadAsync(StreamReader stream, Action<string>? observe)
    {
        var captured = new StringBuilder();
        try
        {
            while (await stream.ReadLineAsync().ConfigureAwait(false) is { } raw)
            {
                string line = AnsiSequence().Replace(raw, "").Replace("\b", "");
                if (captured.Length < 2_000_000)
                    captured.AppendLine(line);
                observe?.Invoke(line);
            }
        }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        return captured.ToString();
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiSequence();
}

internal sealed record ProcessOutput(int ExitCode, string Output, string Error, bool TemporaryFilesRemoved = true);
