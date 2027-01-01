using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaDownloader;

if (args is ["--cohere-worker", ..]) return Cohere.Worker(args);
Store.Demo = true; // never persist a test queue, history or configuration
if (args is ["--preview", var dir]) { Preview.Check(dir); return 0; }
CheckRouting();
CheckAudio();
CheckSubtitles();
await CohereRecoveryTests.Run();
await ChapterTests.Run();
Console.WriteLine("Routing, settings, PCM and SRT checks passed.");
if (args is ["--gpu", var source]) await CheckGpu(source);
else if (args is ["--components"]) await ChapterTests.Components();
else if (args is ["--loopback", var endpoint, var video] && Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && u.IsLoopback)
{
    Store.Settings = new Settings { ChapterProvider = ChapterProvider.CustomApi, ChapterApiEndpoint = endpoint, ChapterApiModel = "fixture" };
    int count = await Chapters.Apply(video, Path.ChangeExtension(video, ".en.srt"), Path.GetDirectoryName(video)!, Console.WriteLine, default);
    Require(count == 2, "Two chapters");
}
else if (args.Length != 0) throw new ArgumentException("Optional arguments: --gpu <short English MP4>");
return 0;

static void Require(bool ok, string description)
{
    if (!ok) throw new Exception(description);
}

static void CheckRouting()
{
    var old = JsonSerializer.Deserialize<Settings>("""{"whisper_model":"large-v3","language":"auto"}""", Store.Json)!;
    Require(old.TranscriptionEngine == SpeechEngine.Whisper && old.WhisperModel == "large-v3", "Legacy settings");
    Require(!old.ManualChapters && !new Channel().Chapters, "Legacy configuration must keep transcripts local");
    Require(JsonSerializer.Deserialize<Channel>("""{"chapters":true}""", Store.Json)!.Chapters, "Preserve explicit chapter choice");
    old.TranscriptionEngine = SpeechEngine.CohereTwitch;
    var settings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(old, Store.Json), Store.Json)!;
    Require(settings.CohereLanguage == "en" && settings.Language == "auto", "Independent language settings");
    foreach (var (url, expected) in new[] {
        ("https://www.twitch.tv/videos/12", true), ("https://twitch.tv/foo", true),
        ("https://kick.com/foo", false), ("https://nottwitch.tv/videos/1", false),
        ("https://www.youtube.com/watch?v=123", false) })
    {
        var job = new Job { Url = url };
        Require(Cohere.UseFor(job, settings.TranscriptionEngine) == expected, url);
        Require(!Cohere.UseFor(job, SpeechEngine.Whisper) && Cohere.UseFor(job, SpeechEngine.Cohere), "Global routing");
    }
    Require(Cohere.IsTwitch(new Job { ChannelKey = "twitch:channel", Url = "1234" }), "Channel with a numeric VOD id");
    var vod = new Job { File = "game [v1234].mp4" };
    Require(Cohere.UseFor(vod, settings.TranscriptionEngine), "Local Twitch file");
    vod.TwitchVod = false;
    Require(!Cohere.UseFor(vod, settings.TranscriptionEngine), "Explicit origin takes priority");
    var queued = new Job { TwitchVod = true, File = "custom name.mp4" };
    Require(Cohere.UseFor(JsonSerializer.Deserialize<Job>(JsonSerializer.Serialize(queued, Store.Json), Store.Json)!,
        settings.TranscriptionEngine), "Queue restart");
}

static void CheckAudio()
{
    var pcm = new short[480000];
    var floats = new float[480000];
    foreach (int count in new[] { 320, 480000, 480001, 4_900_012 })
    {
        var audio = new short[count];
        for (int i = 0; i < count; i++) audio[i] = (short)(i % 30000 + 1);
        if (count > 480000) Array.Clear(audio, 432000, 1600);
        using var stream = new MemoryStream(MemoryMarshal.AsBytes(audio.AsSpan()).ToArray());
        int consumed = 0;
        while (stream.Position < stream.Length)
        {
            int n = Cohere.ReadClip(stream, pcm, floats);
            if (count > 480000 && consumed == 0) Require(n == 432800, "Cut inside quiet interval");
            Require(n is >= 320 and <= 480000, "Clip length");
            for (int i = 0; i < n; i++) Require(audio[consumed++] / 32768f == floats[i], "Sample lost or repeated");
        }
        Require(consumed == count, "Tail");
    }
}

static void CheckSubtitles()
{
    var text = new StringWriter();
    var sub = new SubtitleWriter(text, 3_601_000);
    sub.Add(0, 0, "One");
    sub.Add(1200, 2400, "two");
    sub.Add(2400, 3100, "three");
    sub.Add(3100, 4000, "four.");
    sub.Add(3900, 5000, "five");
    sub.Add(3_600_007, 3_602_000, "six");
    sub.Finish();
    var s = text.ToString();
    Require(s.Contains("00:00:00,000 --> 00:00:00,300"), "Positive duration");
    Require(s.Contains("00:00:01,200 --> 00:00:03,900"), "Overlapping words");
    Require(s.Contains("01:00:00,007 --> 01:00:01,000"), "Offset and end clamp");
    try { new SubtitleWriter(TextWriter.Null, 1000).Finish(); throw new Exception("Empty result accepted"); }
    catch (InvalidDataException) { }
}

static async Task CheckGpu(string source)
{
    Require(Tools.CohereReady && Tools.BasicsReady, "Install the local tools and NVIDIA runtime before running --gpu.");
    Require(Path.GetExtension(source).Equals(".mp4", StringComparison.OrdinalIgnoreCase), "Expected an MP4 file");
    var temp = Directory.CreateTempSubdirectory("md-subtitles-");
    try
    {
        string file = Path.Combine(temp.FullName, "Caffè e tè [v1234].mp4");
        File.Copy(source, file);
        Store.Settings = new Settings { TranscriptionEngine = SpeechEngine.CohereTwitch, WorkFolder = temp.FullName };
        var q = new JobQueue(new SynchronizationContext());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var job = new Job { Kind = JobKind.Transcribe, File = file, Cancel = cts };
        await q.RunTranscription(job);
        var srt = Path.ChangeExtension(file, ".en.srt");
        var text = File.ReadAllText(srt);
        var matches = Regex.Matches(text, @"(\d+:\d\d:\d\d,\d{3}) --> (\d+:\d\d:\d\d,\d{3})");
        Require(matches.Count > 0, "No timed subtitles");
        string previous = "";
        foreach (Match m in matches)
        {
            var a = m.Groups[1].Value;
            var b = m.Groups[2].Value;
            Require(string.CompareOrdinal(previous, a) <= 0 && string.CompareOrdinal(a, b) < 0, "Invalid cue");
            previous = b;
        }
        var (code, lines) = await Runner.Capture(Tools.FFprobe, ["-v", "error", "-select_streams", "s",
            "-show_entries", "stream=codec_name:stream_tags=language,handler_name", "-of", "json", file], cts.Token);
        var meta = string.Join("\n", lines);
        Require(code == 0 && meta.Contains("mov_text") && meta.Contains("\"eng\"") && meta.Contains("Cohere Transcribe 2"), "Missing subtitle metadata");
        Require(Chapters.FindSrt(file) == srt, "Chapters could not locate the sidecar");
        Require(!temp.GetFiles("*.pcm").Any(), "PCM cleanup");
        string cancelFile = Path.Combine(temp.FullName, "cancel.pcm");
        using (var pcm = File.Create(cancelFile)) pcm.SetLength(32000 * 10);
        using var cancel = new CancellationTokenSource(150);
        try { await Cohere.Transcribe(cancelFile, "en", _ => { }, cancel.Token); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        File.Delete(cancelFile);
        Require(File.ReadAllText(srt) == text, "Cancel affected existing subtitles");
        Console.WriteLine($"CUDA, cancellation and FFmpeg passed. {matches.Count} English cues, embedded track and sidecar.");
    }
    finally { temp.Delete(true); }
}
