using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ImageDealerUI.Services;
using Microsoft.Extensions.Logging;

namespace ImageDealerUI
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _refreshTimer;
        private readonly NamedPipeClient _pipeClient;
        private readonly ILogger<MainWindow>? _logger;
        private readonly CancellationTokenSource _cts = new();

        public MainWindow(NamedPipeClient pipeClient, ILogger<MainWindow>? logger = null)
        {
            _pipeClient = pipeClient ?? throw new ArgumentNullException(nameof(pipeClient));
            _logger = logger;

            InitializeComponent();

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _refreshTimer.Tick += async (_, __) => await RefreshStatusAsync();
            _refreshTimer.Start();

            _ = RefreshStatusAsync();
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshStatusAsync();
        }

        private async void StartAutoButton_Click(object sender, RoutedEventArgs e)
        {
            StartAutoButton.IsEnabled = false;
            StatusText.Text = "Starting auto processing...";

            try
            {
                var response = await _pipeClient.SendCommandAsync("start-auto", _cts.Token);

                if (string.IsNullOrWhiteSpace(response))
                {
                    StatusText.Text = "No response from server";
                }
                else
                {
                    StatusText.Text = "Auto processing started";
                }

                await RefreshStatusAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error starting auto");
                StatusText.Text = $"Error: {ex.Message}";
            }
            finally
            {
                StartAutoButton.IsEnabled = true;
            }
        }

        private async void StopAutoButton_Click(object sender, RoutedEventArgs e)
        {
            StopAutoButton.IsEnabled = false;
            StatusText.Text = "Stopping auto processing...";

            try
            {
                var response = await _pipeClient.SendCommandAsync("stop-auto", _cts.Token);

                if (string.IsNullOrWhiteSpace(response))
                {
                    StatusText.Text = "No response from server";
                }
                else
                {
                    StatusText.Text = "Auto processing stopped";
                }

                await RefreshStatusAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error stopping auto");
                StatusText.Text = $"Error: {ex.Message}";
            }
            finally
            {
                StopAutoButton.IsEnabled = true;
            }
        }

        private async Task RefreshStatusAsync()
        {
            try
            {
                var response = await _pipeClient.SendCommandAsync("status", _cts.Token);

                if (string.IsNullOrWhiteSpace(response))
                {
                    StatusText.Text = "Server not responding";
                    StartAutoButton.IsEnabled = false;
                    StopAutoButton.IsEnabled = false;
                    ClearAllLists();
                    return;
                }

                UpdateUIFromStatus(response);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error refreshing status");
                StatusText.Text = $"Error: {ex.Message}";
            }
        }

        private void UpdateUIFromStatus(string jsonResponse)
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonResponse);
                var root = doc.RootElement;

                StatusText.Text = root.TryGetProperty("Status", out var status)
                    ? status.GetString() ?? "Unknown"
                    : "Unknown";

                var autoEnabled = root.TryGetProperty("AutoEnabled", out var auto) && auto.GetBoolean();
                StartAutoButton.IsEnabled = !autoEnabled;
                StopAutoButton.IsEnabled = autoEnabled;

                if (root.TryGetProperty("Folders", out var folders))
                {
                    UpdateFileList("Incoming", folders, IncomingList);
                    UpdateFileList("Processing", folders, ProcessingList);
                    UpdateFileList("Compressed", folders, CompressedList);
                    UpdateFileList("Failed", folders, FailedList);
                }
            }
            catch (JsonException ex)
            {
                _logger?.LogError(ex, "Invalid JSON response");
                StatusText.Text = "Invalid server response";
            }
        }

        private void UpdateFileList(string folderName, JsonElement folders, System.Windows.Controls.ListBox listBox)
        {
            if (!folders.TryGetProperty(folderName, out var folder))
            {
                listBox.ItemsSource = null;
                return;
            }

            if (!folder.TryGetProperty("Files", out var files))
            {
                listBox.ItemsSource = null;
                return;
            }

            var items = files.EnumerateArray()
                .Select(f => f.GetString() ?? "")
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .ToList();

            listBox.ItemsSource = items;
        }

        private void ClearAllLists()
        {
            IncomingList.ItemsSource = null;
            ProcessingList.ItemsSource = null;
            CompressedList.ItemsSource = null;
            FailedList.ItemsSource = null;
        }

        protected override void OnClosed(EventArgs e)
        {
            _refreshTimer.Stop();
            _cts.Cancel();
            _cts.Dispose();
            base.OnClosed(e);
        }
    }
}