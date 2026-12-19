using GitHubDiscordPresence.Discord;

namespace GitHubDiscordPresence.Tests;

public sealed class TokenStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "presence-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Tokens_survive_a_restart_and_only_their_owner_can_read_them()
    {
        var tokens = new TokenSet("at", "rt", DateTimeOffset.Parse("2026-12-26T20:00:00Z"));
        new TokenStore(_dir).Save(tokens);

        Assert.Equal(tokens, new TokenStore(_dir).Load());
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_dir, "discord-tokens.json")));
    }

    [Fact]
    public void No_file_or_a_damaged_one_means_signing_in()
    {
        Assert.Null(new TokenStore(_dir).Load());
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "discord-tokens.json"), "{not json");
        Assert.Null(new TokenStore(_dir).Load());
    }

    [Fact]
    public void Delete_forgets_the_tokens()
    {
        var store = new TokenStore(_dir);
        store.Save(new TokenSet("at", "rt", DateTimeOffset.UnixEpoch));
        store.Delete();
        Assert.Null(store.Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }
}
