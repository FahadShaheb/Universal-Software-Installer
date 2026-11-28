using System.ComponentModel;
using System.Windows;
using UniversalSoftwareInstaller.Desktop.ViewModels;

namespace UniversalSoftwareInstaller.Desktop;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsInstalling: true } or MainWindowViewModel { IsDownloading: true })
        {
            e.Cancel = true;
            MessageBox.Show(this, "Wait for the current installation to finish, or cancel an active download from Software search.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        base.OnClosing(e);
    }
}
