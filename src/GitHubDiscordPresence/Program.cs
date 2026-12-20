using GitHubDiscordPresence;
using GitHubDiscordPresence.Discord;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Telemetry;
using Microsoft.Extensions.Options;
using Serilog;

// Configuration: Presence__ApplicationId (the Discord application), GITHUB_TOKEN (a classic token with repo, or a
// fine-grained one: see the README), optionally Presence__DataDirectory, Presence__Rotation, Presence__PrivateImageUrl,
// and the standard OTEL_* variables for telemetry (README, "Telemetry").
if (Array.IndexOf(args, "--preview") is var preview and >= 0)
{
    // The cards on made-up data as a page, for the pull request screenshots (CI); nothing is signed in to.
    var path = preview + 1 < args.Length ? args[preview + 1] : "preview.html";
    // An optional second argument: where the small icons are (CI passes the checkout's assets/icons/).
    var icons = preview + 2 < args.Length ? new GitHubDiscordPresence.Presence.PresenceIcons(args[preview + 2]) : null;
    File.WriteAllText(path, GitHubDiscordPresence.Presence.PreviewPage.Render(icons));
    Console.WriteLine($"Wrote {path}");
    return 0;
}

if (args.Contains("--self-test"))
{
    // The image's smoke test: the SDK and the libraries it needs load, without signing in or connecting.
    DiscordSession.SelfTest(1);
    Console.WriteLine("Discord Social SDK loaded");
    return 0;
}

Log.Logger = LoggingExtensions.CreateBootstrapLogger();
try
{
    Log.Information("Starting up");
    var builder = WebApplication.CreateBuilder(args);
    var telemetry = TelemetryOptions.FromConfiguration(builder.Configuration, builder.Environment,
        TelemetryOptions.ServiceVersionOf(typeof(Program).Assembly));
    builder.AddSerilogLogging(telemetry);
    builder.Services.AddMetricsAndTracing(telemetry, builder.Configuration);
    builder.Services.AddAppHealthChecks(builder.Configuration);

    builder.Services.Configure<PresenceOptions>(builder.Configuration.GetSection("Presence"));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<PresenceStatus>();

    var githubToken = builder.Configuration["GITHUB_TOKEN"];
    if (string.IsNullOrWhiteSpace(githubToken))
        throw new InvalidOperationException("GITHUB_TOKEN is not set");
    // One client for the pod's life: it keeps what it learnt about repositories. Its connections are recycled every
    // few minutes, so a change of GitHub's addresses is picked up.
    builder.Services.AddSingleton(sp =>
    {
        var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        GitHubClient.Configure(http, githubToken);
        return new GitHubClient(http, sp.GetRequiredService<ILogger<GitHubClient>>(), sp.GetRequiredService<TimeProvider>());
    });
    builder.Services.AddSingleton<CommitCounter>();
    builder.Services.AddSingleton<GitHubDiscordPresence.GitHub.ActivitySource>();

    builder.Services.AddSingleton(sp => new DiscordAuth(
        new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }),
        ApplicationId(sp),
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILogger<DiscordAuth>>(),
        sp.GetRequiredService<PresenceStatus>()));
    builder.Services.AddSingleton(sp => new DiscordSession(
        ApplicationId(sp),
        sp.GetRequiredService<ILogger<DiscordSession>>(),
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<PresenceStatus>()));
    builder.Services.AddSingleton<IPresenceDisplay>(sp => sp.GetRequiredService<DiscordSession>());
    builder.Services.AddSingleton(sp => new TokenStore(sp.GetRequiredService<IOptions<PresenceOptions>>().Value.DataDirectory));
    builder.Services.AddSingleton(sp => new PresenceLoop(
        sp.GetRequiredService<IOptions<PresenceOptions>>().Value,
        githubToken,
        sp.GetRequiredService<GitHubClient>(),
        sp.GetRequiredService<CommitCounter>(),
        sp.GetRequiredService<GitHubDiscordPresence.GitHub.ActivitySource>(),
        sp.GetRequiredService<DiscordAuth>(),
        sp.GetRequiredService<TokenStore>(),
        sp.GetRequiredService<IPresenceDisplay>(),
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILogger<PresenceLoop>>(),
        sp.GetRequiredService<PresenceStatus>()));
    builder.Services.AddHostedService<Worker>();

    var app = builder.Build();
    // Only the health endpoints: no other HTTP surface.
    app.MapAppHealthChecks();
    // Looked up before running: RunAsync disposes the services when the host stops, so asking afterwards throws
    // (every shutdown logged a false "Stopped by an error" and exited 1).
    var worker = app.Services.GetServices<IHostedService>().OfType<Worker>().Single();
    await app.RunAsync();
    // A worker that failed stops the host without throwing here (BackgroundService's StopHost): report it as the
    // failure it is, so the pod exits non-zero with a Fatal line.
    if (worker.ExecuteTask is { IsFaulted: true } failed)
    {
        Log.Fatal(failed.Exception!.GetBaseException(), "The presence worker stopped with an error");
        return 1;
    }
    return 0;
}
catch (Exception e)
{
    Log.Fatal(e, "Stopped by an error");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static ulong ApplicationId(IServiceProvider sp) =>
    sp.GetRequiredService<IOptions<PresenceOptions>>().Value.ApplicationId is var id and > 0
        ? id
        : throw new InvalidOperationException("Presence__ApplicationId is not set");
