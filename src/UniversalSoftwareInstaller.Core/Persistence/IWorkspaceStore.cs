using UniversalSoftwareInstaller.Core.Models;

namespace UniversalSoftwareInstaller.Core.Persistence;

public interface IWorkspaceStore
{
    WorkspaceSnapshot Load();
    void SaveTheme(ThemePreference theme);
    bool AddToQueue(SoftwarePackage package);
    void RemoveFromQueue(string id);
    void SetQueueSelection(string id, bool selected);
    string? StartInstallation(string id);
    string StartDirectInstallation(SoftwarePackage package);
    void FinishInstallation(string? id, string attemptId, InstallationOutcome outcome);
    bool RecoverInterruptedInstallations();
}
