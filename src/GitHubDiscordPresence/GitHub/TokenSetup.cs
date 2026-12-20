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
/// The token's kind and what is wrong with its setup. Either kind works the same way (repositories' activity and
/// search); what differs is what it can see:
/// <list type="bullet">
/// <item>A classic token with <c>repo</c>: every repository the user can push to, private and organizations' too.</item>
/// <item>A classic token without <c>repo</c>: public repositories only (warned).</item>
/// <item>A fine-grained token: its one owner's repositories it was given (Metadata: read; Contents: read for their activity and
/// commits); others only where public.</item>
/// </list>
/// </summary>
public sealed record TokenSetup(TokenKind Kind, IReadOnlyList<string> Warnings)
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
        if (kind == TokenKind.Other)
            warnings.Add("GITHUB_TOKEN is neither a classic (ghp_) nor a fine-grained (github_pat_) personal access token; treating it as classic");
        if (kind != TokenKind.FineGrained && scopes is not null && !scopes.Contains("repo"))
            warnings.Add("The classic token has no 'repo' scope, so only public activity shows. Add 'repo' to include private repositories (shown only as \"a private repo\"), or use a fine-grained token (see the README)");
        return new TokenSetup(kind, warnings);
    }
}
