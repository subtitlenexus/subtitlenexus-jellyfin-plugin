# Subtitle Nexus — Jellyfin plugin

Generate AI subtitles for your Jellyfin library via
[Subtitle Nexus](https://subtitlenexus.com).

The plugin scans for videos missing a sidecar SRT in your configured
language, extracts audio with ffmpeg, uploads it to Nexus, polls for
completion, and writes `{video}.{lang}.srt` next to the source file.
Jellyfin auto-detects sidecar SRTs and exposes them in the player's
subtitle picker.

> **NOTE: Under construction — not guaranteed to work.** v0.1.0 code is
> complete but has not been compiled or installed on a real Jellyfin
> server yet. See the [TODO](#todo) section below for the punch list.

## TODO

### Before first install

- [ ] `dotnet build -c Release` against Jellyfin 10.10.6 — surface any
      missing `using` statements or API-shape mismatches.
- [ ] Drop the resulting `SubtitleNexus.dll` into `/config/plugins/SubtitleNexus_0.1.0.0/`
      on a real Jellyfin server, restart, confirm the plugin appears in
      **Dashboard → Plugins → My Plugins**.
- [ ] Confirm the admin settings page (`Configuration/configPage.html`)
      renders, saves, and reloads values correctly.
- [ ] Run the **Validate** endpoint (`POST /SubtitleNexus/Validate`) and
      confirm it returns user info from Nexus.

### Before first generation job

- [ ] End-to-end test: pick one short video missing a sidecar SRT, hit
      `POST /SubtitleNexus/Generate?itemId=<guid>`, watch the worker.log
      and Jellyfin logs.
- [ ] Verify `BaseItem.RefreshMetadata(ValidationOnly)` actually causes
      Jellyfin to pick up the new sidecar SRT and expose it in the
      player's subtitle picker. If not, switch to
      `MetadataRefreshMode.FullRefresh` or trigger a library scan.
- [ ] Verify streaming partial SRTs land on disk and the partial-SRT
      refresh trigger works (player should see captions before the job
      completes).
- [ ] Verify `MediaType.Video` resolves — may need `using MediaBrowser.Model.Entities;`
      instead of the assumed namespace.
- [ ] Verify `Process.StandardError.ReadToEndAsync(CancellationToken)`
      overload is available on the targeted .NET 8 SDK; fall back to the
      no-arg overload if not.
- [ ] Run the scheduled task against a small library and confirm bounded
      parallelism (`MaxParallelJobs`) works as expected.

### Before publishing

- [ ] Replace the placeholder GUID `b3e1a7c4-6f5d-4e2c-9a8b-1d2e3f4a5b6c`
      if you intend to register with a plugin catalog that issues GUIDs.
- [ ] Generate `manifest.json` and a SHA-256 of the release zip for
      hosting on a Jellyfin plugin repository.
- [ ] Add a CI workflow (GitHub Actions) to build the DLL on push and
      attach it to releases.
- [ ] Add a `LICENSE` file at the repo root (currently only referenced
      in this README as GPL-3.0-or-later).
- [ ] Replace the implicit version `0.1.0.0` with a real semver and
      keep it synced across `Plugin.cs`, `build.yaml`, `SubtitleNexus.csproj`,
      and the install folder name.

### Deferred (post-v1)

- [ ] In-page "Generate Subtitles" button on the Jellyfin web UI item
      page. Jellyfin's frontend doesn't currently expose a clean plugin
      hook for per-item buttons — track upstream changes and revisit.
- [ ] Webhook integration: fire on `Library.MediaAdded` to auto-generate
      subs for new items without manual triggering.

## Requirements

- Jellyfin **10.10.x** (the plugin's `targetAbi` is `10.10.0.0`)
- `ffmpeg` available either bundled by Jellyfin (jellyfin-ffmpeg) or on
  `PATH` — or supply an absolute path in the plugin settings
- A Subtitle Nexus API key from <https://subtitlenexus.com/account>

## Install

### Manual install

1. Build the plugin:

   ```sh
   dotnet publish SubtitleNexus.csproj -c Release -o ./out
   ```

2. Copy `out/SubtitleNexus.dll` into a new folder under your Jellyfin
   data plugins directory:

   ```
   /config/plugins/SubtitleNexus_0.1.0.0/SubtitleNexus.dll
   ```

   (The path varies by install method: `/var/lib/jellyfin/plugins/...`
   for systemd, `/config/plugins/...` for the official Docker image.)

3. Restart Jellyfin.

### Plugin repository (optional)

If you maintain a Jellyfin plugin repository, point its `manifest.json`
at the artifacts produced by `dotnet publish` plus a SHA-256 checksum.
See [the Jellyfin plugin docs](https://jellyfin.org/docs/general/server/plugins/)
for the manifest format.

## Configure

1. Open **Dashboard → Plugins → My Plugins → Subtitle Nexus** and set:
   - **API Key** — from <https://subtitlenexus.com/account>
   - Optional: **API Domain**, **Model Version**, **Subtitle Language**,
     **Audio Language**, **Visibility**, cache flags
2. Click **Save**.
3. (Optional) Validate connectivity:

   ```sh
   curl -X POST "http://<jellyfin-host>:8096/SubtitleNexus/Validate" \
        -H "Authorization: MediaBrowser Token=<your-api-token>"
   ```

## Use

### Scheduled task (recommended)

**Dashboard → Scheduled Tasks → Generate Missing Subtitles (Subtitle Nexus)**

Click **Run** to scan the library and process every Movie / Episode
that's missing a sidecar SRT in your configured language. The task
runs jobs with bounded parallelism (configurable via the
**Max Parallel Jobs** setting).

Default schedule: manual only. Add a trigger (e.g. daily at 04:00) on
the task page if you want it to run automatically.

### Per-item via API

```sh
curl -X POST "http://<jellyfin-host>:8096/SubtitleNexus/Generate?itemId=<guid>" \
     -H "Authorization: MediaBrowser Token=<your-api-token>"
```

The `itemId` is the Jellyfin GUID of a Movie or Episode (visible in the
item URL or via the `/Items` API).

The endpoint blocks until the job finishes (cache hit returns in
seconds; full transcription typically a few minutes). For long jobs
prefer the scheduled task.

> **Future enhancement:** A "Generate Subtitles" button injected into
> the Jellyfin web UI item page. v1 ships with the API only.

## How it works

1. Hash the file — both [OpenSubtitles 64-bit hash](https://trac.opensubtitles.org/projects/opensubtitles/wiki/HashSourceCodes)
   (`file_hash`) and a SHA-256 over head+tail+size (`file_hash_sha256`).
2. Ask Nexus whether anyone has already generated subtitles for this
   file in your target language — if so, download immediately.
3. Otherwise: extract audio (mono, 16 kHz, libmp3lame 64 kbps) with
   ffmpeg, upload to a presigned S3 URL, submit a transcription
   request, poll for status.
4. As Nexus produces partial SRT output, it's streamed to disk and
   Jellyfin's metadata refresh is triggered so the caption registers
   without a full library scan.
5. When complete, the final SRT is downloaded and the item is refreshed
   once more.

## Output

Subtitles land next to the source video as `{filename}.{language}.srt`
(e.g. `My.Movie.2024.en.srt`). Jellyfin auto-detects sidecar SRTs on
the next metadata refresh — which the plugin triggers automatically
for each affected item.

## Settings reference

| Setting | Default | Notes |
| --- | --- | --- |
| API Key | *(empty)* | Required. From subtitlenexus.com/account. |
| API Domain | `api.subtitlenexus.com` | Override only for testing. |
| Model Version | `lulu-2605` | Nexus model slug. |
| Subtitle Language | `en` | Output language code. |
| Audio Language | `ja` | Source audio language code. |
| Visibility | `PUBLIC` | `PUBLIC` shares with the Nexus community; `UNLISTED` keeps results private. |
| Ignore Community Subs | off | If on, only reuse subs you've uploaded. |
| Disable Cache Search | off | If on, always submit a new request. |
| Auto-Purchase Over Daily Limit | off | Spend tokens automatically when the daily free quota is hit. |
| ffmpeg Path | *(auto)* | Blank uses Jellyfin's bundled ffmpeg, then falls back to `ffmpeg` on PATH. |
| Max Parallel Jobs | 1 | Number of concurrent items processed in the scan task. |

## Troubleshooting

- **"API key not set" in logs** — Save the key in the plugin
  configuration page; the task reads it lazily on every run.
- **`ffmpeg failed`** — Check the configured ffmpeg path. On Docker
  installs, Jellyfin's bundled `jellyfin-ffmpeg` is at
  `/usr/lib/jellyfin-ffmpeg/ffmpeg`.
- **Sidecar SRT exists but no captions in player** — The plugin
  triggers `RefreshMetadata` on each affected item; if the caption
  still doesn't appear, run **Dashboard → Libraries → Scan All Libraries**.
- **403 from /SubtitleNexus/Generate** — The endpoint requires admin
  credentials (`Policies.RequiresElevation`). Use an API key from an
  admin user.
- **Polling exceeded N seconds** — A single job's ceiling is 45 minutes.
  Long files may need to be re-queued; tokens are not consumed for
  unfinished work.

## License

GPL-3.0-or-later — required because the plugin links against
Jellyfin's GPLv3 NuGet packages.
