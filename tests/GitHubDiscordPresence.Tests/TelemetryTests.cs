using System.Diagnostics.Metrics;
using System.Net;
using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace GitHubDiscordPresence.Tests;

public sealed class TelemetryTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-19T20:00:00Z"));
    private readonly PresenceStatus _status;
    private WebApplication? _app;

    public TelemetryTests() => _status = new PresenceStatus(_time);

    private async Task<HttpClient> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(_status);
        builder.Services.AddAppHealthChecks(builder.Configuration);
        _app = builder.Build();
        _app.MapAppHealthChecks();
        await _app.StartAsync();
        return _app.GetTestClient();
    }

    private static async Task<(HttpStatusCode Code, string Body)> Get(HttpClient http, string path)
    {
        var r = await http.GetAsync(path);
        return (r.StatusCode, await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Ready_fails_while_a_Discord_sign_in_waits_and_never_shows_the_link()
    {
        var http = await StartAsync();
        _status.SignInWaiting("https://discord.com/activate?user_code=SECRET");

        var ready = await Get(http, "/health/ready");
        var live = await Get(http, "/health/live");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.Code);
        Assert.Equal(HttpStatusCode.OK, live.Code); // never restarted for it
        Assert.DoesNotContain("SECRET", ready.Body + (await Get(http, "/health")).Body);

        _status.SignInEnded();
        Assert.Equal(HttpStatusCode.OK, (await Get(http, "/health/ready")).Code);
    }

    [Fact]
    public async Task Discord_down_or_a_stale_poll_is_degraded_but_still_ready()
    {
        var http = await StartAsync();
        _status.DiscordStatusChanged("Disconnected", ready: false);

        Assert.Equal(HttpStatusCode.OK, (await Get(http, "/health/ready")).Code);
        Assert.Equal("Degraded", (await Get(http, "/health")).Body);

        _status.DiscordStatusChanged("Ready", ready: true);
        _status.PollSucceeded(new ActivitySummary(1, 1, 1, 0, null, null, null));
        Assert.Equal("Healthy", (await Get(http, "/health")).Body);

        _time.Advance(HealthCheckExtensions.GitHubStaleAfter + TimeSpan.FromMinutes(1));
        Assert.Equal("Degraded", (await Get(http, "/health")).Body);
    }

    [Fact]
    public void The_apps_metrics_report_its_state()
    {
        var seen = new Dictionary<string, double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == _status.Meter) // not another test's instance
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((i, v, _, _) => seen[i.Name] = v);
        listener.SetMeasurementEventCallback<double>((i, v, _, _) => seen[i.Name] = v);
        listener.SetMeasurementEventCallback<long>((i, v, _, _) => seen[i.Name] = seen.GetValueOrDefault(i.Name) + v);
        listener.Start();

        _status.SignInWaiting("x");
        _status.DiscordStatusChanged("Ready", ready: true);
        _status.PollSucceeded(new ActivitySummary(64, 30, 6, 28, null, null, null));
        _status.PollFailed();
        _time.Advance(TimeSpan.FromSeconds(42));
        listener.RecordObservableInstruments();

        Assert.Equal(1, seen["presence.discord.sign_in_waiting"]);
        Assert.Equal(1, seen["presence.discord.ready"]);
        Assert.Equal(64, seen["presence.github.commits"]);
        Assert.Equal(28, seen["presence.github.merged_pull_requests"]);
        Assert.Equal(42, seen["presence.github.last_poll_age"]);
        Assert.Equal(2, seen["presence.github.polls"]);
    }

    [Fact]
    public void Telemetry_settings_come_from_the_standard_variables()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OTEL_SERVICE_NAME"] = "github-discord-presence",
            ["OTEL_RESOURCE_ATTRIBUTES"] = "deployment.environment.name=prod",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://otel-collector.opentelemetry.svc.cluster.local:4317",
            ["HOSTNAME"] = "github-discord-presence-abc",
        }).Build();

        var t = TelemetryOptions.FromConfiguration(config, new TestEnvironment(), "abc1234");

        Assert.Equal("github-discord-presence", t.ServiceName);
        Assert.Equal("prod", t.Environment);
        Assert.Equal("github-discord-presence-abc", t.ServiceInstanceId);
        Assert.Equal(OtlpWireProtocol.Grpc, t.Protocol);
        Assert.Equal(new Uri("http://otel-collector.opentelemetry.svc.cluster.local:4317"), t.SignalEndpoint("logs"));
        Assert.Equal("abc1234", t.ResourceAttributes["service.version"]);
    }

    [Fact]
    public void The_shipped_settings_keep_framework_request_logs_out()
    {
        // appsettings.json, as published next to the app: without these, every health probe logs request lines.
        var settings = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false).Build();

        Assert.Equal("Warning", settings["Serilog:MinimumLevel:Override:Microsoft"]);
        Assert.Equal("Warning", settings["Serilog:MinimumLevel:Override:System"]);
        Assert.Equal("Information", settings["Serilog:MinimumLevel:Override:GitHubDiscordPresence"]);
    }

    [Fact]
    public void No_endpoint_means_no_export()
    {
        var t = TelemetryOptions.FromConfiguration(new ConfigurationBuilder().Build(), new TestEnvironment());

        Assert.False(t.ExportEnabled);
        Assert.Null(t.SignalEndpoint("traces"));
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "GitHubDiscordPresence";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
        _status.Dispose();
    }
}
