using ImageDealerUI.Logging;
using ImageDealerUI.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Windows;

namespace ImageDealerUI
{
    public partial class App : Application
    {
        private IHost? _host;

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _host = Host.CreateDefaultBuilder()
                .ConfigureHostConfiguration(cfg =>
                {
                    cfg.SetBasePath(AppContext.BaseDirectory);
                })
                .ConfigureAppConfiguration((ctx, cfg) =>
                {
                    cfg.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
                })
                .ConfigureLogging((ctx, lb) =>
                {
                    lb.SetMinimumLevel(LogLevel.Debug);
                    lb.AddConsole();
                    lb.AddDebug();

                    lb.AddProvider(
                        new FileLoggerProvider(
                            "logs/wpf.log",
                            LogLevel.Information
                        )
                    );
                })
                .ConfigureServices((context, services) =>
                {
                    var config = context.Configuration;
                    var pipeName = config.GetSection("ImageDealer").GetValue<string>("NamedPipeName") ?? "ImageDealerPipe";
                    var timeout = config.GetSection("ImageDealer").GetValue<int>("ConnectTimeoutMs", 5000);

                    services.AddSingleton<NamedPipeClient>(sp =>
                    {
                        var logger = sp.GetRequiredService<ILogger<NamedPipeClient>>();
                        return new NamedPipeClient(pipeName, timeout, logger);
                    });

                    services.AddSingleton<MainWindow>();
                })
                .Build();

            await _host.StartAsync();

            var main = _host.Services.GetRequiredService<MainWindow>();
            main.Show();
        }

        protected override async void OnExit(ExitEventArgs e)
        {
            if (_host != null)
            {
                try
                {
                    await _host.StopAsync(TimeSpan.FromSeconds(5));
                    _host.Dispose();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error during shutdown: {ex}");
                }
            }

            base.OnExit(e);
        }
    }
}