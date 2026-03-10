using System.Net;
using System.Net.Http;
using ImageDealer.Models;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class NetworkHealthServiceTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Handler { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Handler(request));
    }

    private sealed class FakeHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;

        public FakeHttpClientFactory(HttpClient client) => _client = client;

        public HttpClient CreateClient(string name) => _client;
    }

    private static NetworkHealthService CreateService(HttpMessageHandler handler, ImageDealerConfiguration? optionsOverride = null)
    {
        var options = optionsOverride ?? new ImageDealerConfiguration
        {
            NetworkHealthFailureThreshold = 2,
            NetworkHealthRelativeEndpoint = "/health"
        };

        var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        var factory = new FakeHttpClientFactory(client);
        var logger = NullLogger<NetworkHealthService>.Instance;
        return new NetworkHealthService(factory, options, logger);
    }

    private static Task InvokeProbeAsync(NetworkHealthService svc, CancellationToken ct)
    {
        var method = typeof(NetworkHealthService)
            .GetMethod("ProbeOnceAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (Task)method.Invoke(svc, new object[] { ct })!;
    }

    [Fact]
    public async Task Probe_FailuresBeyondThreshold_MarkOffline()
    {
        var handler = new FakeHandler
        {
            Handler = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        };
        var options = new ImageDealerConfiguration
        {
            NetworkHealthFailureThreshold = 2,
            NetworkHealthRelativeEndpoint = "/health"
        };
        var svc = CreateService(handler, options);

        // Start online by forcing a success first
        handler.Handler = _ => new HttpResponseMessage(HttpStatusCode.OK);
        await InvokeProbeAsync(svc, CancellationToken.None);
        Assert.True(svc.IsApiReachable);

        // Now fail twice to cross threshold
        handler.Handler = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await InvokeProbeAsync(svc, CancellationToken.None);
        Assert.True(svc.IsApiReachable); // first failure, still online

        await InvokeProbeAsync(svc, CancellationToken.None);
        Assert.False(svc.IsApiReachable);
        Assert.NotNull(svc.LastCheckUtc);
    }

    [Fact]
    public async Task Probe_SuccessAfterFailures_MarkOnlineAndResetFailures()
    {
        var handler = new FakeHandler
        {
            Handler = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        };
        var options = new ImageDealerConfiguration
        {
            NetworkHealthFailureThreshold = 1,
            NetworkHealthRelativeEndpoint = "/health"
        };
        var svc = CreateService(handler, options);

        // Start online
        handler.Handler = _ => new HttpResponseMessage(HttpStatusCode.OK);
        await InvokeProbeAsync(svc, CancellationToken.None);
        Assert.True(svc.IsApiReachable);

        // Fail once to go offline
        handler.Handler = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await InvokeProbeAsync(svc, CancellationToken.None);
        Assert.False(svc.IsApiReachable);

        // Success again should mark online
        handler.Handler = _ => new HttpResponseMessage(HttpStatusCode.OK);
        await InvokeProbeAsync(svc, CancellationToken.None);
        Assert.True(svc.IsApiReachable);
    }

    [Fact]
    public async Task WaitForOnlineAsync_BlocksUntilOnline()
    {
        var handler = new FakeHandler
        {
            Handler = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        };
        var options = new ImageDealerConfiguration
        {
            NetworkHealthFailureThreshold = 1,
            NetworkHealthRelativeEndpoint = "/health"
        };
        var svc = CreateService(handler, options);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // Ensure offline by failing a probe
        await InvokeProbeAsync(svc, CancellationToken.None);
        Assert.False(svc.IsApiReachable);

        var waitTask = svc.WaitForOnlineAsync(cts.Token);

        // After some delay, simulate success
        handler.Handler = _ => new HttpResponseMessage(HttpStatusCode.OK);
        await InvokeProbeAsync(svc, CancellationToken.None);

        await waitTask;
        Assert.True(svc.IsApiReachable);
    }
}

