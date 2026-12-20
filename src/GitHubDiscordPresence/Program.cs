using GitHubDiscordPresence;
using GitHubDiscordPresence.Discord;
using GitHubDiscordPresence.GitHub;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Configuration: Presence__ApplicationId (the Discord application), GITHUB_TOKEN (a classic token with repo, or a
// fine-grained one: see the README), and optionally Presence__DataDirectory, Presence__Rotation, Presence__PrivateImageUrl.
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
// One client for the pod's life: it keeps the ETag and the last timeline. Its connections are recycled every few
// minutes, so a change of GitHub's addresses is picked up.
builder.Services.AddSingleton(sp =>
{
    var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
    GitHubClient.Configure(http, githubToken);
    return new GitHubClient(http, sp.GetRequiredService<ILogger<GitHubClient>>(), sp.GetRequiredService<TimeProvider>());
});
builder.Services.AddSingleton<CommitCounter>();
builder.Services.AddSingleton<ActivitySource>();

builder.Services.AddSingleton(sp =>
{
    var marker = sp.GetRequiredService<IOptions<PresenceOptions>>().Value.SignInMarker;
    if (string.IsNullOrEmpty(marker))
        marker = null;
    else
        File.Delete(marker); // a restart mid-sign-in left it: nothing waits yet
    return new DiscordAuth(
        new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }),
        ApplicationId(sp),
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILogger<DiscordAuth>>(),
        marker);
});
builder.Services.AddSingleton(sp => new DiscordSession(
    ApplicationId(sp),
    sp.GetRequiredService<ILogger<DiscordSession>>(),
    sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<IPresenceDisplay>(sp => sp.GetRequiredService<DiscordSession>());
builder.Services.AddSingleton(sp => new TokenStore(sp.GetRequiredService<IOptions<PresenceOptions>>().Value.DataDirectory));
builder.Services.AddSingleton(sp => new PresenceLoop(
    sp.GetRequiredService<IOptions<PresenceOptions>>().Value,
    githubToken,
    sp.GetRequiredService<GitHubClient>(),
    sp.GetRequiredService<CommitCounter>(),
    sp.GetRequiredService<ActivitySource>(),
    sp.GetRequiredService<DiscordAuth>(),
    sp.GetRequiredService<TokenStore>(),
    sp.GetRequiredService<IPresenceDisplay>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<PresenceLoop>>()));
builder.Services.AddHostedService<Worker>();

await builder.Build().RunAsync();

static ulong ApplicationId(IServiceProvider sp) =>
    sp.GetRequiredService<IOptions<PresenceOptions>>().Value.ApplicationId is var id and > 0
        ? id
        : throw new InvalidOperationException("Presence__ApplicationId is not set");
