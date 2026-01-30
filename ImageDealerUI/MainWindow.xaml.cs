using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace ImageDealerUI
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _refreshTimer;
        private const string PipeName = "ImageDealerPipe"; // must match ImageDealerOptions.NamedPipeName
        private const int ConnectTimeoutMs = 2000;

        public MainWindow()
        {
            InitializeComponent();

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _refreshTimer.Tick += async (_, __) => await RefreshStatusAsync();
            _refreshTimer.Start();

            // initial load
            _ = RefreshStatusAsync();
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshStatusAsync();
        }

        private async void StartAutoButton_Click(object sender, RoutedEventArgs e)
        {
            StatusText.Text = "Starting automatic sync...";
            var res = await SendCommandAsync("start-auto");
            if (string.IsNullOrWhiteSpace(res))
                StatusText.Text = "No response (start-auto)";
            else
            {
                StatusText.Text = "Automatic sync requested";
            }

            await RefreshStatusAsync();
        }

        private async void StopAutoButton_Click(object sender, RoutedEventArgs e)
        {
            StatusText.Text = "Stopping automatic sync...";
            var res = await SendCommandAsync("stop-auto");
            if (string.IsNullOrWhiteSpace(res))
                StatusText.Text = "No response (stop-auto)";
            else
            {
                StatusText.Text = "Automatic sync stop requested";
            }

            await RefreshStatusAsync();
        }

        private async Task RefreshStatusAsync()
        {
            try
            {
                var response = await SendCommandAsync("status");
                if (string.IsNullOrWhiteSpace(response))
                {
                    StatusText.Text = "No response from worker";
                    // ensure buttons are in a reasonable state when no worker present
                    StartAutoButton.IsEnabled = true;
                    StopAutoButton.IsEnabled = false;
                    return;
                }

                using var doc = JsonDocument.Parse(response);
                var root = doc.RootElement;

                StatusText.Text = root.TryGetProperty("Status", out var statusEl) ? statusEl.GetString() ?? "" : "";

                var autoEnabled = root.TryGetProperty("AutoEnabled", out var autoEl) && autoEl.GetBoolean();

                StartAutoButton.IsEnabled = !autoEnabled;
                StopAutoButton.IsEnabled = autoEnabled;

                var folders = root.GetProperty("Folders");

                void FillList(string propName, System.Windows.Controls.ListBox listBox)
                {
                    listBox.ItemsSource = null;
                    if (!folders.TryGetProperty(propName, out var folderEl)) return;
                    if (!folderEl.TryGetProperty("Files", out var filesEl)) return;

                    var items = filesEl.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
                    listBox.ItemsSource = items;
                }

                FillList("Incoming", IncomingList);
                FillList("Processing", ProcessingList);
                FillList("Compressed", CompressedList);
                FillList("Failed", FailedList);
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Error: {ex.Message}";
            }
        }

        private async Task<string?> SendCommandAsync(string command)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                // NamedPipeClientStream.Connect(int) is synchronous; using Task.Run wrapper for timeout-friendly connect
                var connectTask = Task.Run(() => client.Connect(ConnectTimeoutMs));
                await connectTask.ConfigureAwait(false);
                if (!client.IsConnected) return null;

                using var writer = new StreamWriter(client, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);

                await writer.WriteLineAsync(command);
                // read one line response
                var response = await reader.ReadLineAsync();
                return response;
            }
            catch
            {
                return null;
            }
        }
    }
}