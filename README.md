# AnimeThemes (GraphQL) for Jellyfin

Plugin for [Jellyfin](https://jellyfin.org/) that fetches anime themes (OPs and EDs)
from [animethemes.moe](https://animethemes.moe). Both audio files and video files are supported.

This is a fork of [EusthEnoptEron/jellyfin-plugin-animethemes](https://github.com/EusthEnoptEron/jellyfin-plugin-animethemes)
that looks themes up through the [AnimeThemes GraphQL API](https://graphql.animethemes.moe/).
The JSON:API the original uses was retired on 2026-07-27 and now answers every request with
HTTP 503, so the original plugin no longer finds anything. Built for Jellyfin 12.

**An AniDB ID is used to find matching themes, so you'll need to install the AniDB plugin. All other series are ignored.**

## How to use

The plugin creates a new scheduled task that you can configure. By default, it will run every 6 hours.
Also make sure to enable theme music / videos in your display settings.

## How to install

### Plugin Manager

1. If the original AnimeThemes plugin is installed, uninstall it and restart Jellyfin first
   (both share the same assembly name). Your settings carry over.
2. Dashboard -> Plugins -> Repositories (Catalog -> gear icon) -> add:
   - Name: `AnimeThemes (GraphQL)`
   - URL: `https://raw.githubusercontent.com/Loneliyzzz/Jellyfin-AnimeThemesFixed/main/manifest.json`
3. Catalog -> AnimeThemes (GraphQL) -> Install, then restart Jellyfin.

### Manually

Download the zip from the [latest release](https://github.com/Loneliyzzz/Jellyfin-AnimeThemesFixed/releases)
and extract every DLL in it into a new folder under your Jellyfin `plugins/` directory
[as described here](https://jellyfin.org/docs/general/server/plugins/), then restart.

## Releasing a new version

GitHub -> Actions -> Release -> Run workflow with a version like `1.0.1.0`, or push a tag
such as `v1.0.1.0`. The workflow builds the plugin, publishes a GitHub release with the zip
(plugin + Polly), and adds the version with its MD5 checksum to `manifest.json`.

## Configuration

| Configuration                           | Description                                                                                               |
|-----------------------------------------|-----------------------------------------------------------------------------------------------------------|
| Degree of parallelism                   | How many items should be downloaded in parallel. Default is set to 1 to go easy on the servers.           |
| Ignore themes that overlap with episode | Some shows transition into their themes. Use this setting to filter those themes out.                     |
| Ignore themes with credits              | Whether to skip themes with credits in them. Useful for video downloads.                                  |
| Ignore OP themes                        | Use this to control whether OPs are considered.                                                           |
| Ignore ED themes                        | Use this to control whether EDs are considered.                                                           |
| Fetch type                              | Determines if you want all distinct themes, only the best match, or none at all.                          |
| Volume                                  | The desired volume, which will be baked in. For videos, 0 will result in the audio channel being removed. |

## Other notes

If you want the videos to cover the whole screen, try the following CSS:

```css
body:not(.hide-scroll) > .videoPlayerContainer > video {
    object-fit: cover;
}
```
