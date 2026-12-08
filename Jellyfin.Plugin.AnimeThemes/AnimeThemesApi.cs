using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.AnimeThemes.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeThemes;

/// <summary>
/// Represents the AnimeThemes API.
///
/// AnimeThemes deprecated its JSON:API on 2026-07-27 and api.animethemes.moe now answers
/// 503 to every request, so lookups go through the GraphQL API instead. The shape of the
/// data is mapped back onto the same models, so nothing downstream had to change.
/// </summary>
public sealed class AnimeThemesApi : IDisposable
{
    private const string GraphQlEndpoint = "https://graphql.animethemes.moe/";

    /// <summary>
    /// How many anime to ask about in a single HTTP request. Each one is a separate
    /// aliased field, so this keeps one query from growing unreasonably large.
    /// </summary>
    private const int BatchSize = 20;

    /// <summary>
    /// Selection set for one anime. Depth stays well inside the API's limit of 13.
    /// "videos" is a connection type, hence the "nodes" hop; "animethemes" and
    /// "animethemeentries" are plain lists.
    /// </summary>
    private const string AnimeFragment = """
        fragment AnimeFields on Anime {
          id
          slug
          year
          title { romaji english }
          animethemes {
            id
            type
            sequence
            slug
            animethemeentries {
              id
              version
              episodes
              nsfw
              spoiler
              videos {
                nodes {
                  id
                  basename
                  filename
                  source
                  overlap
                  link
                  nc
                  audio { id path filename mimetype link }
                }
              }
            }
          }
        }
        """;

    private readonly HttpClient _client;
    private readonly ILogger<AnimeThemesDownloader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeThemesApi"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    /// <param name="clientFactory">Client factory.</param>
    public AnimeThemesApi(IHttpClientFactory clientFactory, ILogger<AnimeThemesDownloader> logger)
    {
        _logger = logger;
        _client = clientFactory.CreateClient("AnimeThemes");
    }

    /// <summary>
    /// Finds anime with all their themes by their AniDB Ids.
    /// </summary>
    /// <param name="ids">IDs on AniDB.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A dictionary with an entry for each passed <paramref name="ids"/>.</returns>
    public async ValueTask<Dictionary<int, Anime[]>> FindByAniDbId(IEnumerable<int> ids, CancellationToken cancellationToken = default)
    {
        var idList = ids.Distinct().ToArray();

        _logger.LogInformation("Looking up {Count} shows in the AnimeThemes db...", idList.Length);

        if (idList.Length > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(ids));
        }

        var results = idList.ToDictionary(id => id, _ => Array.Empty<Anime>());

        for (var offset = 0; offset < idList.Length; offset += BatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batch = idList.Skip(offset).Take(BatchSize).ToArray();
            foreach (var (id, anime) in await QueryBatch(batch, cancellationToken).ConfigureAwait(false))
            {
                results[id] = anime;
            }
        }

        var found = results.Count(it => it.Value.Length > 0);
        _logger.LogInformation("Of a total of {TotalCount} shows, we were able to find entries for {FinalCount} shows", idList.Length, found);

        return results;
    }

    /// <summary>
    /// Runs one GraphQL request covering <paramref name="batch"/>.
    ///
    /// Every id gets its own aliased field, so each result arrives already labelled with
    /// the AniDB id it belongs to and there is no need to fetch the resources back.
    /// </summary>
    /// <param name="batch">AniDB ids for this request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Anime per requested id.</returns>
    private async ValueTask<Dictionary<int, Anime[]>> QueryBatch(int[] batch, CancellationToken cancellationToken)
    {
        var query = new StringBuilder();
        query.Append("query AnimeThemesLookup {\n");

        for (var i = 0; i < batch.Length; i++)
        {
            query.Append(CultureInfo.InvariantCulture, $"  a{i}: findAnimeByExternalSite(site: ANIDB, id: [{batch[i]}]) {{ ...AnimeFields }}\n");
        }

        query.Append("}\n\n").Append(AnimeFragment);

        var payload = JsonSerializer.Serialize(new { query = query.ToString() });

        using var request = new HttpRequestMessage(HttpMethod.Post, GraphQlEndpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        _logger.LogDebug("Querying AnimeThemes GraphQL for {Count} ids", batch.Length);

        var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var contentDisposal = content.ConfigureAwait(false);

        using var document = await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (document.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            _logger.LogWarning("AnimeThemes GraphQL reported errors: {Errors}", errors.ToString());
        }

        var results = new Dictionary<int, Anime[]>();

        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            _logger.LogWarning("AnimeThemes GraphQL returned no data for this batch.");
            return results;
        }

        for (var i = 0; i < batch.Length; i++)
        {
            if (!data.TryGetProperty($"a{i}", out var entry) || entry.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var anime = entry.EnumerateArray()
                .Where(it => it.ValueKind == JsonValueKind.Object)
                .Select(it => MapAnime(it, batch[i]))
                .ToArray();

            if (anime.Length > 0)
            {
                results[batch[i]] = anime;
            }
        }

        return results;
    }

    private static Anime MapAnime(JsonElement element, int aniDbId)
    {
        var title = element.TryGetProperty("title", out var titleElement) && titleElement.ValueKind == JsonValueKind.Object
            ? String(titleElement, "english") ?? String(titleElement, "romaji")
            : null;

        // The resources were not requested: the alias already told us the AniDB id, and
        // rebuilding the entry here keeps Anime.AniDbId working for anything that reads it.
        var resources = new Collection<Resource> { new(0, aniDbId, Sites.ANIDB) };

        var themes = new Collection<AnimeTheme>();
        if (element.TryGetProperty("animethemes", out var themeList) && themeList.ValueKind == JsonValueKind.Array)
        {
            foreach (var theme in themeList.EnumerateArray())
            {
                var mapped = MapTheme(theme);
                if (mapped is not null)
                {
                    themes.Add(mapped);
                }
            }
        }

        return new Anime(
            Int(element, "id") ?? 0,
            title ?? String(element, "slug") ?? "Unknown",
            String(element, "slug") ?? string.Empty,
            Int(element, "year"),
            resources,
            themes);
    }

    private static AnimeTheme? MapTheme(JsonElement element)
    {
        // The API also serves "IN" (insert songs), which this plugin has never handled.
        // Skipping them keeps behaviour the same rather than letting them through untyped.
        var type = String(element, "type") switch
        {
            "OP" => ThemeType.OP,
            "ED" => ThemeType.ED,
            _ => (ThemeType?)null
        };

        if (type is null)
        {
            return null;
        }

        var entries = new Collection<AnimeThemeEntry>();
        if (element.TryGetProperty("animethemeentries", out var entryList) && entryList.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in entryList.EnumerateArray())
            {
                entries.Add(MapEntry(entry));
            }
        }

        return new AnimeTheme(
            Int(element, "id") ?? 0,
            type,
            Int(element, "sequence"),
            null,   // "group" is an object now, and nothing in this plugin reads it
            String(element, "slug"),
            entries);
    }

    private static AnimeThemeEntry MapEntry(JsonElement element)
    {
        var videos = new Collection<Video>();

        // "videos" is a connection: the list lives under "nodes".
        if (element.TryGetProperty("videos", out var connection) &&
            connection.ValueKind == JsonValueKind.Object &&
            connection.TryGetProperty("nodes", out var nodes) &&
            nodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var video in nodes.EnumerateArray())
            {
                var mapped = MapVideo(video);
                if (mapped is not null)
                {
                    videos.Add(mapped);
                }
            }
        }

        return new AnimeThemeEntry(
            Int(element, "id") ?? 0,
            Int(element, "version"),
            String(element, "episodes"),
            Bool(element, "nsfw"),
            Bool(element, "spoiler"),
            videos);
    }

    private static Video? MapVideo(JsonElement element)
    {
        var link = String(element, "link");
        if (string.IsNullOrEmpty(link))
        {
            return null;
        }

        // The schema marks audio as non-null, but an empty stand-in is safer than a
        // null reference reaching the downloader if that ever changes.
        var audio = new Audio(0, string.Empty, string.Empty, "audio/ogg", string.Empty);
        if (element.TryGetProperty("audio", out var audioElement) && audioElement.ValueKind == JsonValueKind.Object)
        {
            audio = new Audio(
                Int(audioElement, "id") ?? 0,
                String(audioElement, "path") ?? string.Empty,
                String(audioElement, "filename") ?? string.Empty,
                String(audioElement, "mimetype") ?? "audio/ogg",
                String(audioElement, "link") ?? string.Empty);
        }

        // The video source names match the enum; overlap does not (NONE/TRANS/OVER).
        VideoSource? source = Enum.TryParse<VideoSource>(String(element, "source"), true, out var parsedSource)
            ? parsedSource
            : null;

        var overlap = String(element, "overlap")?.ToUpperInvariant() switch
        {
            "TRANS" => OverlapType.Transition,
            "OVER" => OverlapType.Over,
            _ => OverlapType.None
        };

        return new Video(
            Int(element, "id") ?? 0,
            String(element, "basename") ?? string.Empty,
            String(element, "filename") ?? string.Empty,
            source,
            overlap,
            link,
            Bool(element, "nc"),
            audio);
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Disposes of the client.
    /// </summary>
    /// <param name="disposing">Whether the object is currently being disposed.</param>
    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            _client.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
    }
}
