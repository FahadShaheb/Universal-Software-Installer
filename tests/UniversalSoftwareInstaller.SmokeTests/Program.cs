using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using UniversalSoftwareInstaller.Core.Installation;
using UniversalSoftwareInstaller.Core.Models;
using UniversalSoftwareInstaller.Desktop;
using UniversalSoftwareInstaller.Desktop.Themes;
using UniversalSoftwareInstaller.Desktop.ViewModels;
using UniversalSoftwareInstaller.Desktop.Views;
using UniversalSoftwareInstaller.Infrastructure.Diagnostics;
using UniversalSoftwareInstaller.Infrastructure.PackageManagers;
using UniversalSoftwareInstaller.Infrastructure.Persistence;
using UniversalSoftwareInstaller.Infrastructure.Windows;
using Page = UniversalSoftwareInstaller.Desktop.ViewModels.Page;

namespace UniversalSoftwareInstaller.SmokeTests;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--installer-fixture", var exitCode])
            return RunInstallerFixture(int.Parse(exitCode));

        var paths = new AppPaths(Directory.CreateTempSubdirectory("usi-smoke-").FullName);
        try
        {
            if (args.Contains("--live-winget"))
            {
                TestLiveWinGetAsync(paths).GetAwaiter().GetResult();
                Console.WriteLine("Passed live WinGet search, exact package details, and verified installer download.");
                return 0;
            }

            var store = new SqliteWorkspaceStore(paths.Database);
            var emptyWorkspace = TestFreshDatabase(store, paths);
            var populatedWorkspace = TestPersistedData(store, paths);
            TestInstallerCleanupAsync(paths).GetAwaiter().GetResult();
            TestDesktop(store, paths, emptyWorkspace, populatedWorkspace);
            Console.WriteLine("Passed direct install, temporary file cleanup, persistence, and installation queue smoke tests.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    private static WorkspaceSnapshot TestFreshDatabase(SqliteWorkspaceStore store, AppPaths paths)
    {
        var snapshot = store.Load();
        Check(File.Exists(paths.Database), "The database must be created.");
        Check(snapshot is { Queue.Count: 0, Installed.Count: 0, PendingCount: 0, FailedCount: 0 },
            "A fresh database must have an empty queue and history.");
        Check(snapshot.Theme == ThemePreference.System, "The default theme must follow Windows.");
        var profile = snapshot.Profiles.Single();
        Check(profile.Name == "Windows Fresh Install" && profile.Items.Count == 13,
            "The initial profile must contain the 13 requested applications.");
        Check(profile.Items.Select(item => item.Category).Distinct().Count() == 4, "Four profile categories expected.");

        using var connection = OpenDatabase(paths);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        Check(Convert.ToInt64(command.ExecuteScalar()) == 2, "Expected schema version 2.");
        command.CommandText = "PRAGMA journal_mode;";
        Check((string?)command.ExecuteScalar() == "wal", "Expected write-ahead logging.");
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table';";
        Check(Convert.ToInt64(command.ExecuteScalar()) == 7, "Expected the seven planned tables.");

        foreach (var theme in Enum.GetValues<ThemePreference>())
        {
            store.SaveTheme(theme);
            Check(new SqliteWorkspaceStore(paths.Database).Load().Theme == theme, $"{theme} must survive reopening.");
        }
        store.SaveTheme(ThemePreference.Light);

        command.CommandText = "PRAGMA user_version = 3;";
        command.ExecuteNonQuery();
        try
        {
            store.Load();
            throw new Exception("An unsupported schema version was accepted.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("newer version", StringComparison.Ordinal))
        {
            command.CommandText = "PRAGMA user_version = 2;";
            command.ExecuteNonQuery();
        }

        return snapshot;
    }

    private static WorkspaceSnapshot TestPersistedData(SqliteWorkspaceStore store, AppPaths paths)
    {
        using var connection = OpenDatabase(paths);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO queue_items (id, position, provider, source_id, package_id,
                display_name, publisher, install_mode, status, is_selected, added_at_utc)
            VALUES ('selected', 1, 'WinGet', 'winget', 'Example.Tool', 'Example Tool', 'Example',
                    'Default', 'Waiting', 1, '2026-11-20T00:00:00Z'),
                   ('unselected', 2, 'WinGet', 'winget', 'Example.Other', 'Example Other', 'Example',
                    'Default', 'Waiting', 0, '2026-11-20T00:00:00Z');

            INSERT INTO installation_attempts (id, queue_item_id, provider, source_id, package_id,
                display_name, publisher, version, status, started_at_utc, finished_at_utc)
            VALUES ('first', 'selected', 'WinGet', 'winget', 'Example.Tool', 'Example Tool', 'Example',
                    '1.0', 'Completed', '2026-11-20T00:00:00Z', '2026-11-20T00:00:01Z'),
                   ('second', 'selected', 'WinGet', 'winget', 'Example.Tool', 'Example Tool', 'Example',
                    '2.0', 'Completed', '2026-11-20T00:00:02Z', '2026-11-20T00:00:03Z'),
                   ('failed', 'unselected', 'WinGet', 'winget', 'Example.Other', 'Example Other', 'Example',
                    NULL, 'Failed', '2026-11-20T00:00:04Z', '2026-11-20T00:00:05Z');
            """;
        command.ExecuteNonQuery();

        var snapshot = store.Load();
        Check(snapshot is { Queue.Count: 2, Installed.Count: 1, PendingCount: 1, FailedCount: 1 },
            "Expected selected queue counts, one installed package and one failed attempt.");
        Check(snapshot.Installed.Single().Version == "2.0", "History must show the latest successful version.");
        Check(snapshot.Profiles.Count == 1, "Reopening must keep one starter profile.");

        command.CommandText = """
            DELETE FROM profiles WHERE id = 'windows-fresh-install';
            DELETE FROM queue_items WHERE id = 'selected';
            """;
        command.ExecuteNonQuery();
        command.CommandText = "SELECT COUNT(*) FROM profile_items;";
        Check(Convert.ToInt64(command.ExecuteScalar()) == 0, "Profile items must cascade on deletion.");
        var afterDeletion = store.Load();
        Check(afterDeletion.Profiles.Count == 0, "The migration must not reseed removed profiles.");
        Check(afterDeletion.Installed.Count == 1, "History must survive queue item removal.");
        return snapshot;
    }

    private static void TestDesktop(
        SqliteWorkspaceStore store, AppPaths paths, WorkspaceSnapshot empty, WorkspaceSnapshot populated)
    {
        using var bindingErrors = new StringWriter();
        using var listener = new TextWriterTraceListener(bindingErrors);
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/UniversalSoftwareInstaller;component/Themes/Styles.xaml")
        });
        using var theme = new ThemeController(app);
        theme.Apply(ThemePreference.System);
        Check(app.TryFindResource("PageBrush") is SolidColorBrush, "The Windows setting must load a palette.");
        theme.Apply(ThemePreference.Light);
        var window = new MainWindow
        {
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0
        };
        var packages = new TestPackages();
        var viewModel = new MainWindowViewModel(empty, store, paths, new DesktopLog(paths.Log), theme.Apply,
            packages, _ => true, () => paths.Root);
        window.DataContext = viewModel;
        window.Show();
        try
        {
            WaitFor(() => Find<DashboardView>(window) is not null);
            Check(HasText(window, "Apps you install here will appear in your history."), "Expected the history empty state.");
            var searchButton = Find<Button>(window, button => AutomationPropertiesName(button) == "Open software search");
            searchButton!.Command.Execute(searchButton.CommandParameter);
            WaitFor(() => Find<SearchView>(window) is not null);
            Check(viewModel.SelectedPage.Page == Page.Search, "Dashboard search shortcut must navigate.");

            Navigate<QueueView>(window, viewModel, Page.Queue);
            Check(HasText(window, "No software in the queue"), "Expected the queue empty state.");
            Navigate<InstalledView>(window, viewModel, Page.Installed);
            Check(HasText(window, "No completed installations yet"), "Expected the installed software empty state.");

            viewModel = new MainWindowViewModel(populated, store, paths, new DesktopLog(paths.Log), theme.Apply,
                packages, _ => true, () => paths.Root);
            window.DataContext = viewModel;
            Navigate<DashboardView>(window, viewModel, Page.Dashboard);
            Check(HasText(window, "Example Tool"), "Dashboard must show recent installations.");
            Navigate<QueueView>(window, viewModel, Page.Queue);
            Check(HasText(window, "Example Other"), "Queue must show persisted items.");
            Navigate<ProgressView>(window, viewModel, Page.Progress);
            Navigate<InstalledView>(window, viewModel, Page.Installed);
            Check(HasText(window, "2.0"), "Installed software must show the saved version.");
            Navigate<ProfilesView>(window, viewModel, Page.Profiles);
            Check(HasText(window, "Development") && HasText(window, "Google Chrome"), "The profile must show its categories and apps.");
            Navigate<SettingsView>(window, viewModel, Page.Settings);
            var picker = Find<ComboBox>(window)!;
            var save = Find<Button>(window, button => Equals(button.Content, "Save appearance"))!;
            var lightBrush = (SolidColorBrush)window.FindResource("PageBrush");
            picker.SelectedItem = viewModel.ThemeOptions.Single(option => option.Value == ThemePreference.Dark);
            WaitFor(() => save.IsEnabled);
            var invoke = (IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke);
            invoke.Invoke();
            WaitFor(() => viewModel.SettingsMessage == "Appearance saved.");
            Check(store.Load().Theme == ThemePreference.Dark, "Saving appearance must update the database.");
            Check(((SolidColorBrush)window.FindResource("PageBrush")).Color != lightBrush.Color || SystemParameters.HighContrast,
                "Saving dark appearance must update the visible palette.");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            Navigate<DashboardView>(window, viewModel, Page.Dashboard);
            Check(HasText(window, "Welcome"), "The dashboard must lay out at minimum window size.");
            TestQueueWorkflow(window, viewModel, store, packages);
            listener.Flush();
            Check(string.IsNullOrWhiteSpace(bindingErrors.ToString()), $"WPF binding errors:{Environment.NewLine}{bindingErrors}");
        }
        finally
        {
            window.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }
    }

    private static void TestQueueWorkflow(Window window, MainWindowViewModel viewModel, SqliteWorkspaceStore store, TestPackages provider)
    {
        Navigate<SearchView>(window, viewModel, Page.Search);
        var search = Find<TextBox>(window, box => AutomationPropertiesName(box) == "Software names")!;
        search.Text = "Example Capture, Example Notes";
        InvokeButton(window, "_Search");
        WaitFor(() => viewModel.SearchResults.Count == 2);
        var results = Find<ListBox>(window, list => AutomationPropertiesName(list) == "Software search results")!;
        results.SelectedIndex = 0;
        WaitFor(() => viewModel.ReviewedPackage?.Publisher == "Example Test Publisher");
        InvokeButton(window, "Add to queue");
        WaitFor(() => !viewModel.QueueBusy && viewModel.Snapshot.Queue.Any(entry => entry.PackageId == "Example.Capture"));

        results.SelectedIndex = 1;
        WaitFor(() => viewModel.ReviewedPackage?.Id == "Example.Notes");
        InvokeButton(window, "Download installer");
        WaitFor(() => !viewModel.IsDownloading && viewModel.DownloadMessage?.StartsWith("Downloaded Example Notes") == true);
        InvokeButton(window, "Add to queue");
        WaitFor(() => !viewModel.QueueBusy && viewModel.SelectedCount == 2);
        InvokeButton(window, "Add to queue");
        WaitFor(() => !viewModel.QueueBusy && viewModel.SearchMessage?.Contains("already in the queue") == true);
        Check(viewModel.SelectedCount == 2, "The queue must deduplicate the same package.");

        search.Text = "Example Direct";
        InvokeButton(window, "_Search");
        WaitFor(() => viewModel.SearchResults.Count == 1);
        var directInstall = Find<Button>(window, candidate => AutomationPropertiesName(candidate) == "Install Example Direct");
        Check(directInstall is not null, "Every search result must offer a direct Install button.");
        InvokeButton(directInstall!);
        WaitFor(() => !viewModel.IsInstalling && viewModel.BatchMessage?.StartsWith("Example Direct:") == true);
        Check(viewModel.BatchCompleted == 1 && viewModel.SelectedPage.Page == Page.Progress &&
              provider.DirectInstalls.SequenceEqual(["Example.Direct"]),
            "The search button must install only the clicked result in automatic mode and report it on Progress.");
        Check(viewModel.SelectedCount == 2 && provider.Installs.Count == 0 &&
              !store.Load().Queue.Any(row => row.PackageId == "Example.Direct"),
            "Direct installation must leave queued packages and their selections alone.");
        Check(store.Load().Installed.Any(app => app.Name == "Example Direct"),
            "Direct installs must appear in persisted history.");
        store.StartDirectInstallation(new("Example.Interrupted", "Interrupted", "1.0", "Example Test Publisher"));
        Check(store.RecoverInterruptedInstallations(),
            "Startup recovery must find an interrupted direct installation with no queue item.");
        Check(!store.RecoverInterruptedInstallations(), "Recovery must leave finished attempts unchanged.");

        Navigate<QueueView>(window, viewModel, Page.Queue);
        ToggleQueueCheckbox(window, "Example Notes");
        WaitFor(() => !viewModel.QueueBusy && viewModel.SelectedCount == 1);
        Check(!store.Load().Queue.Single(row => row.PackageId == "Example.Notes").IsSelected,
            "Deselecting a package must persist.");
        ToggleQueueCheckbox(window, "Example Notes");
        WaitFor(() => !viewModel.QueueBusy && viewModel.SelectedCount == 2);
        InvokeButton(window, "Install selected");
        WaitFor(() => viewModel.BatchTotal == 2 && !viewModel.IsInstalling);
        Check(viewModel.BatchCompleted == 1 && viewModel.BatchFailed == 1 && viewModel.BatchRemaining == 0,
            "The queue must continue after a failure and report both outcomes.");
        Check(provider.Installs.SequenceEqual(["Example.Capture", "Example.Notes"]),
            "The packages must install sequentially in the selected order.");

        Navigate<QueueView>(window, viewModel, Page.Queue);
        InvokeButton(window, "Install selected");
        WaitFor(() => viewModel.BatchTotal == 1 && !viewModel.IsInstalling);
        Check(viewModel.BatchCompleted == 1 && provider.Installs.SequenceEqual(["Example.Capture", "Example.Notes", "Example.Capture"]),
            "Retry must run the failed package without repeating the completed one.");
        Check(store.Load().Installed.Any(app => app.Name == "Example Notes") &&
              store.Load().Installed.Any(app => app.Name == "Example Capture"),
            "Completed installs must be visible in persisted history.");

        var entry = store.Load().Queue.Single(item => item.PackageId == "Example.Other");
        store.SetQueueSelection(entry.Id, true);
        Check(store.StartInstallation(entry.Id) is not null, "A selected waiting item must be claimable.");
        Check(store.StartInstallation(entry.Id) is null, "A second worker may not claim an active package.");
        store.RecoverInterruptedInstallations();
        var recovered = store.Load().Queue.Single(item => item.Id == entry.Id);
        Check(recovered.Status == "Cancelled" && !recovered.IsSelected, "Interrupted work must require re-selection before retry.");
        store.SetQueueSelection(entry.Id, true);
        string alreadyInstalled = store.StartInstallation(entry.Id) ?? throw new InvalidOperationException("Missing attempt.");
        store.FinishInstallation(entry.Id, alreadyInstalled,
            new(InstallationStage.Completed, "Already installed.", AlreadyInstalled: true));
        Check(!store.Load().Installed.Any(app => app.Name == "Example Other"),
            "Already-installed packages must not appear as installations performed by the app.");
    }

    private static void ToggleQueueCheckbox(Window window, string name)
    {
        var checkbox = Find<CheckBox>(window, candidate => AutomationPropertiesName(candidate) == name)!;
        var toggle = (IToggleProvider)new CheckBoxAutomationPeer(checkbox).GetPattern(PatternInterface.Toggle);
        window.Dispatcher.BeginInvoke(toggle.Toggle);
    }

    private static void InvokeButton(Window window, string label) =>
        InvokeButton(Find<Button>(window, candidate => Equals(candidate.Content, label))!);

    private static void InvokeButton(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    private static int RunInstallerFixture(int exitCode)
    {
        string directory = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        Check(Environment.GetEnvironmentVariable("TEMP") == directory &&
              Environment.GetEnvironmentVariable("TMP") == directory &&
              Path.GetFileName(directory).StartsWith("usi-install-", StringComparison.Ordinal),
            "Installer subprocesses must get an isolated temporary directory.");
        var staged = Directory.CreateDirectory(Path.Combine(directory, "WinGet", "Fixture"));
        File.WriteAllText(Path.Combine(staged.FullName, "installer.msi"), "temporary fixture");
        Console.WriteLine(directory);
        return exitCode;
    }

    private static async Task TestInstallerCleanupAsync(AppPaths paths)
    {
        string retainedFile = Path.Combine(paths.Root, "saved-installer.msi");
        await File.WriteAllTextAsync(retainedFile, "manually saved fixture");
        string fixture = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        var runner = new WinGetProcess(fixture);
        foreach (string status in new[] { "0", "7" })
        {
            var result = await runner.RunInstallAsync(["--installer-fixture", status], new DesktopLog(paths.Log), _ => { });
            string stagedPath = result.Output.Trim();
            Check(result.ExitCode == int.Parse(status) && result.TemporaryFilesRemoved &&
                  Path.IsPathFullyQualified(stagedPath) && !Directory.Exists(stagedPath),
                $"The installer workspace must be gone after exit code {status}. {result.Error}");
            Check(await File.ReadAllTextAsync(retainedFile) == "manually saved fixture",
                "Installer cleanup must preserve separately saved downloads.");
        }
    }

    private static async Task TestLiveWinGetAsync(AppPaths paths)
    {
        var provider = new WinGetProvider(new DesktopLog(paths.Log));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var matches = await provider.SearchAsync("OBS Studio, 7-Zip", timeout.Token);
        Check(matches.Any(match => match.Id == "OBSProject.OBSStudio"), "Expected a real package outside the starter profile.");
        var package = await provider.GetDetailsAsync(matches.Single(match => match.Id == "7zip.7zip"), timeout.Token);
        Check(!string.IsNullOrWhiteSpace(package.Publisher) && package.InstallerSha256?.Length == 64,
            "WinGet must supply an exact 7-Zip package and installer hash.");
        string downloadDirectory = Directory.CreateDirectory(Path.Combine(paths.Root, "download")).FullName;
        await provider.DownloadAsync(package, downloadDirectory, new Progress<InstallationProgress>(), timeout.Token);
        bool verified = Directory.EnumerateFiles(downloadDirectory, "*", SearchOption.AllDirectories)
            .Any(file =>
            {
                using var stream = File.OpenRead(file);
                return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), package.InstallerSha256,
                    StringComparison.OrdinalIgnoreCase);
            });
        Check(verified, "The real downloaded installer must match the reviewed manifest hash.");
        Check((await provider.SearchAsync("zzzz-no-app-xxyyxxyy", timeout.Token)).Count == 0,
            "WinGet must distinguish a no-match query from a source failure.");
    }

    private sealed class TestPackages : IPackageProvider
    {
        public List<string> Installs { get; } = [];
        public List<string> DirectInstalls { get; } = [];

        public Task<IReadOnlyList<PackageMatch>> SearchAsync(string query, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PackageMatch>>(query == "Example Direct"
                ? [new("Example.Direct", "Example Direct", "1.2", query)]
                : [
                new("Example.Capture", "Example Capture", "1.0", "Example Capture"),
                new("Example.Notes", "Example Notes", "1.1", "Example Notes")
            ]);

        public Task<SoftwarePackage> GetDetailsAsync(PackageMatch match, CancellationToken cancellationToken) =>
            Task.FromResult(new SoftwarePackage(match.Id, match.Name, match.Version, "Example Test Publisher"));

        public Task DownloadAsync(SoftwarePackage package, string directory, IProgress<InstallationProgress> progress,
            CancellationToken cancellationToken)
        {
            progress.Report(new(InstallationStage.Downloading, "Downloading", 50));
            return Task.CompletedTask;
        }

        public async Task<InstallationOutcome> InstallAsync(
            SoftwarePackage package, InstallationMode mode, IProgress<InstallationProgress> progress)
        {
            progress.Report(new(InstallationStage.Downloading, "Downloading", 50));
            await Task.Delay(30);
            if (mode == InstallationMode.Automatic)
            {
                DirectInstalls.Add(package.Id);
                return new(InstallationStage.Completed, "Simulated direct install.", 0);
            }

            Installs.Add(package.Id);
            return Installs.Count == 1
                ? new(InstallationStage.Failed, "Simulated package failure.", 1)
                : new(InstallationStage.Completed, "Simulated package install.", 0);
        }
    }

    private static string AutomationPropertiesName(DependencyObject element) =>
        System.Windows.Automation.AutomationProperties.GetName(element);

    private static SqliteConnection OpenDatabase(AppPaths paths)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = paths.Database,
            ForeignKeys = true
        }.ConnectionString);
        connection.Open();
        return connection;
    }

    private static void Navigate<T>(Window window, MainWindowViewModel viewModel, Page page) where T : DependencyObject
    {
        Find<ListBox>(window)!.SelectedItem = viewModel.Navigation.Single(item => item.Page == page);
        WaitFor(() => Find<T>(window) is not null);
        Check(viewModel.SelectedPage.Page == page, $"Navigation must select {page}.");
    }

    private static bool HasText(DependencyObject root, string text) =>
        Find<TextBlock>(root, block => block.IsVisible && block.Text == text) is not null;

    private static T? Find<T>(DependencyObject element, Predicate<T>? predicate = null) where T : DependencyObject
    {
        if (element is T match && (predicate?.Invoke(match) ?? true))
            return match;

        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); ++index)
        {
            var child = Find<T>(VisualTreeHelper.GetChild(element, index), predicate);
            if (child is not null)
                return child;
        }

        return null;
    }

    private static void WaitFor(Func<bool> predicate)
    {
        if (predicate())
            return;

        var frame = new DispatcherFrame();
        var timeout = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(20)
        };
        timer.Tick += (_, _) => frame.Continue = !predicate() && timeout.Elapsed < TimeSpan.FromSeconds(5);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Check(predicate(), "Timed out waiting for the expected desktop state.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
