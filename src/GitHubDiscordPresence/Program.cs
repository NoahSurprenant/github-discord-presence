using GitHubDiscordPresence;
using GitHubDiscordPresence.Discord;
using GitHubDiscordPresence.GitHub;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Configuration: Presence__ApplicationId (the Discord application), GITHUB_TOKEN (reads the user's events, private
// ones included), and optionally Presence__DataDirectory, Presence__Rotation, Presence__PrivateImageUrl.
var builder = Host.CreateApplicationBuilder(args);

if (args.Contains("--self-test"))
{
    // The image's smoke test: the SDK and the libraries it needs load, without signing in or connecting.
    DiscordSession.SelfTest(1);
    Console.WriteLine("Discord Social SDK loaded");
    return;
}

builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});
builder.Services.Configure<PresenceOptions>(builder.Configuration.GetSection("Presence"));
builder.Services.AddSingleton(TimeProvider.System);

var githubToken = builder.Configuration["GITHUB_TOKEN"];
if (string.IsNullOrWhiteSpace(githubToken))
    throw new InvalidOperationException("GITHUB_TOKEN is not set");
builder.Services.AddHttpClient<GitHubClient>(http => GitHubClient.Configure(http, githubToken));
builder.Services.AddSingleton<CommitCounter>();

builder.Services.AddHttpClient(nameof(DiscordAuth));
builder.Services.AddSingleton(sp => new DiscordAuth(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(DiscordAuth)),
    ApplicationId(sp),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<DiscordAuth>>()));
builder.Services.AddSingleton(sp => new DiscordSession(
    ApplicationId(sp),
    sp.GetRequiredService<ILogger<DiscordSession>>(),
    sp.GetRequiredService<TimeProvider>()));
builder.Services.AddHostedService<Worker>();

await builder.Build().RunAsync();

static ulong ApplicationId(IServiceProvider sp) =>
    sp.GetRequiredService<IOptions<PresenceOptions>>().Value.ApplicationId is var id and > 0
        ? id
        : throw new InvalidOperationException("Presence__ApplicationId is not set");
