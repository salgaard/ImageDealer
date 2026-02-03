using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ImageDealerUI.Services;
using Microsoft.Extensions.Logging;
using Shared;

namespace ImageDealerUI
{
    public partial class MainWindow : Window
    {
        private readonly NamedPipeClient _pipeClient;
        private readonly ILogger<MainWindow>? _logger;
        private readonly CancellationTokenSource _cts = new();

        private readonly ObservableCollection<string> _incomingFiles = new();
        private readonly ObservableCollection<string> _processingFiles = new();
        private readonly ObservableCollection<string> _compressedFiles = new();
        private readonly ObservableCollection<string> _failedFiles = new();

        public MainWindow(ILogger<MainWindow>? logger = null, ILogger<NamedPipeClient>? namedPipeLogger = null)
        {
            _pipeClient = new NamedPipeClient(logger: namedPipeLogger);
            _logger = logger;

            InitializeComponent();

            IncomingList.ItemsSource = _incomingFiles;
            ProcessingList.ItemsSource = _processingFiles;
            CompressedList.ItemsSource = _compressedFiles;
            FailedList.ItemsSource = _failedFiles;

            _pipeClient.OnServerPush += HandleServerPushAsync;
            _pipeClient.OnServerResponse += HandleServerResponseAsync;
            StatusText.Text = "Connecting to server…";
            _pipeClient.Start();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
            => _ = RefreshStatusAsync();

        private void StartAutoButton_Click(object sender, RoutedEventArgs e)
            => _ = SendAutoCommandAsync("start-auto", StartAutoButton, "Starting auto processing…");

        private void StopAutoButton_Click(object sender, RoutedEventArgs e)
            => _ = SendAutoCommandAsync("stop-auto", StopAutoButton, "Stopping auto processing…");

        private async Task SendAutoCommandAsync(string command, FrameworkElement button, string statusText)
        {
            button.IsEnabled = false;
            StatusText.Text = statusText;

            try
            {
                await _pipeClient.SendCommandAsync(command, _cts.Token);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error executing command {Command}", command);
                StatusText.Text = $"Error: {ex.Message}";
            }
            finally
            {
                button.IsEnabled = true;
            }
        }

        private async Task HandleServerPushAsync(string raw)
        {
            try
            {
                var message = PipeProtocol.Deserialize(raw);
                if (message is PushMessage push)
                {
                    var parsedData = ParseStatus(push.Payload);
                    await Dispatcher.InvokeAsync(() => ApplyParsedDataToUI(parsedData));
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error handling server push");
            }
        }

        private async Task HandleServerResponseAsync(string raw)
        {
            try
            {
                var message = PipeProtocol.Deserialize(raw);
                if (message is ResponseMessage response)
                {
                    var parsedData = ParseStatus(response.Payload);
                    await Dispatcher.InvokeAsync(() => ApplyParsedDataToUI(parsedData));
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error handling server push");
            }
        }

        private async Task RefreshStatusAsync()
        {
            try
            {
                var responseRaw = await _pipeClient.SendCommandAsync("status", _cts.Token);

                if (string.IsNullOrWhiteSpace(responseRaw))
                {
                    StatusText.Text = "Server not responding";
                    StartAutoButton.IsEnabled = false;
                    StopAutoButton.IsEnabled = false;
                    ClearAllLists();
                    return;
                }

                var parsedData = ParseStatus(responseRaw);
                await Dispatcher.InvokeAsync(() => ApplyParsedDataToUI(parsedData));
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error refreshing status");
                StatusText.Text = $"Error: {ex.Message}";
            }
        }

        private StatusData ParseStatus(string json)
        {
            var data = new StatusData();

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                data.Status = root.TryGetProperty("Status", out var status)
                    ? status.GetString() ?? "Unknown"
                    : "Unknown";

                data.AutoEnabled = root.TryGetProperty("AutoEnabled", out var auto)
                    && auto.GetBoolean();

                if (root.TryGetProperty("Folders", out var folders))
                {
                    data.Incoming = GetFilesFromFolder(folders, "Incoming");
                    data.Processing = GetFilesFromFolder(folders, "Processing");
                    data.Compressed = GetFilesFromFolder(folders, "Compressed");
                    data.Failed = GetFilesFromFolder(folders, "Failed");
                }
            }
            catch (JsonException ex)
            {
                _logger?.LogError(ex, "Invalid JSON response");
                data.Status = "Invalid server response";
            }

            return data;
        }

        private void ApplyParsedDataToUI(StatusData data)
        {
            StatusText.Text = data.Status;

            StartAutoButton.IsEnabled = !data.AutoEnabled;
            StopAutoButton.IsEnabled = data.AutoEnabled;

            UpdateCollection(_incomingFiles, data.Incoming);
            UpdateCollection(_processingFiles, data.Processing);
            UpdateCollection(_compressedFiles, data.Compressed);
            UpdateCollection(_failedFiles, data.Failed);
        }

        private static void UpdateCollection(ObservableCollection<string> collection, string[]? items)
        {
            collection.Clear();
            if (items == null) return;
            foreach (var item in items)
                collection.Add(item);
        }

        private static string[] GetFilesFromFolder(JsonElement folders, string folderName)
        {
            if (!folders.TryGetProperty(folderName, out var folder)) return Array.Empty<string>();
            if (!folder.TryGetProperty("Files", out var files)) return Array.Empty<string>();
            return files.EnumerateArray()
                        .Select(f => f.GetString() ?? "")
                        .Where(f => !string.IsNullOrWhiteSpace(f))
                        .ToArray();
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
            _pipeClient.OnServerPush -= HandleServerPushAsync;
            _cts.Cancel();

            try
            {
                await _pipeClient.StopAsync();
            }
            catch { /* ignore */ }

            _cts.Dispose();
            base.OnClosed(e);
        }

        private class StatusData
        {
            public string Status { get; set; } = "Unknown";
            public bool AutoEnabled { get; set; }
            public string[]? Incoming { get; set; }
            public string[]? Processing { get; set; }
            public string[]? Compressed { get; set; }
            public string[]? Failed { get; set; }
        }
    }
}
