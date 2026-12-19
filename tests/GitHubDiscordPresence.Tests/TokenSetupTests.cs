using System.Text.Json;
using GitHubDiscordPresence.GitHub;

namespace GitHubDiscordPresence.Tests;

public class TokenSetupTests
{
    [Fact]
    public void A_classic_token_with_repo_reads_private_activity_from_the_timeline()
    {
        var setup = TokenSetup.Evaluate("ghp_abc", new HashSet<string> { "repo", "read:user" });

        Assert.Equal(TokenKind.Classic, setup.Kind);
        Assert.False(setup.ReadPrivateRepoActivity);
        Assert.Empty(setup.Warnings);
    }

    [Fact]
    public void A_classic_token_without_repo_is_warned_about()
    {
        var setup = TokenSetup.Evaluate("ghp_abc", new HashSet<string>());

        Assert.Contains(setup.Warnings, w => w.Contains("'repo' scope"));
    }

    [Fact]
    public void A_fine_grained_token_reads_each_private_repository()
    {
        var setup = TokenSetup.Evaluate("github_pat_abc", null);

        Assert.Equal(TokenKind.FineGrained, setup.Kind);
        Assert.True(setup.ReadPrivateRepoActivity);
        Assert.Empty(setup.Warnings);
    }

    [Fact]
    public void Another_kind_of_token_is_warned_about_and_treated_as_classic()
    {
        var setup = TokenSetup.Evaluate("gho_abc", new HashSet<string> { "repo" });

        Assert.Equal(TokenKind.Other, setup.Kind);
        Assert.False(setup.ReadPrivateRepoActivity);
        Assert.Single(setup.Warnings);
    }

    [Theory]
    [InlineData("push", "PushEvent", false)]
    [InlineData("force_push", "PushEvent", false)]
    [InlineData("branch_creation", "PushEvent", true)]
    [InlineData("pr_merge", "PullRequestEvent", false)]
    public void Repository_activity_becomes_private_timeline_events(string kind, string type, bool newBranch)
    {
        var before = newBranch ? new string('0', 40) : "aaa";
        var json = $$"""{"id":7,"before":"{{before}}","after":"bbb","ref":"refs/heads/main","timestamp":"2026-12-19T19:58:00Z","activity_type":"{{kind}}"}""";

        var e = GitHubEvent.FromRepoActivity("me/secret", JsonDocument.Parse(json).RootElement)!;

        Assert.Equal(type, e.Type);
        Assert.False(e.IsPublic);
        Assert.Equal("me/secret", e.RepoName);
        if (e.Push is { } push)
        {
            Assert.Equal(newBranch, push.CreatesBranch);
            Assert.Equal(-7, push.PushId);
            Assert.Equal("bbb", push.Head);
        }
        else
        {
            Assert.True(e.PullRequest!.IsMerge);
        }
    }

    [Fact]
    public void Other_repository_activity_is_dropped()
    {
        var json = """{"id":7,"before":"a","after":"b","ref":"refs/heads/x","timestamp":"2026-12-19T19:58:00Z","activity_type":"branch_deletion"}""";

        Assert.Null(GitHubEvent.FromRepoActivity("me/secret", JsonDocument.Parse(json).RootElement));
    }
}
