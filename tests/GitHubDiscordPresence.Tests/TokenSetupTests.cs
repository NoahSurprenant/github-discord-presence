using System.Text.Json;
using GitHubDiscordPresence.GitHub;

namespace GitHubDiscordPresence.Tests;

public class TokenSetupTests
{
    [Fact]
    public void A_classic_token_with_repo_has_nothing_to_warn_about()
    {
        var setup = TokenSetup.Evaluate("ghp_abc", new HashSet<string> { "repo", "read:user" });

        Assert.Equal(TokenKind.Classic, setup.Kind);
        Assert.Empty(setup.Warnings);
    }

    [Fact]
    public void A_classic_token_without_repo_is_warned_about()
    {
        var setup = TokenSetup.Evaluate("ghp_abc", new HashSet<string>());

        Assert.Contains(setup.Warnings, w => w.Contains("'repo' scope"));
    }

    [Fact]
    public void A_fine_grained_token_is_recognised()
    {
        var setup = TokenSetup.Evaluate("github_pat_abc", null);

        Assert.Equal(TokenKind.FineGrained, setup.Kind);
        Assert.Empty(setup.Warnings);
    }

    [Fact]
    public void Another_kind_of_token_is_warned_about_and_treated_as_classic()
    {
        var setup = TokenSetup.Evaluate("gho_abc", new HashSet<string> { "repo" });

        Assert.Equal(TokenKind.Other, setup.Kind);
        Assert.Single(setup.Warnings);
    }

    private static readonly RecentRepo Secret = new("me/secret", IsPrivate: true, "https://avatars.example/me", DateTimeOffset.UnixEpoch);
    private static readonly RecentRepo Tools = new("me/tools", IsPrivate: false, "https://avatars.example/me", DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("push", false)]
    [InlineData("force_push", false)]
    [InlineData("branch_creation", true)]
    public void Repository_activity_becomes_pushes(string kind, bool newBranch)
    {
        var json = Events.ActivityJson(7, kind, "2026-12-19T19:58:00Z", before: newBranch ? new string('0', 40) : "aaa");

        var e = GitHubEvent.FromRepoActivity(Secret, JsonDocument.Parse(json).RootElement)!;

        Assert.Equal(GitHubEvent.PushType, e.Type);
        Assert.Equal("me/secret", e.RepoName);
        Assert.False(e.IsPublic);
        Assert.Equal(newBranch, e.Push!.CreatesBranch);
        Assert.Equal(7, e.Push.PushId);
        Assert.Equal("bbb", e.Push.Head);
    }

    [Fact]
    public void A_public_repositorys_pushes_are_public_with_its_owners_avatar()
    {
        var e = GitHubEvent.FromRepoActivity(Tools, JsonDocument.Parse(Events.ActivityJson(1, "push", "2026-12-19T19:58:00Z")).RootElement)!;

        Assert.True(e.IsPublic);
        Assert.Equal("https://avatars.example/me", e.AvatarUrl);
    }

    [Theory]
    [InlineData("pr_merge")] // merges come from search, with their numbers
    [InlineData("branch_deletion")]
    public void Other_repository_activity_is_dropped(string kind) =>
        Assert.Null(GitHubEvent.FromRepoActivity(Secret, JsonDocument.Parse(Events.ActivityJson(7, kind, "2026-12-19T19:58:00Z")).RootElement));
}
