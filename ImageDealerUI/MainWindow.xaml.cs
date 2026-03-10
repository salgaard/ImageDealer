using ImageDealerUI.Services;
using Microsoft.Extensions.Logging;
using Shared.Contracts.Responses;
using Shared.Serialization;
using System;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace ImageDealerUI;

/// <summary>
/// Main monitoring and control window that connects to the ImageDealer service
/// over named pipes and visualises folder contents, retries and network state.
/// </summary>
public partial class MainWindow : Window
{
    private readonly NamedPipeClient _pipeClient;
    private readonly ILogger<MainWindow> _logger;
    private readonly CancellationTokenSource _cts = new();

    private readonly ObservableCollection<string> _incomingFiles = new();
    private readonly ObservableCollection<string> _compressingFiles = new();
    private readonly ObservableCollection<string> _uploadableList = new();
    private readonly ObservableCollection<string> _compressionFailedFiles = new();
    private readonly ObservableCollection<string> _uploadFailedFiles = new();
    private readonly ObservableCollection<string> _uploadStagingFailedFiles = new();
    private readonly ObservableCollection<string> _pendingProductUpdateKeys = new();
    private readonly ObservableCollection<string> _failedProductUpdateKeys = new();
    private readonly ObservableCollection<string> _deadLetterProductUpdateKeys = new();

    public MainWindow(ILogger<MainWindow> logger, NamedPipeClient pipeClient)
    {
        _logger = logger;
        _pipeClient = pipeClient;

        InitializeComponent();

        IncomingList.ItemsSource = _incomingFiles;
        CompressingList.ItemsSource = _compressingFiles;
        UploadableList.ItemsSource = _uploadableList;
        CompressionFailedList.ItemsSource = _compressionFailedFiles;
        UploadFailedList.ItemsSource = _uploadFailedFiles;
        UploadStagingFailedList.ItemsSource = _uploadStagingFailedFiles;
        PendingProductUpdatesList.ItemsSource = _pendingProductUpdateKeys;
        FailedProductUpdatesList.ItemsSource = _failedProductUpdateKeys;
        DeadLetterProductUpdatesList.ItemsSource = _deadLetterProductUpdateKeys;

        _pipeClient.PushReceived += OnPushReceived;

        StatusText.Text = "Connecting to server...";
        _pipeClient.Start();
    }

    /// <summary>Handles Refresh button click; requests status from the service.</summary>
    private void RefreshButton_Click(object sender, RoutedEventArgs e)
        => _ = RefreshStatusAsync();

    /// <summary>Handles Start Auto button click; enables auto-processing.</summary>
    private void StartAutoButton_Click(object sender, RoutedEventArgs e)
        => _ = SendCommandAsync("start-auto", StartAutoButton, "Starting auto processing…");

    private void StopAutoButton_Click(object sender, RoutedEventArgs e)
        => _ = SendCommandAsync("stop-auto", StopAutoButton, "Stopping auto processing…");

    /// <summary>Sends a command to the service and applies the returned status.</summary>
    private async Task SendCommandAsync(string command, FrameworkElement button, string pendingText)
    {
        button.IsEnabled = false;
        StatusText.Text = pendingText;

        try
        {
            var raw = await _pipeClient.SendCommandAsync(command, ct: _cts.Token);
            ApplyStatus(ParseStatus(raw));
        }
        catch (TimeoutException)
        {
            StatusText.Text = "Error: Server is not responding (timeout)";
            button.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing command '{Command}'", command);
            StatusText.Text = $"Error: {ex.Message}";
            button.IsEnabled = true;
        }
    }

    /// <summary>Requests current status from the service and updates the UI.</summary>
    private async Task RefreshStatusAsync()
    {
        try
        {
            var raw = await _pipeClient.SendCommandAsync("status", ct: _cts.Token);
            ApplyStatus(ParseStatus(raw));
        }
        catch (TimeoutException ex)
        {
            _logger.LogWarning(ex, "Status refresh timed out — server not responding");
            StatusText.Text = "Error: Server is not responding (timeout)";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refreshing status");
            StatusText.Text = $"Error: {ex.Message}";
        }
    }

    private void OnPushReceived(string payload)
    {
        StatusResponse? status;

        try { status = ParseStatus(payload); }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to deserialize push payload");
            return;
        }

        Dispatcher.InvokeAsync(() => ApplyStatus(status));
    }

    /// <summary>Deserializes JSON to StatusResponse.</summary>
    private static StatusResponse? ParseStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        return JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.StatusResponse);
    }

    private void ApplyStatus(StatusResponse? status)
    {
        if (status is null)
        {
            StatusText.Text = "Server not responding";
            StartAutoButton.IsEnabled = false;
            StopAutoButton.IsEnabled = false;
            ClearAllLists();
            return;
        }

        var networkText = status.NetworkOnline
            ? "Network: Online"
            : "Network: OFFLINE (uploads paused)";

        StatusText.Text = $"{status.Status} — {networkText}";

        NetworkIndicator.Fill = status.NetworkOnline
            ? (Brush)FindResource("OnlineBrush")
            : (Brush)FindResource("OfflineBrush");

        RetryCountersText.Text = string.Format(
            "Retries: Compression {0}, Staging {1}, Upload {2}, Product {3}",
            status.CompressionRetryConsecutiveFailures,
            status.UploadStagingRetryConsecutiveFailures,
            status.UploadRetryConsecutiveFailures,
            status.ProductUpdateConsecutiveFailures);

        StartAutoButton.IsEnabled = !status.AutoEnabled;
        StopAutoButton.IsEnabled = status.AutoEnabled;

        UpdateCollection(_incomingFiles, status.Folders.Incoming.Files);
        UpdateCollection(_compressingFiles, status.Folders.Compressing.Files);
        UpdateCollection(_uploadableList, status.Folders.Uploadable.Files);
        UpdateCollection(_compressionFailedFiles, status.Folders.CompressionFailed?.Files);
        UpdateCollection(_uploadFailedFiles, status.Folders.UploadFailed?.Files);
        UpdateCollection(_uploadStagingFailedFiles, status.Folders.UploadStagingFailed?.Files);
        UpdateCollection(_pendingProductUpdateKeys, status.PendingProductUpdateKeys);
        UpdateCollection(_failedProductUpdateKeys, status.FailedProductUpdateKeys);
        UpdateCollection(_deadLetterProductUpdateKeys, status.DeadLetterProductUpdateKeys);
    }

    /// <summary>Replaces collection contents with the given items.</summary>
    private static void UpdateCollection(ObservableCollection<string> collection, string[]? items)
    {
        collection.Clear();
        if (items is null) return;
        foreach (var item in items)
            collection.Add(item);
    }

    private void ClearAllLists()
    {
        _incomingFiles.Clear();
        _compressingFiles.Clear();
        _uploadableList.Clear();
        _compressionFailedFiles.Clear();
        _uploadFailedFiles.Clear();
        _uploadStagingFailedFiles.Clear();
        _pendingProductUpdateKeys.Clear();
        _failedProductUpdateKeys.Clear();
        _deadLetterProductUpdateKeys.Clear();
        RetryCountersText.Text = string.Empty;
        NetworkIndicator.Fill = Brushes.Gray;
    }

    /// <summary>Unsubscribes from pipe client, disposes it, and cancels tokens.</summary>
    protected override async void OnClosed(EventArgs e)
    {
        _pipeClient.PushReceived -= OnPushReceived;
        _cts.Cancel();

        try { await _pipeClient.DisposeAsync(); } catch { } // Dispose best-effort on shutdown

        _cts.Dispose();
        base.OnClosed(e);
    }
}