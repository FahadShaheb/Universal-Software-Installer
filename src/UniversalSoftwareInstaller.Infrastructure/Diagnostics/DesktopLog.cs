namespace UniversalSoftwareInstaller.Infrastructure.Diagnostics;

public sealed class DesktopLog(string path)
{
    public void RecordError(string operation, Exception exception)
    {
        System.Diagnostics.Trace.TraceError("{0}: {1}", operation, exception);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTimeOffset.UtcNow:O}] {operation}{Environment.NewLine}{exception}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceError("Could not write the diagnostic log: {0}", error);
        }
    }
}
