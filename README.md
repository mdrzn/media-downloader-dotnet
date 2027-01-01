# Media Downloader for .NET <a href="https://github.com/mdrzn/media-downloader-dotnet/releases"><img align="right" height="20" src="https://img.shields.io/github/downloads/mdrzn/media-downloader-dotnet/total?label=downloads&amp;color=2ea44f" alt="Release downloads"></a>

This repository keeps the Windows Forms edition and its 1.x releases. The [Blood edition](https://github.com/mdrzn/media-downloader) uses its own settings and queue.

A small Windows tray app that downloads video and audio from YouTube, Twitch, Kick, SoundCloud and [hundreds of other sites](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md), follows streamers to grab their new VODs automatically, and generates subtitles locally with Whisper or Cohere Transcribe 2.

![Platform](https://img.shields.io/badge/platform-Windows_10%2F11-blue.svg)
![License](https://img.shields.io/badge/license-GPL--3.0--or--later-blue.svg)
![Version](https://img.shields.io/badge/version-1.3.1-orange.svg)

<table>
<tr>
<td valign="top"><img src="docs/menu.png" width="400" alt="Tray menu"></td>
<td valign="top"><img src="docs/settings.png" width="400" alt="Settings: followed channels"></td>
</tr>
</table>

## ✨ Features

- 📋 **Copy a link, get the file** — copy a YouTube, Twitch, Kick, SoundCloud (and more) link or a direct link to a media file, and a notification offers to download it. Or press <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>D</kbd>: video or audio only, with or without subtitles.
- 📺 **Follow streamers** — add Twitch and Kick channels and their new VODs are downloaded automatically once the stream has ended (never a half-finished recording), video or audio only, per channel.
- 💬 **Subtitles** — Choose Whisper or [Cohere Transcribe 2](https://huggingface.co/CohereLabs/cohere-transcribe-2.0). You can use Cohere for English Twitch VODs and keep Whisper’s language detection for everything else. The app writes a Jellyfin-compatible SRT and can embed a subtitle track without re-encoding the video.
- 📑 **Chapters by topic** — choose Claude Code, Codex, OpenRouter or an OpenAI-compatible chat completions endpoint. Select a model in Settings → Chapters. Enable chapters per channel or for manual Twitch and Kick downloads.
- 🎞️ **Ready for Jellyfin / Plex** — Twitch and Kick go to `<folder>\<streamer>\<date> - <title>.mp4`, subtitles as `<name>.en.srt`; everything else goes to a second folder. Video is always mp4 (plays everywhere, nothing re-encoded). Both folders and the file names are configurable.
- ⚡ **Fast even on slow disks** — files are downloaded and processed in a working folder on a fast SSD, then moved to their final folder (an external or network drive, say) in a single copy.
- 🧾 **Queue in the menu** — progress, speed and time left for every job; click one to cancel it. Recent files: click to show them in Explorer. The queue survives a restart.
- 🛠️ **Zero setup** — yt-dlp and ffmpeg are downloaded the first time (about 200 MB) and yt-dlp updates itself daily, since sites change often. The app downloads the selected speech model on first use.
- 📦 **One file** — a single `.exe` with .NET included; no Python, no console windows. English and Italian.

<img src="docs/states.png" width="600" alt="Tray icon: blue = ready, orange = downloading, purple = transcribing, gray = paused, red = last job failed">

## 🚀 Install

1. Download `MediaDownloader.exe` from the [latest release](https://github.com/mdrzn/media-downloader-dotnet/releases/latest).
2. Put it somewhere permanent, e.g. `%LOCALAPPDATA%\Programs\MediaDownloader\`, and run it. SmartScreen may warn about an unknown publisher (the app isn't code-signed): **More info → Run anyway**.
3. Open **Settings…** from the tray icon and choose your folders.

**Build it yourself** — needs the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone https://github.com/mdrzn/media-downloader-dotnet.git
cd media-downloader-dotnet
powershell -ExecutionPolicy Bypass -File app\build.ps1   # -> dist\MediaDownloader.exe
```

## 📸 Usage

<img src="docs/download.png" width="420" alt="Download dialog">

| To… | Do |
|:--|:--|
| Download a link | Copy it and click the notification, or <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>D</kbd>, or *Download link…* |
| Follow a streamer | *Settings → Channels → Add…*, paste `twitch.tv/name` or `kick.com/name` |
| Grab a channel's latest VOD now | *Channels → <channel> → Download the latest VOD* |
| Subtitle a file you already have | *Transcribe a file…* |
| Add topic chapters to VODs you already have | *Add topic chapters to VODs…* (needs the `.srt` next to the video) |
| Cancel a job | Click it in the menu queue |
| Stop everything new from starting | *Pause* (running jobs finish) |
| Script it | `MediaDownloader.exe --download <url>`, `--audio <url>`, `--transcribe <file>`, `--chapters <file or folder>`, `--latest <channel>`, `--check`, `--pause`, `--resume`, `--settings`, `--quit` |

When you add a channel, the VODs it already has are skipped: only new ones are downloaded from then on. Use *Download the latest VOD* to get the most recent one anyway.

## 🔧 Configuration

Everything is in **Settings**; the file behind it is `%APPDATA%\MediaDownloader\config.json`:

| Setting | Default |
|:--|:--|
| Twitch / Kick folder | `Videos\Streaming` (one subfolder per streamer) |
| Everything else | `Downloads` |
| File names | `%(upload_date>%Y-%m-%d)s - %(title).150B [%(id)s].%(ext)s` for streams, `%(title).150B [%(id)s].%(ext)s` otherwise ([yt-dlp templates](https://github.com/yt-dlp/yt-dlp#output-template)) |
| Video quality | Best available (or up to 2160p / 1440p / 1080p / 720p / 480p) |
| Audio format | mp3 (or m4a, opus, original) |
| Channels | checked every 30 minutes; automatic downloads wait if less than 20 GB are free |
| Subtitles | on for video, off for audio; `large-v3-turbo`, language detected automatically, also embedded as a track |
| Cookies file | optional `cookies.txt` for subscriber-only VODs and age-restricted videos |
| Topic chapters | Choose a provider in Settings → Chapters, then opt in under Channels. |

### Local subtitles

**Settings → Transcription → Engine** lets you choose which model runs when subtitles are enabled. Existing installations keep their Whisper settings until you change the engine.

| Setting | How it works |
| --- | --- |
| Whisper | Runs whisper.cpp with the selected model and language. Automatic language detection is available. |
| Cohere 2B FP16 for Twitch | Uses Cohere for Twitch downloads, followed Twitch channels and local files named with a trailing Twitch ID like `[v1234].mp4`. Other sources use your Whisper settings. |
| Cohere 2B FP16 for all files | Uses Cohere for every transcription, including local files with custom names. |

Select the **Cohere language** explicitly. For example, English saves `video.en.srt` and tags the embedded track as `eng`. Cohere's automatic mode does not return the language code needed for this naming convention. Whisper has a separate language setting.

Cohere requires an NVIDIA GPU with a CUDA 12 compatible driver. The first run downloads about 5.2 GB for the [FP16 model](https://huggingface.co/handy-computer/cohere-transcribe-2.0-gguf), [transcribe.cpp](https://github.com/handy-computer/transcribe.cpp/releases/tag/v0.6.0) and NVIDIA CUDA libraries. Media Downloader verifies SHA-256 checksums before installation. It calls the native Windows libraries directly. Python is unnecessary.

A separate process reads 16 kHz audio in groups of up to eight clips, choosing quiet points for cuts and using word timestamps to build subtitle cues. The process releases its GPU memory when the job finishes or is cancelled. If Cohere runs out of tokens or repeats itself, Media Downloader cuts just the affected clip into shorter pieces and tries those pieces again. The rest of the batch stays intact. If the clip still fails, the error shows its position in the recording.

**Resuming a long video.** Use **Transcribe a file…** on the saved video with the same Cohere language and work folder. Media Downloader extracts the audio again, identifies it by its contents and reuses completed clips. A new SRT appears next to the video only when the full transcript is ready.

Progress files contain words and timestamps. They stay locally in `.cohere-resume` under the work folder after a failure or cancellation and are removed after success. To discard saved progress, close the app and remove the relevant checkpoint folder. The downloaded video and existing SRT are separate.

### 📑 Topic chapters

In **Settings → Chapters**, select the provider and model. The settings for automatic downloads are in **Channels**. For an existing video with an SRT, choose **Add topic chapters to VODs** from the tray.

<img src="docs/chapters.png" width="620" alt="Chapter provider and model settings">

| Provider | Setup |
| --- | --- |
| Claude Code | Sign in inside WSL. Choose a model alias or leave it blank for the CLI default. Existing custom `chapters_command` overrides are preserved. |
| Codex | Sign in inside WSL. The app runs `codex exec` with a read-only sandbox and an ephemeral session. |
| OpenRouter | Enter your API key and choose **Load models** to browse the public catalog, or paste a model ID. Check pricing and context limits before processing a long VOD. |
| Custom API | Set the complete chat completions URL and model ID. Use HTTPS for remote hosts. Local servers can use HTTP, for example `http://localhost:1234/v1/chat/completions`. |

Windows Credential Manager stores each API key under its endpoint. The app sends timed transcript text to the provider when you request chapters. Audio and video remain on disk. A CLI may still use a cloud model. The default CLI is Claude Code and automatic chapters are off on new installs.

The app checks the returned times and uses FFmpeg to replace the chapter track without re-encoding the video. A failed automatic chapter request leaves the downloaded video available. The timeout is five minutes.

The tools live in `%LOCALAPPDATA%\MediaDownloader\tools` (yt-dlp, ffmpeg, speech engines and models); *Settings → Transcription* shows their versions and can update or reinstall them. The log is in `%APPDATA%\MediaDownloader\downloader.log`.

## Testing subtitles

Run `dotnet run --project tests -c Release` on Windows with .NET 10 to check settings migration, routing, audio splits and cue timing. To test the installed CUDA runtime and FFmpeg, append `-- --gpu "C:\path\to\short-english-clip.mp4"`. Use a clip with speech. This test processes a temporary copy, checks the external SRT and embedded track, and exercises cancellation.

## 🐛 Troubleshooting

- **A download fails** — the reason is in the notification and in *Open log*. Most of the time the site changed: *Settings → Transcription → Update yt-dlp now*. Subscriber-only or age-restricted content needs a cookies file.
- **CUDA or memory errors** — Check available GPU memory and driver compatibility. If Windows reports a memory allocation failure, also check committed memory and the page file.
- **No new VODs** — a VOD is only downloaded after the stream has ended. *Channels → Check now* forces a check; the result is shown next to each channel.
- **No GPU / not NVIDIA** — Select Whisper to run on the CPU: it works, just much slower; `large-v3-turbo` is the better choice there.

## 🙏 Built on

[yt-dlp](https://github.com/yt-dlp/yt-dlp) (downloads), [FFmpeg](https://ffmpeg.org) ([yt-dlp builds](https://github.com/yt-dlp/FFmpeg-Builds)), [whisper.cpp](https://github.com/ggml-org/whisper.cpp), [Whisper](https://github.com/openai/whisper), [transcribe.cpp](https://github.com/handy-computer/transcribe.cpp) and [Cohere Transcribe 2](https://huggingface.co/CohereLabs/cohere-transcribe-2.0). The app downloads these components as needed.

Download only what you have the right to: respect each site's terms and the creators' rights.

## 📄 License

GPL-3.0-or-later — made by [mdrzn](https://github.com/mdrzn). See also [Windows Screenshot Uploader](https://github.com/mdrzn/windows-screenshot-uploader).
