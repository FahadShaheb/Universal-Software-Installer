using System.Windows.Input;
using UniversalSoftwareInstaller.Core.Installation;
using UniversalSoftwareInstaller.Core.Models;

namespace UniversalSoftwareInstaller.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IPackageProvider _packages;
    private readonly Func<string?> _chooseDownloadFolder;
    private readonly Func<int, bool> _confirmInstall;
    private readonly List<RelayCommand> _packageCommands = [];
    private CancellationTokenSource? _searchCancellation;
    private CancellationTokenSource? _reviewCancellation;
    private CancellationTokenSource? _downloadCancellation;
    private string _searchText = "";
    private string? _searchMessage;
    private string? _downloadMessage;
    private double? _downloadPercentage;
    private IReadOnlyList<PackageMatch> _searchResults = [];
    private PackageMatch? _selectedMatch;
    private SoftwarePackage? _reviewedPackage;

    public ICommand SearchSoftware { get; private set; } = null!;
    public ICommand CancelSearch { get; private set; } = null!;
    public ICommand InstallFromSearch { get; private set; } = null!;
    public ICommand AddReviewedPackage { get; private set; } = null!;
    public ICommand DownloadInstaller { get; private set; } = null!;
    public ICommand CancelDownload { get; private set; } = null!;
    public ICommand SearchProfile { get; private set; } = null!;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value))
                RefreshPackageCommands();
        }
    }

    public string? SearchMessage
    {
        get => _searchMessage;
        private set => Set(ref _searchMessage, value);
    }

    public string? DownloadMessage
    {
        get => _downloadMessage;
        private set => Set(ref _downloadMessage, value);
    }

    public bool IsSearching => _searchCancellation is not null;
    public bool IsDownloading => _downloadCancellation is not null;
    public bool DownloadIsIndeterminate => !_downloadPercentage.HasValue;
    public double DownloadPercentage => _downloadPercentage ?? 0;

    public IReadOnlyList<PackageMatch> SearchResults
    {
        get => _searchResults;
        private set => Set(ref _searchResults, value);
    }

    public PackageMatch? SelectedMatch
    {
        get => _selectedMatch;
        set
        {
            if (Set(ref _selectedMatch, value))
                _ = ReviewAsync(value);
        }
    }

    public SoftwarePackage? ReviewedPackage
    {
        get => _reviewedPackage;
        private set
        {
            if (Set(ref _reviewedPackage, value))
                RefreshPackageCommands();
        }
    }

    private void InitializePackageCommands()
    {
        SearchSoftware = Register(async _ => await SearchAsync(), _ => !IsSearching && !string.IsNullOrWhiteSpace(SearchText));
        CancelSearch = Register(_ => _searchCancellation?.Cancel(), _ => IsSearching);
        InstallFromSearch = Register(async match => await InstallFromSearchAsync((PackageMatch)match!),
            match => match is PackageMatch && !IsSearching && !IsInstalling && !QueueBusy && !IsDownloading);
        AddReviewedPackage = Register(async _ => await AddAsync(), _ => ReviewedPackage is not null && !QueueBusy && !IsInstalling);
        DownloadInstaller = Register(async _ => await DownloadAsync(), _ => ReviewedPackage is not null && !IsDownloading && !IsInstalling);
        CancelDownload = Register(_ => _downloadCancellation?.Cancel(), _ => IsDownloading);
        SearchProfile = Register(async _ => await SearchProfileAsync(), _ => SelectedProfile?.Items.Count > 0 && !IsSearching);
        InitializeQueueCommands();
    }

    private ICommand Register(Action<object?> action, Predicate<object?> canExecute)
    {
        var command = new RelayCommand(action, canExecute);
        _packageCommands.Add(command);
        return command;
    }

    private void RefreshPackageCommands()
    {
        foreach (var command in _packageCommands)
            command.Refresh();
    }

    private async Task SearchAsync()
    {
        using var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        Notify(nameof(IsSearching));
        RefreshPackageCommands();
        SelectedMatch = null;
        SearchResults = [];
        SearchMessage = "Searching Microsoft’s WinGet catalog…";
        try
        {
            SearchResults = await _packages.SearchAsync(SearchText, cancellation.Token);
            SearchMessage = SearchResults.Count == 0
                ? "No packages matched. Try a shorter name, the publisher, or an exact WinGet package ID."
                : $"Found {SearchResults.Count} matching packages. Select a result to review it.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SearchMessage = "Search cancelled.";
        }
        catch (Exception exception)
        {
            SearchMessage = DescribeError("Search WinGet", exception, "Could not search WinGet.");
        }
        finally
        {
            _searchCancellation = null;
            Notify(nameof(IsSearching));
            RefreshPackageCommands();
        }
    }

    private async Task ReviewAsync(PackageMatch? match)
    {
        _reviewCancellation?.Cancel();
        ReviewedPackage = null;
        if (match is null)
            return;

        using var cancellation = new CancellationTokenSource();
        _reviewCancellation = cancellation;
        SearchMessage = $"Reading details for {match.Name}…";
        try
        {
            SoftwarePackage package = await _packages.GetDetailsAsync(match, cancellation.Token);
            if (!cancellation.IsCancellationRequested)
            {
                ReviewedPackage = package;
                SearchMessage = "Review the package before adding it to the queue or downloading it.";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!cancellation.IsCancellationRequested)
                SearchMessage = DescribeError("Review WinGet package", exception, "Could not read the package details.");
        }
        finally
        {
            if (ReferenceEquals(_reviewCancellation, cancellation))
                _reviewCancellation = null;
        }
    }

    private async Task SearchProfileAsync()
    {
        if (SelectedProfile is not { } profile)
            return;

        SearchText = string.Join(", ", profile.Items.Select(item => item.Name));
        Navigate.Execute(Page.Search);
        await SearchAsync();
    }

    private async Task DownloadAsync()
    {
        if (ReviewedPackage is not { } package)
            return;

        try
        {
            string? directory = _chooseDownloadFolder();
            if (directory is null)
                return;

            using var cancellation = new CancellationTokenSource();
            _downloadCancellation = cancellation;
            Notify(nameof(IsDownloading));
            RefreshPackageCommands();
            UpdateDownloadProgress("Preparing the download…");
            var progress = new Progress<InstallationProgress>(update =>
            {
                if (ReferenceEquals(_downloadCancellation, cancellation))
                    UpdateDownloadProgress(update.Message, update.Percentage);
            });
            await _packages.DownloadAsync(package, directory, progress, cancellation.Token);
            UpdateDownloadProgress($"Downloaded {package.Name} to {directory}.");
        }
        catch (OperationCanceledException)
        {
            UpdateDownloadProgress("Download cancelled.");
        }
        catch (Exception exception)
        {
            UpdateDownloadProgress(DescribeError("Download WinGet installer", exception, "Could not download the installer."));
        }
        finally
        {
            _downloadCancellation = null;
            Notify(nameof(IsDownloading));
            RefreshPackageCommands();
        }
    }

    private void UpdateDownloadProgress(string message, double? percentage = null)
    {
        _downloadPercentage = percentage;
        DownloadMessage = message;
        Notify(nameof(DownloadIsIndeterminate));
        Notify(nameof(DownloadPercentage));
    }

    private string DescribeError(string operation, Exception exception, string fallback)
    {
        _log.RecordError(operation, exception);
        return exception switch
        {
            InvalidOperationException => exception.Message,
            TimeoutException => exception.Message,
            _ => $"{fallback} See the diagnostic log for details."
        };
    }
}
