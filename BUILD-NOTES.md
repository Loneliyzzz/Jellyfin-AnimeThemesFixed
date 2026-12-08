# Build notes

## Why this fork exists
The AnimeThemes JSON:API (api.animethemes.moe) was deprecated on 2026-07-27 and now answers
503 to every request, so theme downloads failed with:

    HttpRequestException: Response status code does not indicate success: 503

This fork queries the GraphQL API at https://graphql.animethemes.moe/ instead:
- `AnimeThemesApi.cs` - rewritten to query GraphQL and map the response onto the existing models.
- `PluginServiceRegistrator.cs` - base address updated.

The downloader, filters, tasks and models are unchanged.

## Jellyfin 12 / .NET 10
- Targets net10.0 and Jellyfin.Controller / Jellyfin.Model 12.0.0 (targetAbi 12.0.0.0).
- `System.Linq.Async` was removed: .NET 10 has the same async LINQ operators built in
  (System.Linq.AsyncEnumerable), and having both makes the calls ambiguous.
- Polly is at 8.7.0, the version Jellyfin 12 itself ships.
- Own plugin GUID (1a9afdbf-9dd7-446c-ad65-128e43c65b3f) and name, so it doesn't collide with
  the original plugin's versions in the catalog. The assembly name is unchanged, so the
  settings file (Jellyfin.Plugin.AnimeThemes.xml) carries over.

## Build

    dotnet publish Jellyfin.Plugin.AnimeThemes/Jellyfin.Plugin.AnimeThemes.csproj -c Release -o out

Install `Jellyfin.Plugin.AnimeThemes.dll` together with `Polly.dll` and `Polly.Core.dll`.
Jellyfin's own assemblies are excluded from the publish output (see the csproj).

## Verifying

Run the theme scheduled task and watch the log for:

    Of a total of N shows, we were able to find entries for M shows

If M is 0, look for a line starting "AnimeThemes GraphQL reported errors:" - it carries
the API's own message.

## Notes
- Insert songs (theme type `IN`) are skipped, matching the plugin's OP/ED-only enum.
- Overlap values are mapped from the API's NONE/TRANS/OVER to the plugin's
  None/Transition/Over, so the "ignore overlapping" setting keeps working.
- Lookups are batched 20 ids per request against a 90 request/minute limit.
