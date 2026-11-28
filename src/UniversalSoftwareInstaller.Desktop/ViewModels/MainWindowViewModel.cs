using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using UniversalSoftwareInstaller.Core.Installation;
using UniversalSoftwareInstaller.Core.Models;
using UniversalSoftwareInstaller.Core.Persistence;
using UniversalSoftwareInstaller.Infrastructure.Diagnostics;

namespace UniversalSoftwareInstaller.Desktop.ViewModels;

public enum Page { Dashboard, Search, Queue, Progress, Installed, Profiles, Settings }

public sealed record NavigationItem(Page Page, string Label, string Icon);
public sealed record ThemeOption(ThemePreference Value, string Label);
public sealed record ProfileCategory(string Name, IReadOnlyList<ProfileItem> Items);

public sealed partial class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly IWorkspaceStore _store;
    private readonly DesktopLog _log;
    private readonly Action<ThemePreference> _applyTheme;
    private readonly RelayCommand _saveTheme;
    private NavigationItem _selectedPage;
    private SoftwareProfile? _selectedProfile;
    private ThemeOption _selectedTheme;
    private ThemePreference _savedTheme;
    private bool _savingTheme;
    private string? _settingsMessage;
    private WorkspaceSnapshot _snapshot;

    public MainWindowViewModel(
        WorkspaceSnapshot snapshot, IWorkspaceStore store, AppPaths paths, DesktopLog log,
        Action<ThemePreference> applyTheme, IPackageProvider packages, Func<int, bool> confirmInstall,
        Func<string?> chooseDownloadFolder)
    {
        _store = store;
        _log = log;
        _applyTheme = applyTheme;
        _snapshot = snapshot;
        DataDirectory = paths.Root;
        _selectedPage = Navigation[0];
        _selectedProfile = snapshot.Profiles.FirstOrDefault();
        _savedTheme = snapshot.Theme;
        _selectedTheme = ThemeOptions.Single(option => option.Value == snapshot.Theme);
        Navigate = new RelayCommand(parameter => SelectedPage = Navigation.First(item => item.Page == (Page)parameter!),
            parameter => parameter is Page);
        _saveTheme = new RelayCommand(_ => SaveTheme(), _ => !_savingTheme && SelectedTheme.Value != _savedTheme);
        _packages = packages;
        _confirmInstall = confirmInstall;
        _chooseDownloadFolder = chooseDownloadFolder;
        InitializePackageCommands();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<NavigationItem> Navigation { get; } =
    [
        new(Page.Dashboard, "Dashboard", "\uE80F"),
        new(Page.Search, "Software search", "\uE721"),
        new(Page.Queue, "Installation queue", "\uE8FD"),
        new(Page.Progress, "Progress", "\uE9F5"),
        new(Page.Installed, "Installed software", "\uE7B8"),
        new(Page.Profiles, "Saved profiles", "\uE8B7"),
        new(Page.Settings, "Settings", "\uE713")
    ];

    public IReadOnlyList<ThemeOption> ThemeOptions { get; } =
    [
        new(ThemePreference.System, "Use Windows setting"),
        new(ThemePreference.Light, "Light"),
        new(ThemePreference.Dark, "Dark")
    ];

    public WorkspaceSnapshot Snapshot => _snapshot;
    public IReadOnlyList<InstalledApplication> LatestInstallations => Snapshot.Installed.Take(4).ToList();
    public string DataDirectory { get; }
    public ICommand Navigate { get; }
    public ICommand SaveAppearance => _saveTheme;

    public NavigationItem SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (value is not null)
                Set(ref _selectedPage, value);
        }
    }

    public SoftwareProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (Set(ref _selectedProfile, value))
            {
                Notify(nameof(ProfileCategories));
                RefreshPackageCommands();
            }
        }
    }

    public IEnumerable<ProfileCategory> ProfileCategories =>
        SelectedProfile?.Items.GroupBy(item => item.Category)
            .Select(group => new ProfileCategory(group.Key, group.ToArray())) ?? [];

    public ThemeOption SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (value is null || !Set(ref _selectedTheme, value))
                return;

            SettingsMessage = null;
            _saveTheme.Refresh();
        }
    }

    public bool SavingTheme
    {
        get => _savingTheme;
        private set
        {
            if (Set(ref _savingTheme, value))
            {
                Notify(nameof(CanEditAppearance));
                _saveTheme.Refresh();
            }
        }
    }

    public bool CanEditAppearance => !SavingTheme;

    public string? SettingsMessage
    {
        get => _settingsMessage;
        private set => Set(ref _settingsMessage, value);
    }

    private async void SaveTheme()
    {
        var theme = SelectedTheme.Value;
        SavingTheme = true;
        try
        {
            await Task.Run(() => _store.SaveTheme(theme));
            _savedTheme = theme;
            _applyTheme(theme);
            SettingsMessage = "Appearance saved.";
        }
        catch (Exception exception)
        {
            _log.RecordError("Save appearance", exception);
            SettingsMessage = "Appearance could not be saved. Try again or check the application log.";
        }
        finally
        {
            SavingTheme = false;
        }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        Notify(name);
        return true;
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
