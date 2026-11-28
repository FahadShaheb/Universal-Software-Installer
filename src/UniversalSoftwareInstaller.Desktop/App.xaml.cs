using System.IO;
using System.Windows;
using Microsoft.Win32;
using UniversalSoftwareInstaller.Desktop.Themes;
using UniversalSoftwareInstaller.Desktop.ViewModels;
using UniversalSoftwareInstaller.Infrastructure.Diagnostics;
using UniversalSoftwareInstaller.Infrastructure.Persistence;
using UniversalSoftwareInstaller.Infrastructure.PackageManagers;

namespace UniversalSoftwareInstaller.Desktop;

public partial class App : Application
{
    private ThemeController? _theme;
    private FileStream? _workspaceLock;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var paths = AppPaths.ForCurrentUser();
        var log = new DesktopLog(paths.Log);

        try
        {
            Directory.CreateDirectory(paths.Root);
            _workspaceLock = new FileStream(paths.WorkspaceLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var store = new SqliteWorkspaceStore(paths.Database);
            var snapshot = await Task.Run(() =>
            {
                var current = store.Load();
                return store.RecoverInterruptedInstallations() ? store.Load() : current;
            });
            _theme = new ThemeController(this);
            _theme.Apply(snapshot.Theme);
            MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(snapshot, store, paths, log, _theme.Apply, new WinGetProvider(log),
                    ConfirmInstall, ChooseDownloadFolder)
            };
            MainWindow.Show();
        }
        catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33 && _workspaceLock is null)
        {
            MessageBox.Show("Universal Software Installer is already open.", "Universal Software Installer",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
        }
        catch (Exception exception)
        {
            log.RecordError("Start desktop application", exception);
            MessageBox.Show(
                $"The application could not open its workspace. Check that the following folder is accessible.\n\n{paths.Root}\n\nDiagnostic log\n{paths.Log}",
                "Universal Software Installer", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _theme?.Dispose();
        _workspaceLock?.Dispose();
        base.OnExit(e);
    }

    private bool ConfirmInstall(int count) =>
        MessageBox.Show(MainWindow,
            $"Install {count} selected package(s) from Microsoft’s WinGet community catalog?\n\nWinGet checks the manifest checksum. Follow Windows setup and permission prompts as needed.",
            "Review installation", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel)
        == MessageBoxResult.OK;

    private string? ChooseDownloadFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder for the verified installer" };
        return dialog.ShowDialog(MainWindow) == true ? dialog.FolderName : null;
    }
}
