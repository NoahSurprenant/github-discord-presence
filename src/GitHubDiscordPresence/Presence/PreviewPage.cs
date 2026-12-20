using System.Net;
using System.Text;
using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.GitHub;

namespace GitHubDiscordPresence.Presence;

/// <summary>
/// A page showing every card the presence can send, for review on pull requests (CI screenshots it). The data is made
/// up; the cards come from the real <see cref="PresenceComposer"/>, so their text, links and buttons are what the app
/// sends. The look is a mock of Discord's card, not Discord itself.
/// </summary>
public static class PreviewPage
{
    public const string Login = "octocat";
    public static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-19T20:00:00Z");

    private const string GitHubMark = "https://github.githubassets.com/images/modules/logos_page/GitHub-Mark.png";
    private const string OctocatAvatar = "https://avatars.githubusercontent.com/u/583231";
    private const string GitHubOrgAvatar = "https://avatars.githubusercontent.com/u/9919";

    /// <summary>One made-up day: pushes to two repositories and a merged pull request in an organization's.</summary>
    public static IReadOnlyList<(string Title, PresenceCard Card)> Cards(PresenceIcons? icons = null)
    {
        var composer = new PresenceComposer(Login, GitHubMark, icons);
        var cards = new List<(string, PresenceCard)>();
        var ciCards = new List<(string, PresenceCard)>();
        foreach (var isPublic in new[] { true, false })
        {
            var visibility = isPublic ? "public repo" : "private repo";
            var events = new List<GitHubEvent>
            {
                GitHubEvent.MergedPullRequest("github/docs", isPublic, GitHubOrgAvatar, 815, Now.AddMinutes(-5)),
                Push(1, "octocat/hello-world", isPublic, Now.AddMinutes(-12)),
                Push(2, "octocat/spoon-knife", true, Now.AddHours(-3)),
            };
            var commits = new Dictionary<long, IReadOnlyCollection<string>?>
            {
                [1] = ["a", "b", "c", "d", "e", "f"],
                [2] = ["g", "h"],
            };
            var summary = ActivitySummarizer.Summarize(events, commits, Now);
            var composed = composer.Compose(summary, Now, CiState.Passed);
            string[] kinds = ["Commits card", "Most active repo", "Merges card"];
            for (var i = 0; i < composed.Count; i++)
                cards.Add(($"{kinds[i]} · {visibility}", composed[i]));
            // The commits card's other CI results (a private push has no CI icon: its commit isn't kept)
            if (isPublic)
                ciCards.AddRange(new[] { CiState.Failed, CiState.Running }.Select(s =>
                    ($"Commits card · CI {s.ToString().ToLowerInvariant()}", composer.Compose(summary, Now, s)[0])));
        }
        cards.AddRange(ciCards);
        return cards;
    }

    private static GitHubEvent Push(long id, string repo, bool isPublic, DateTimeOffset at) =>
        new($"push-{id}", GitHubEvent.PushType, isPublic, repo, at, OctocatAvatar,
            new PushPayload(id, "refs/heads/main", "aaa", id == 1 ? "7fd1a60b01f91b314f59955a4e4d4e80d8edf11d" : "d0dd1f61b33d64e29d8bc1372a94ef6a2fee76a9"), null);

    /// <summary>The page; <paramref name="icons"/> points the small icons at a checkout (CI) instead of master.</summary>
    public static string Render(PresenceIcons? icons = null)
    {
        var cards = Cards(icons);
        var html = new StringBuilder();
        html.Append("""
            <!doctype html><meta charset="utf-8"><title>Presence preview</title><style>
            body{background:#0b0b10;color:#dbdee1;font-family:"gg sans","Noto Sans",Helvetica,Arial,sans-serif;margin:24px}
            h1{font-size:20px;margin:0 0 4px}p.sub{color:#949ba4;margin:0 0 20px;font-size:14px}
            .grid{display:grid;grid-template-columns:repeat(2,460px);gap:22px}
            figure{margin:0}figcaption{font-size:13px;color:#949ba4;margin-bottom:6px;font-weight:600}
            .card{background:#1e1f3a;border-radius:12px;padding:14px 16px;border:1px solid #2b2d4a}
            .head{font-size:14px;margin-bottom:10px;color:#f2f3f5}.row{display:flex;gap:16px;align-items:center}
            .pic{position:relative;flex:none}.big{width:80px;height:80px;border-radius:10px;background:#fff;object-fit:cover;flex:none}
            .small{position:absolute;right:-6px;bottom:-6px;width:28px;height:28px;border-radius:50%;border:3px solid #1e1f3a;background:#1e1f3a}
            .txt{font-size:14px;line-height:1.45}.name{font-weight:700;font-size:16px;color:#f2f3f5}
            .link{text-decoration:underline;text-decoration-color:#80848e}.timer{color:#3ba55c;font-weight:700;margin-top:2px}
            .btn{margin-top:10px;background:#4e5058;border-radius:6px;text-align:center;padding:7px;font-size:14px;font-weight:600;color:#fff}
            .notes{font-size:12px;color:#949ba4;margin:6px 0 0;padding-left:18px;word-break:break-all}
            .member{display:flex;gap:10px;align-items:center;background:#1e1f22;border-radius:8px;padding:8px 12px;width:440px;margin-bottom:22px}
            .member img{width:36px;height:36px;border-radius:50%}.member .n{font-weight:600;color:#f2f3f5}.member .a{font-size:12px;color:#949ba4}
            </style>
            <h1>Discord presence: every card (preview)</h1>
            <p class="sub">Made-up data through the app's real card code; the frame is a mock of Discord's. Buttons show only to
            other people. Underlined lines are links. The timer counts from the latest push or merge.</p>
            """);
        html.Append($"""<div class="member"><img src="{OctocatAvatar}"><div><div class="n">{Login}</div><div class="a">{E(cards[0].Card.Details)}</div></div></div>""");
        html.Append("""<div class="grid">""");
        foreach (var (title, card) in cards)
            html.Append(Card(title, card));
        html.Append("</div>");
        return html.ToString();
    }

    private static string Card(string title, PresenceCard c)
    {
        var elapsed = c.Since is { } since ? Now - since : TimeSpan.Zero;
        var timer = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
        var small = c.SmallImageUrl is null ? "" : $"<img class=\"small\" src=\"{E(c.SmallImageUrl)}\">";
        var buttons = string.Concat(c.Buttons.Select(b => $"""<div class="btn">{E(b.Label)}</div>"""));
        var notes = new List<string>
        {
            $"Line 1 \"{c.Details}\" → {c.DetailsUrl ?? "not a link"}",
            $"Line 2 \"{c.State}\" → {c.StateUrl ?? "not a link (private)"}",
        };
        notes.AddRange(c.Buttons.Select(b => $"\"{b.Label}\" button → {b.Url}"));
        notes.Add($"Picture hover: {c.LargeText}");
        if (c.SmallImageUrl is not null)
            notes.Add($"Small icon hover: {c.SmallText}");
        return $"""
            <figure><figcaption>{E(title)}</figcaption><div class="card"><div class="head">Playing</div><div class="row">
            <div class="pic"><img class="big" src="{E(c.LargeImageUrl ?? GitHubMark)}">{small}</div>
            <div class="txt"><div class="name">Git</div><div class="{(c.DetailsUrl is null ? "" : "link")}">{E(c.Details)}</div>
            <div class="{(c.StateUrl is null ? "" : "link")}">{E(c.State)}</div><div class="timer">🎮 {timer}</div></div></div>
            {buttons}</div><ul class="notes">{string.Concat(notes.Select(n => $"<li>{E(n)}</li>"))}</ul></figure>
            """;
    }

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
}
