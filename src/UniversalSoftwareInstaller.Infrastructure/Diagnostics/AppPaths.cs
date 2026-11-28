namespace UniversalSoftwareInstaller.Infrastructure.Diagnostics;

public sealed record AppPaths(string Root)
{
    public string Database => Path.Combine(Root, "installer.db");
    public string Log => Path.Combine(Root, "logs", "desktop.log");
    public string WorkspaceLock => Path.Combine(Root, "session.lock");

    public static AppPaths ForCurrentUser() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UniversalSoftwareInstaller"));
}
