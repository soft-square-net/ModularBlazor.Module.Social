using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Http;

/// <summary>
/// A published tournament as readers get it: <c>GET /api/tournament/public/tournaments/{id}?lang=</c> (anonymous in Tournament,
/// so only a published tournament answers). The page is finished HTML; the team names are read from its <c>teams</c> section
/// (<c>&lt;li data-team="1"&gt;&lt;bdi&gt;name&lt;/bdi&gt;&lt;/li&gt;</c>). A transient failure throws <see cref="StoryUnavailableException"/>
/// (the event is delivered again); a 404 or 400 is a plain "not there" (null).
/// </summary>
public sealed partial class TournamentPublicSource(SocialGateway gateway, ILogger<TournamentPublicSource> log) : IPublishedTournamentSource
{
    private sealed record Wire(int Id, string? Name, Dictionary<string, string>? Sections);

    public async Task<PublishedTournament?> GetAsync(int tournamentId, string culture, CancellationToken ct)
    {
        if (tournamentId <= 0 || string.IsNullOrWhiteSpace(culture)) return null;
        var path = $"api/tournament/public/tournaments/{tournamentId}?lang={Uri.EscapeDataString(culture)}";
        try
        {
            using var response = await gateway.Client().GetAsync(path, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.Gone or HttpStatusCode.Forbidden) return null;
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("Tournament answered {Status} for tournament {Tournament}", (int)response.StatusCode, tournamentId);
                throw new StoryUnavailableException("Tournament did not answer, so the match could not be read. Try again.");
            }
            var wire = await response.Content.ReadFromJsonAsync<Wire>(new JsonSerializerOptions(JsonSerializerDefaults.Web), ct);
            if (wire?.Name is not { Length: > 0 } name) return null;
            string? teams = null;
            wire.Sections?.TryGetValue("teams", out teams);
            return new PublishedTournament(wire.Id, name, Teams(teams ?? ""));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or NotSupportedException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("Tournament could not be read for tournament {Tournament}: {Kind}", tournamentId, e.GetType().Name);
            throw new StoryUnavailableException("Tournament could not be reached, so the match could not be read. Try again.");
        }
    }

    /// <summary>The team names of the page's <c>teams</c> section, by team id.</summary>
    public static IReadOnlyDictionary<int, string> Teams(string html)
    {
        var teams = new Dictionary<int, string>();
        foreach (Match m in TeamItem().Matches(html))
            if (int.TryParse(m.Groups[1].Value, out var id) && WebUtility.HtmlDecode(m.Groups[2].Value).Trim() is { Length: > 0 } name)
                teams[id] = name;
        return teams;
    }

    [GeneratedRegex("<li\\b[^>]*\\bdata-team=\"(\\d+)\"[^>]*>\\s*<bdi>(.*?)</bdi>", RegexOptions.Singleline)]
    private static partial Regex TeamItem();
}
