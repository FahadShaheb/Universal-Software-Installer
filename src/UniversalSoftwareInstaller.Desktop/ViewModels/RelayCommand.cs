using System.Windows.Input;

namespace UniversalSoftwareInstaller.Desktop.ViewModels;

internal sealed class RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter)
    {
        if (CanExecute(parameter))
            execute(parameter);
    }

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
