using ImageDealerUI.Models;
using ImageDealerUI.Services;
using Microsoft.Extensions.Logging;
using Shared.Contracts.Responses;
using Shared.Serialization;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ImageDealerUI
{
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

            _pipeClient.OnMessage += HandleMessageAsync;
            StatusText.Text = "Connecting to server...";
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
            catch (TimeoutException)
            {
                StatusText.Text = "Error: Server is not responding (Timeout)";
            }
            catch (OperationCanceledException)
            {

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

        private async Task HandleMessageAsync(string payload, bool isPush)
        {
            try
            {
                var status = JsonSerializer.Deserialize(payload, SharedJsonSerializerContext.Default.StatusResponse);
                await Dispatcher.InvokeAsync(() => ApplyParsedDataToUI(status!));
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error handling server message (isPush: {IsPush})", isPush);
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

                var status = JsonSerializer.Deserialize(responseRaw, SharedJsonSerializerContext.Default.StatusResponse);
                await Dispatcher.InvokeAsync(() => ApplyParsedDataToUI(status!));
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error refreshing status");
                StatusText.Text = $"Error: {ex.Message}";
            }
        }

        private void ApplyParsedDataToUI(StatusResponse statusResponse)
        {
            StatusText.Text = statusResponse.Status;

            StartAutoButton.IsEnabled = !statusResponse.AutoEnabled;
            StopAutoButton.IsEnabled = statusResponse.AutoEnabled;

            UpdateCollection(_incomingFiles, statusResponse.Folders.Incoming.Files);
            UpdateCollection(_processingFiles, statusResponse.Folders.Processing.Files);
            UpdateCollection(_compressedFiles, statusResponse.Folders.Compressed.Files);
            UpdateCollection(_failedFiles, statusResponse.Folders.Failed.Files);
        }

        private static void UpdateCollection(ObservableCollection<string> collection, string[]? items)
        {
            collection.Clear();
            if (items == null) return;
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
            _pipeClient.OnMessage -= HandleMessageAsync;
            _cts.Cancel();

            try { await _pipeClient.StopAsync(); } catch { }

            _cts.Dispose();
            base.OnClosed(e);
        }
    }
}