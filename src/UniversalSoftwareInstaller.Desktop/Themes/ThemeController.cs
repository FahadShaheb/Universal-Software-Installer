using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;
using UniversalSoftwareInstaller.Core.Models;

namespace UniversalSoftwareInstaller.Desktop.Themes;

internal sealed class ThemeController : IDisposable
{
    private readonly Application _application;
    private ThemePreference _preference;
    private ResourceDictionary? _palette;
    private string? _paletteName;

    public ThemeController(Application application)
    {
        _application = application;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
    }

    public void Apply(ThemePreference preference)
    {
        _preference = preference;
        var dark = preference == ThemePreference.Dark ||
            (preference == ThemePreference.System && IsWindowsAppModeDark());
        var paletteName = SystemParameters.HighContrast ? "HighContrast" : dark ? "Dark" : "Light";

        // ThemeMode applies the matching Fluent controls and system title bar.
        // WPF identifies programmatic use of this property as experimental.
#pragma warning disable WPF0001
        _application.ThemeMode = SystemParameters.HighContrast ? ThemeMode.None : preference switch
        {
            ThemePreference.Light => ThemeMode.Light,
            ThemePreference.Dark => ThemeMode.Dark,
            _ => ThemeMode.System
        };
#pragma warning restore WPF0001

        if (_paletteName == paletteName)
            return;

        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/UniversalSoftwareInstaller;component/Themes/{paletteName}.xaml")
        };
        var dictionaries = _application.Resources.MergedDictionaries;
        int currentIndex = _palette is null ? -1 : dictionaries.IndexOf(_palette);

        if (currentIndex < 0)
            dictionaries.Add(palette);
        else
            dictionaries[currentIndex] = palette;

        _palette = palette;
        _paletteName = paletteName;
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
    }

    private static bool IsWindowsAppModeDark()
    {
        using var personalization = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return personalization?.GetValue("AppsUseLightTheme") is 0;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Refresh();

    private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Refresh();
    }

    private void Refresh() => _application.Dispatcher.BeginInvoke(() => Apply(_preference));
}
