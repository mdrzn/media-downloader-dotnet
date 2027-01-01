# Changelog

All notable changes to this project are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.3.1] - 2027-01-01

- Retry only the affected Cohere clips when a decode reaches its token limit, repeats itself or exceeds the model's input length.
- Save completed clips locally and reuse them when retrying the same audio in the same language.
- Report the timestamp of a clip that still fails after splitting. Preserve the existing SRT until the replacement is complete.

## [1.3.0] - 2026-12-28

- Choose Claude Code, Codex, OpenRouter or a compatible HTTP API for topic chapters in Settings.
- Select a model per provider, browse the OpenRouter catalog and store keys in Windows Credential Manager.
- Cancel CLI work even while streaming long transcripts to WSL.

## [1.2.0] - 2026-12-28

### Added

- Cohere Transcribe 2 FP16 on NVIDIA CUDA for Twitch VODs or all files. The engine runs in a separate process with up to eight clips per batch.
- Independent Cohere and Whisper language settings, word-timed Cohere subtitles and engine names on embedded tracks.

### Changed

- Sending transcripts to Claude for automatic chapters now requires an explicit choice for manual Twitch/Kick downloads and new channels. Existing per-channel choices are preserved.

### Fixed

- A failed speech engine installation now follows the same recovery path as a failed transcription, so downloaded files can still reach their destination.

## [1.1.0] - 2026-11-15

### Added
- Topic chapters: after Whisper, Claude Code (in WSL, prompt on stdin) turns the transcript into chapters by topic, which replace Twitch's category chapters ("Just Chatting"). Validated (JSON, increasing times within the video, first at 0:00) and written with ffmpeg without re-encoding, keeping the subtitle track. On by default for followed channels with subtitles (per-channel checkbox) and for Twitch/Kick VODs downloaded by hand. Any failure (WSL/Claude missing, 5-minute timeout, invalid answer, ffmpeg error) is logged and the video is delivered anyway.
- *Add topic chapters to VODs…* in the menu and `--chapters <file|folder>`, for videos already downloaded: remuxed in the working folder, then the original is replaced.

## [1.0.0] - 2026-11-12

### Added
- Windows tray app (C#/.NET 10, single self-contained `.exe`) built on yt-dlp, ffmpeg and whisper.cpp.
- Downloads from YouTube, Twitch, Kick, SoundCloud and every site yt-dlp supports, plus direct media links: video or audio only, offered automatically when a link is copied, or with <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>D</kbd>.
- Followed Twitch and Kick channels: new VODs are downloaded automatically after the stream ends; existing VODs are skipped when a channel is added; "Download the latest VOD" on demand.
- Subtitles with Whisper `large-v3-turbo` / `large-v3` on the GPU (CUDA build of whisper.cpp): `.srt` next to the file named for Jellyfin (`name.<lang>.srt`) and an embedded subtitle track, without re-encoding.
- Working folder on a fast disk: download, ffmpeg fixes, Whisper and the subtitle track all happen there, then the finished file is moved to its folder in one copy (useful when the media drive is slow or external). Video is always mp4.
- Separate folders for Twitch/Kick (one subfolder per streamer) and everything else; configurable yt-dlp file name templates, quality, audio format, cookies file, parallel downloads, free-space limit.
- Queue with progress in the tray menu, cancel, recent files, persistence across restarts; notifications; command line for the running instance; start with Windows; English and Italian.
- yt-dlp and ffmpeg installed on first launch and yt-dlp updated daily; Whisper installed the first time subtitles are needed.
