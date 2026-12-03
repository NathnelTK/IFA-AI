# Private lesson video and offline captions

In an editable lesson, use **Upload a lesson resource** to select an MP4 or WebM. The upload goes directly into private quarantine; only a clean, integrity-checked asset can be saved. Video, transcript and caption fields stay out of an empty lesson. **Add a media link** is an alternative for an existing linked video; the transcription worker never fetches links or YouTube videos.

Save the module with the video attached. You can leave it as video only, enter your own transcript, import a UTF-8 `.txt` file, or attach your own `.vtt` track. Uploading or saving a video does **not** start transcription. Videos supplied to the materials workflow remain references, not transcript evidence.

To request a suggestion, open **Local transcription options**, then **Generate with offline Whisper**. You may leave and reopen the panel. Review the text, detected language and actual cue times. **Accept transcript** and **Accept timed captions** are independent, changing only the draft; replacing existing content requires confirmation. Set the language as appropriate and **Save Module Changes**. Learners see saved, published content, not worker previews. No paid API, model download at runtime or external transcription service is used.

## Enable uploads

1. Use the existing verified educator workspace, signed BFF/session configuration and migrated PostgreSQL database. Enable `Features__OpaqueSessions=true`, `Features__Workspaces=true`, `Features__UnifiedAuthoring=true` and `Features__AssetUploads=true` on both API and worker. Enable `Features__ImmutableReleases=true` on both to use pinned releases. Never set upload flags without the storage and scanner below.
2. Configure `R2_SERVICE_URL`, `R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY`, `R2_BUCKET` for the existing path-style S3-compatible adapter on API and worker. A self-hosted private object store accepting signing region `auto` works without a cloud account. Use a storage endpoint reachable by the browser **and** both services; prefer HTTPS and restrict bucket credentials to this deployment. Do not give the bucket or its `quarantine/`, `private/` or `derived/` prefixes public read/list access. Browser uploads/reads use expiring, object-specific signatures, not bucket credentials. Set bucket CORS for the exact app origin, `PUT`, `GET`, `HEAD`, required signed headers (including `Content-Type`) and expose `ETag` for multipart. Allow ranged GETs for video playback. Set lifecycle expiry for abandoned quarantine uploads and incomplete multipart uploads, not for objects retained by course releases.
3. Run private ClamAV (`CLAMAV_HOST`, `CLAMAV_PORT`, normally `3310`) with current signatures. Configure `StreamMaxLength`, `MaxFileSize` and `MaxScanSize` consistently with your permitted upload size; fail closed on scan limits (e.g. `AlertExceedsMax yes`). For isolated installations provision signatures offline. Set `ObjectStorage__MaxUploadBytes` lower on the API if the scanner or deployment cannot safely handle the maximum. Do not publish ClamAV on an internet-facing interface.
4. Run the normal `IFA.Worker` with `Workers__Assets__Enabled=true` and the same database/store as the API. The existing startup commands are `dotnet run --project src/IFA.Worker -- migrate` for a planned schema upgrade, then `dotnet run --project src/IFA.Worker` for the long-running workers. Do not start another worker just to transcribe a lesson. SQLite does not host the durable polling loop. No new video-specific migration is required.

For a self-hosted store, account for the frontend's build-time CSP (`client/svelte.config.js`): its default `connect-src` allows the app origin and Cloudflare R2, **not** arbitrary storage hosts. One no-account arrangement is `R2_SERVICE_URL=https://app.example.test` with the reverse proxy routing only `/<your-private-bucket>/...` to the private S3-compatible service. Preserve the original host, path and query for signature verification; require signed requests at the bucket, do not expose the storage console, and route normal app/API paths to the BFF. Make this same origin resolvable by API and worker. Alternatively allow only your specific trusted HTTPS storage origin in the deployed frontend's `connect-src`; do not use a wildcard or disable CSP. The media policy also requires HTTPS for cross-origin playback.

## Enable Whisper

Provision trusted, version-pinned **FFmpeg**, **whisper.cpp `whisper-cli`** (supports JSON segment output `-oj` and CPU mode `-ng`), and a compatible local GGML Whisper model, for example a multilingual `ggml-base.bin`. Install or mount the executable binaries and model read-only for the worker account. The packaged Alpine container needs compatible static or musl binaries, not arbitrary host executables. Resolve native libraries at installation time; subprocesses do not inherit application secrets, proxy settings or a custom library search environment. Never accept tool paths or flags from educators.

Example Compose override, assuming `./operator/whisper/` already contains the compatible binaries and model; all other application/asset settings above still apply:

```yaml
services:
  api:
    environment:
      LocalWhisper__Enabled: "true"
  worker:
    environment:
      Workers__Assets__Enabled: "true"
      Workers__Assets__MaxInFlight: "1"
      LocalWhisper__Enabled: "true"
      LocalWhisper__FfmpegPath: /opt/offline/ffmpeg
      LocalWhisper__WhisperPath: /opt/offline/whisper-cli
      LocalWhisper__ModelPath: /opt/offline/ggml-base.bin
      LocalWhisper__TimeoutSeconds: "600"
    volumes:
      - ./operator/whisper:/opt/offline:ro
```

For a native worker use the same environment keys with fully qualified **local** file paths. Only `LocalWhisper__Enabled` is needed by the API. Leave it unset/false to disable generation without disabling uploads or educators' own captions. Run the worker unprivileged, with a private temporary volume, OS/container CPU, memory and disk limits, and no public network access for the caption tools. The asset worker still needs its private database, object store and scanner. Allow roughly 315 MiB of temporary disk per active transcription plus the read-only model; model/runtime memory is additional. On forced host termination, remove abandoned `ifa-whisper-*` directories from the dedicated worker temp volume when that worker is stopped.

## Limits and diagnosis

| Boundary | Behavior |
| --- | --- |
| Upload | MP4 (`ftyp`) or WebM, at most 250 MiB or the installation's lower upload limit. Own WebVTT: 1 MiB. Files over 50 MiB use the existing 10 MiB multipart upload. |
| Processing | First audio track only; at most 30 minutes of decoded mono 16 kHz PCM. No partial result is silently accepted for longer audio. Whisper runs on CPU with two threads. |
| Time and load | One job per selected asset, at most four queued/running transcriptions per workspace, bounded by the existing asset worker concurrency. Time budget includes reading the clean object, decoding, Whisper and storing the result; default 600 seconds, clamped to 5-900. Timeout/cancellation terminates the native process tree. |
| Output | Up to 4,096 real timestamped segments, 100,000 transcript characters and 1 MiB of WebVTT; empty, invalid or oversized output fails rather than inventing captions. A fresh release pins the saved video, caption URL and lesson text. |

An upload stuck in quarantine means the scanner/asset worker, storage connectivity, signatures or scan limits need attention. A queued transcription needs the asset worker against the **same database**. A disabled feature returns an explicit configuration message. Missing binaries/model, execute permissions, invalid audio, exhausted output limits and timeouts produce a failed preview with a reason. Fix the cause and explicitly retry; the clean video and any educator text/captions remain unchanged. Without a compatible local installation, use your own transcript/WebVTT. Native tools/models are not bundled with this repository.
