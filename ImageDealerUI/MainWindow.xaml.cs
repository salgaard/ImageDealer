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

namespace ImageDealerUI;

public partial class MainWindow : Window
{
    private readonly NamedPipeClient _pipeClient;
    private readonly ILogger<MainWindow> _logger;
    private readonly CancellationTokenSource _cts = new();

    private readonly ObservableCollection<string> _incomingFiles = new();
    private readonly ObservableCollection<string> _processingFiles = new();
    private readonly ObservableCollection<string> _uploadableList = new();
    private readonly ObservableCollection<string> _failedFiles = new();
    private readonly ObservableCollection<string> _compressionFailedFiles = new();
    private readonly ObservableCollection<string> _uploadFailedFiles = new();
    private readonly ObservableCollection<string> _uploadStagingFailedFiles = new();
    private readonly ObservableCollection<string> _pendingProductUpdateKeys = new();
    private readonly ObservableCollection<string> _failedProductUpdateKeys = new();

    public MainWindow(ILogger<MainWindow> logger, NamedPipeClient pipeClient)
    {
        _logger = logger;
        _pipeClient = pipeClient;

        InitializeComponent();

        IncomingList.ItemsSource = _incomingFiles;
        ProcessingList.ItemsSource = _processingFiles;
        UploadableList.ItemsSource = _uploadableList;
        FailedList.ItemsSource = _failedFiles;
        CompressionFailedList.ItemsSource = _compressionFailedFiles;
        UploadFailedList.ItemsSource = _uploadFailedFiles;
        UploadStagingFailedList.ItemsSource = _uploadStagingFailedFiles;
        PendingProductUpdatesList.ItemsSource = _pendingProductUpdateKeys;
        FailedProductUpdatesList.ItemsSource = _failedProductUpdateKeys;

        _pipeClient.PushReceived += OnPushReceived;

        StatusText.Text = "Connecting to server...";
        _pipeClient.Start();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
        => _ = RefreshStatusAsync();

    private void StartAutoButton_Click(object sender, RoutedEventArgs e)
        => _ = SendCommandAsync("start-auto", StartAutoButton, "Starting auto processing…");

    private void StopAutoButton_Click(object sender, RoutedEventArgs e)
        => _ = SendCommandAsync("stop-auto", StopAutoButton, "Stopping auto processing…");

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

    private async Task RefreshStatusAsync()
    {
        try
        {
            var raw = await _pipeClient.SendCommandAsync("status", ct: _cts.Token);
            ApplyStatus(ParseStatus(raw));
        }
        catch (TimeoutException)
        {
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

        StartAutoButton.IsEnabled = !status.AutoEnabled;
        StopAutoButton.IsEnabled = status.AutoEnabled;

        UpdateCollection(_incomingFiles, status.Folders.Incoming.Files);
        UpdateCollection(_processingFiles, status.Folders.Processing.Files);
        UpdateCollection(_uploadableList, status.Folders.Uploadable.Files);
        UpdateCollection(_failedFiles, status.Folders.Failed.Files);
        UpdateCollection(_compressionFailedFiles, status.Folders.CompressionFailed?.Files);
        UpdateCollection(_uploadFailedFiles, status.Folders.UploadFailed?.Files);
        UpdateCollection(_uploadStagingFailedFiles, status.Folders.UploadStagingFailed?.Files);
        UpdateCollection(_pendingProductUpdateKeys, status.PendingProductUpdateKeys);
        UpdateCollection(_failedProductUpdateKeys, status.FailedProductUpdateKeys);
    }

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
        _processingFiles.Clear();
        _uploadableList.Clear();
        _failedFiles.Clear();
        _compressionFailedFiles.Clear();
        _uploadFailedFiles.Clear();
        _uploadStagingFailedFiles.Clear();
        _pendingProductUpdateKeys.Clear();
        _failedProductUpdateKeys.Clear();
    }

    protected override async void OnClosed(EventArgs e)
    {
        _pipeClient.PushReceived -= OnPushReceived;
        _cts.Cancel();

        try { await _pipeClient.DisposeAsync(); } catch { }

        _cts.Dispose();
        base.OnClosed(e);
    }
}