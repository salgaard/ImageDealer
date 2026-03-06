using ImageDealerUI.Models;
using ImageDealerUI.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Windows;

namespace ImageDealerUI
{
    /// <summary>
    /// WPF application bootstrapper that wires up the generic host, loads
    /// configuration and dependency injection, and shows the main window.
    /// </summary>
    public partial class App : Application
    {
        private IHost? _host;

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _host = Host.CreateDefaultBuilder()
                .UseContentRoot(AppContext.BaseDirectory)
                .ConfigureHostConfiguration(cfg =>
                {
                    cfg.SetBasePath(AppContext.BaseDirectory);
                })
                .ConfigureAppConfiguration((ctx, cfg) =>
                {
                    cfg.SetBasePath(AppContext.BaseDirectory);
                    cfg.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);
                })
                .ConfigureLogging((ctx, lb) =>
                {
                    lb.SetMinimumLevel(LogLevel.Debug);
                    lb.AddConsole();
                    lb.AddDebug();
                })
                .ConfigureServices((context, services) =>
                {
                    services.Configure<NamedPipeOptions>(context.Configuration.GetSection(NamedPipeOptions.SectionName));
                    services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<NamedPipeOptions>>().Value);

                    services.AddSingleton<NamedPipeClient>();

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