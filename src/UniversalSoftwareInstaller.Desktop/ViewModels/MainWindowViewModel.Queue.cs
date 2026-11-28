using System.Windows.Input;
using UniversalSoftwareInstaller.Core.Models;

namespace UniversalSoftwareInstaller.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool _queueBusy;
    private bool _isInstalling;
    private bool _stopRequested;
    private string? _queueMessage;
    private string? _activePackageName;
    private InstallationProgress? _activeProgress;
    private int _batchTotal;
    private int _batchCompleted;
    private int _batchFailed;
    private int _batchCancelled;

    public ICommand RemoveQueueItem { get; private set; } = null!;
    public ICommand InstallSelected { get; private set; } = null!;
    public ICommand StopQueue { get; private set; } = null!;

    public bool QueueBusy
    {
        get => _queueBusy;
        private set
        {
            if (Set(ref _queueBusy, value))
            {
                Notify(nameof(CanEditQueue));
                RefreshPackageCommands();
            }
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (Set(ref _isInstalling, value))
            {
                Notify(nameof(CanEditQueue));
                RefreshPackageCommands();
            }
        }
    }

    public string? QueueMessage
    {
        get => _queueMessage;
        private set => Set(ref _queueMessage, value);
    }

    public string? BatchMessage { get; private set; }
    public string? ActivePackageName => _activePackageName;
    public string? ActiveStage => _activeProgress?.Stage.ToString();
    public string? ActiveMessage => _activeProgress?.Message;
    public double ActivePercentage => _activeProgress?.Percentage ?? 0;
    public bool ActiveIndeterminate => _activeProgress?.Percentage is null;
    public int BatchTotal => _batchTotal;
    public int BatchCompleted => _batchCompleted;
    public int BatchFailed => _batchFailed;
    public int BatchCancelled => _batchCancelled;
    public int BatchRemaining => _batchTotal - _batchCompleted - _batchFailed - _batchCancelled;
    public double BatchPercentage => _batchTotal == 0 ? 0 : 100d * (_batchTotal - BatchRemaining) / _batchTotal;
    public int SelectedCount => Snapshot.Queue.Count(entry => entry.IsSelected && entry.CanInstall);
    public bool CanEditQueue => !QueueBusy && !IsInstalling;
    public IReadOnlyList<QueueRow> QueueRows { get; private set; } = [];

    private void InitializeQueueCommands()
    {
        RemoveQueueItem = Register(async parameter =>
        {
            var entry = (QueueEntry)parameter!;
            await EditQueueAsync(() =>
            {
                _store.RemoveFromQueue(entry.Id);
                return $"Removed {entry.Name}.";
            });
        }, parameter => !IsInstalling && !QueueBusy && parameter is QueueEntry);
        InstallSelected = Register(async _ => await InstallQueueAsync(),
            _ => !IsInstalling && !QueueBusy && !IsDownloading && SelectedCount > 0);
        StopQueue = Register(_ =>
        {
            _stopRequested = true;
            SetBatchMessage("The queue will stop after this app. Remaining apps will stay selected.");
            RefreshPackageCommands();
        }, _ => IsInstalling && !_stopRequested && BatchRemaining > 1);
        RefreshQueueRows();
    }

    private async Task AddAsync()
    {
        if (ReviewedPackage is not { } package)
            return;

        await EditQueueAsync(() => _store.AddToQueue(package)
            ? $"Added {package.Name} to the queue."
            : $"{package.Name} is already in the queue.");
        SearchMessage = QueueMessage;
    }

    private async void SelectQueueRow(QueueRow row, bool selected)
    {
        if (!CanEditQueue || !row.Entry.CanInstall || !await EditQueueAsync(() =>
        {
            _store.SetQueueSelection(row.Entry.Id, selected);
            return null;
        }))
            row.SetSelection(row.Entry.IsSelected);
    }

    private async Task<bool> EditQueueAsync(Func<string?> edit)
    {
        QueueBusy = true;
        try
        {
            var update = await Task.Run(() =>
            {
                string? message = edit();
                return (Snapshot: _store.Load(), Message: message);
            });
            ApplySnapshot(update.Snapshot);
            QueueMessage = update.Message;
            return true;
        }
        catch (Exception exception)
        {
            QueueMessage = DescribeError("Update installation queue", exception, "Could not update the queue.");
            return false;
        }
        finally
        {
            QueueBusy = false;
        }
    }

    private async Task InstallQueueAsync()
    {
        QueueEntry[] selection = Snapshot.Queue.Where(entry => entry.IsSelected && entry.CanInstall).ToArray();
        try
        {
            if (selection.Length == 0 || !_confirmInstall(selection.Length))
                return;

            BeginInstallSession(selection.Length, "Installing selected apps in queue order.");
            QueueMessage = "Installation session started. Follow progress for each selected app.";

            foreach (QueueEntry entry in selection)
            {
                if (_stopRequested)
                    break;

                string? attempt = await Task.Run(() => _store.StartInstallation(entry.Id));
                if (attempt is null)
                {
                    _batchCancelled++;
                    NotifyBatch();
                    continue;
                }

                await InstallTrackedAsync(entry.ToPackage(), attempt, InstallationMode.Interactive, entry);
            }

            SetBatchMessage(_stopRequested && BatchRemaining > 0
                ? "Queue stopped. Remaining apps are still selected."
                : "Installation session finished. See the queue for individual results.");
            QueueMessage = BatchMessage;
        }
        catch (Exception exception)
        {
            SetBatchMessage(DescribeError("Run installation queue", exception, "The queue stopped. Check the log before retrying."));
            QueueMessage = BatchMessage;
        }
        finally
        {
            EndInstallSession();
        }
    }

    private async Task InstallFromSearchAsync(PackageMatch match)
    {
        try
        {
            BeginInstallSession(1, $"Installing {match.Name}.");
            SetActive(match.Name, new(InstallationStage.Verifying, "Getting the exact package details from WinGet."));
            SoftwarePackage package = ReviewedPackage is { } reviewed && reviewed.Id == match.Id &&
                reviewed.Version == match.Version
                ? reviewed
                : await _packages.GetDetailsAsync(match, CancellationToken.None);

            string attempt = await Task.Run(() => _store.StartDirectInstallation(package));
            InstallationOutcome outcome = await InstallTrackedAsync(package, attempt, InstallationMode.Automatic);
            SetBatchMessage($"{package.Name}: {outcome.Message}");
        }
        catch (Exception exception)
        {
            if (BatchRemaining > 0)
            {
                _batchFailed++;
                NotifyBatch();
            }
            SetBatchMessage(DescribeError("Install from search", exception, $"Could not install {match.Name}."));
        }
        finally
        {
            EndInstallSession();
        }
    }

    private void BeginInstallSession(int count, string message)
    {
        _stopRequested = false;
        _batchTotal = count;
        _batchCompleted = _batchFailed = _batchCancelled = 0;
        IsInstalling = true;
        NotifyBatch();
        SetBatchMessage(message);
        Navigate.Execute(Page.Progress);
    }

    private void EndInstallSession()
    {
        SetActive(null, null);
        IsInstalling = false;
    }

    private async Task<InstallationOutcome> InstallTrackedAsync(
        SoftwarePackage package, string attempt, InstallationMode mode, QueueEntry? entry = null)
    {
        SetActive(package.Name, new(InstallationStage.Verifying, "Verifying the selected package."));
        if (entry is not null)
            ApplySnapshot(await Task.Run(_store.Load));

        bool acceptProgress = true;
        var progress = new Progress<InstallationProgress>(update =>
        {
            if (acceptProgress)
                SetActive(package.Name, update);
        });
        InstallationOutcome outcome = await InstallOneAsync(package, entry, mode, progress);
        acceptProgress = false;
        SetActive(null, null);
        await Task.Run(() => _store.FinishInstallation(entry?.Id, attempt, outcome));

        switch (outcome.Stage)
        {
            case InstallationStage.Completed: _batchCompleted++; break;
            case InstallationStage.Cancelled: _batchCancelled++; break;
            default: _batchFailed++; break;
        }
        NotifyBatch();
        ApplySnapshot(await Task.Run(_store.Load));
        return outcome;
    }

    private async Task<InstallationOutcome> InstallOneAsync(
        SoftwarePackage package, QueueEntry? entry, InstallationMode mode, IProgress<InstallationProgress> progress)
    {
        try
        {
            if (entry is not null && (entry.Provider != SoftwarePackage.Provider || entry.SourceId != SoftwarePackage.SourceId))
                return new(InstallationStage.Failed, "This queue item has an unsupported source. Search for the app again.");

            return await _packages.InstallAsync(package, mode, progress);
        }
        catch (Exception exception)
        {
            return new(InstallationStage.Failed, DescribeError("Install " + package.Id, exception, "Could not install this package."));
        }
    }

    private void ApplySnapshot(WorkspaceSnapshot snapshot)
    {
        _snapshot = snapshot;
        Notify(nameof(Snapshot));
        Notify(nameof(LatestInstallations));
        Notify(nameof(SelectedCount));
        RefreshQueueRows();
        RefreshPackageCommands();
    }

    private void RefreshQueueRows()
    {
        QueueRows = Snapshot.Queue.Select(entry => new QueueRow(entry, SelectQueueRow)).ToArray();
        Notify(nameof(QueueRows));
    }

    private void SetActive(string? name, InstallationProgress? progress)
    {
        _activePackageName = name;
        _activeProgress = progress;
        Notify(nameof(ActivePackageName));
        Notify(nameof(ActiveStage));
        Notify(nameof(ActiveMessage));
        Notify(nameof(ActivePercentage));
        Notify(nameof(ActiveIndeterminate));
    }

    private void NotifyBatch()
    {
        Notify(nameof(BatchTotal));
        Notify(nameof(BatchCompleted));
        Notify(nameof(BatchFailed));
        Notify(nameof(BatchCancelled));
        Notify(nameof(BatchRemaining));
        Notify(nameof(BatchPercentage));
    }

    private void SetBatchMessage(string message)
    {
        BatchMessage = message;
        Notify(nameof(BatchMessage));
    }
}
