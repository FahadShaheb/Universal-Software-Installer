using System.ComponentModel;
using UniversalSoftwareInstaller.Core.Models;

namespace UniversalSoftwareInstaller.Desktop.ViewModels;

public sealed class QueueRow(QueueEntry entry, Action<QueueRow, bool> update) : INotifyPropertyChanged
{
    private bool _selected = entry.IsSelected;

    public event PropertyChangedEventHandler? PropertyChanged;
    public QueueEntry Entry => entry;

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;

            SetSelection(value);
            update(this, value);
        }
    }

    internal void SetSelection(bool value)
    {
        _selected = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
    }
}
