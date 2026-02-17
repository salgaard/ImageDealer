using ImageDealerUI.Models;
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
    private readonly ObservableCollection<string> _compressedFiles = new();
    private readonly ObservableCollection<string> _failedFiles = new();

    public MainWindow(ILogger<MainWindow> logger, NamedPipeClient pipeClient)
    {
        _logger = logger;
        _pipeClient = pipeClient;

        InitializeComponent();

        IncomingList.ItemsSource = _incomingFiles;
        ProcessingList.ItemsSource = _processingFiles;
        CompressedList.ItemsSource = _compressedFiles;
        FailedList.ItemsSource = _failedFiles;

        _pipeClient.PushReceived += OnPushReceived;

        StatusText.Text = "Connecting to server...";
        _pipeClient.Start();
    }

    // ── Button handlers ──────────────────────────────────────────────────────

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
        => _ = RefreshStatusAsync();

    private void StartAutoButton_Click(object sender, RoutedEventArgs e)
        => _ = SendCommandAndRefreshAsync("start-auto", StartAutoButton, "Starting auto processing…");

    private void StopAutoButton_Click(object sender, RoutedEventArgs e)
        => _ = SendCommandAndRefreshAsync("stop-auto", StopAutoButton, "Stopping auto processing…");

    private async Task SendCommandAndRefreshAsync(string command, FrameworkElement button, string pendingText)
    {
        button.IsEnabled = false;
        StatusText.Text = pendingText;

        try
        {
            var raw = await _pipeClient.SendCommandAsync(command, ct: _cts.Token);
            ApplyStatusJson(raw);
        }
        catch (TimeoutException)
        {
            StatusText.Text = "Error: Server is not responding (timeout)";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing command '{Command}'", command);
            StatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async Task RefreshStatusAsync()
    {
        try
        {
            var raw = await _pipeClient.SendCommandAsync("status", ct: _cts.Token);
            ApplyStatusJson(raw);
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

    private void OnPushReceived(string payload) => ApplyStatusJson(payload);

    private void ApplyStatusJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            Dispatcher.InvokeAsync(() =>
            {
                StatusText.Text = "Server not responding";
                StartAutoButton.IsEnabled = false;
                StopAutoButton.IsEnabled = false;
                ClearAllLists();
            });
            return;
        }

        try
        {
            var status = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.StatusResponse);
            if (status is not null)
                Dispatcher.InvokeAsync(() => ApplyStatusToUI(status));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to deserialize status payload");
        }
    }

    private void ApplyStatusToUI(StatusResponse status)
    {
        StatusText.Text = status.Status;

        StartAutoButton.IsEnabled = !status.AutoEnabled;
        StopAutoButton.IsEnabled = status.AutoEnabled;

        UpdateCollection(_incomingFiles, status.Folders.Incoming.Files);
        UpdateCollection(_processingFiles, status.Folders.Processing.Files);
        UpdateCollection(_compressedFiles, status.Folders.Compressed.Files);
        UpdateCollection(_failedFiles, status.Folders.Failed.Files);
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
        _compressedFiles.Clear();
        _failedFiles.Clear();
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