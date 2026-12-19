namespace GitHubDiscordPresence.GitHub;

public enum TokenKind
{
    /// <summary>A classic personal access token (ghp_...): its scopes come back in X-OAuth-Scopes.</summary>
    Classic,

    /// <summary>A fine-grained personal access token (github_pat_...).</summary>
    FineGrained,

    /// <summary>Anything else (an OAuth or app token): treated like a classic token.</summary>
    Other,
}

/// <summary>
/// How private activity is found with this token, and what is wrong with the token's setup.
/// <list type="bullet">
/// <item>A classic token with <c>repo</c>: the user's timeline includes private repositories' events.</item>
/// <item>A classic token without <c>repo</c>: public activity only (warned).</item>
/// <item>A fine-grained token: GitHub never puts private events in its timeline, whatever its permissions, so each of
/// the user's private repositories' activity is read instead (Metadata: read; Contents: read to count commits).</item>
/// </list>
/// </summary>
public sealed record TokenSetup(TokenKind Kind, bool ReadPrivateRepoActivity, IReadOnlyList<string> Warnings)
{
    public static TokenKind KindOf(string token) =>
        token.StartsWith("github_pat_", StringComparison.Ordinal) ? TokenKind.FineGrained
        : token.StartsWith("ghp_", StringComparison.Ordinal) ? TokenKind.Classic
        : TokenKind.Other;

    /// <param name="scopes">GitHub's X-OAuth-Scopes for the token, or null when it sent none (fine-grained).</param>
    public static TokenSetup Evaluate(string token, IReadOnlySet<string>? scopes)
    {
        var kind = KindOf(token);
        var warnings = new List<string>();
        if (kind == TokenKind.FineGrained)
            return new TokenSetup(kind, ReadPrivateRepoActivity: true, warnings);

        if (kind == TokenKind.Other)
            warnings.Add("GITHUB_TOKEN is neither a classic (ghp_) nor a fine-grained (github_pat_) personal access token; treating it as classic");
        if (scopes is not null && !scopes.Contains("repo"))
            warnings.Add("The classic token has no 'repo' scope, so only public activity shows. Add 'repo' to include private repositories (shown only as \"a private repo\"), or use a fine-grained token (see the README)");
        return new TokenSetup(kind, ReadPrivateRepoActivity: false, warnings);
    }
}
