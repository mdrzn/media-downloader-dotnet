using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaDownloader;

enum SpeechEngine { Whisper, CohereTwitch, Cohere }

static class Cohere
{
    internal static readonly string[] Languages = ["en", "it", "es", "fr", "de", "pt", "nl", "pl", "el", "ja", "ko", "zh", "ar", "vi"];

    internal static bool IsTwitch(Job job)
    {
        if (job.ChannelKey != null) return job.ChannelKey.StartsWith("twitch:", StringComparison.OrdinalIgnoreCase);
        return Uri.TryCreate(job.Url, UriKind.Absolute, out var u) &&
            (u.Host == "twitch.tv" || u.Host.EndsWith(".twitch.tv", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool UseFor(Job job, SpeechEngine engine)
    {
        if (engine != SpeechEngine.CohereTwitch) return engine == SpeechEngine.Cohere;
        if (job.TwitchVod is bool twitch) return twitch;
        if (job.ChannelKey != null || job.Url != "") return IsTwitch(job);
        // File Twitch già scaricati con il nome predefinito da yt-dlp.
        return Regex.IsMatch(Path.GetFileNameWithoutExtension(job.File), @"\[v[0-9]+\]$", RegexOptions.IgnoreCase);
    }

    // Processo figlio dell'app, prima del mutex della tray. Il file PCM, a differenza di WAV,
    // non ha un limite a 4 GiB. La memoria usata per l'audio resta costante anche su VOD lunghi.
    internal static int Worker(string[] args)
    {
        try
        {
            if (args.Length is not (3 or 4) || !args[1].EndsWith(".pcm", StringComparison.OrdinalIgnoreCase) || !Languages.Contains(args[2]))
                throw new ArgumentException("Expected 16 kHz mono PCM and a supported language");
            if (args.Length == 4 && !Regex.IsMatch(args[3], @"\Av1-[0-9.]+-2b-f16-[a-z]{2}-[0-9A-F]{64}\z"))
                throw new ArgumentException("Invalid checkpoint key");
            string? folder = args.Length == 4 ? CohereRecovery.Folder(args[1], args[3]) : null;
            using var audio = File.OpenRead(args[1]);
            if (audio.Length < 640 || audio.Length % 2 != 0) throw new InvalidDataException("Invalid or empty PCM");
            var outputPath = Path.ChangeExtension(args[1], ".srt");
            using var model = new CohereNative(args[2]);
            var recovery = new CohereRecovery(model.Process, message => Console.Error.WriteLine("MD_RECOVERY " + message));
            using var stream = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            var subtitles = new SubtitleWriter(writer, audio.Length / 32);
            const int batchSize = 8;
            var clips = Enumerable.Range(0, batchSize).Select(_ => GC.AllocateArray<float>(480000, pinned: true)).ToArray();
            var batch = new SpeechClip[batchSize];
            var pcm = new short[480000];
            while (audio.Position < audio.Length)
            {
                int count = 0;
                while (count < batchSize && audio.Position < audio.Length)
                {
                    long offset = audio.Position / 32;
                    int length = ReadClip(audio, pcm, clips[count]);
                    batch[count] = new SpeechClip(clips[count], 0, length, offset);
                    count++;
                }
                recovery.Process(batch[..count], subtitles, folder);
                Console.Error.WriteLine($"MD_PROGRESS {audio.Position * 100 / audio.Length}");
            }
            subtitles.Finish();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("MD_ERROR " + e.Message.ReplaceLineEndings(" "));
            return 1;
        }
    }

    internal static int ReadClip(Stream audio, short[] pcm, float[] samples)
    {
        long remaining = (audio.Length - audio.Position) / 2;
        int n = (int)Math.Min(480000, remaining);
        audio.ReadExactly(MemoryMarshal.AsBytes(pcm.AsSpan(0, n)));
        if (remaining > n)
        {
            // Minimo di energia su 100 ms tra 25 s e 29,7 s. Nessun campione perso tra blocchi.
            long best = long.MaxValue;
            int cut = 0;
            for (int i = 400000; i < 475200; i += 1600)
            {
                long energy = 0;
                for (int j = i; j < i + 1600; j++) energy += (long)pcm[j] * pcm[j];
                if (energy < best) { cut = i + 800; best = energy; }
            }
            audio.Position -= (n - cut) * 2;
            n = cut;
        }
        for (int i = 0; i < n; i++) samples[i] = pcm[i] / 32768f;
        return n;
    }

    internal static async Task<string> Transcribe(string pcm, string language, Action<int> progress, CancellationToken ct)
    {
        string? failure = null, backend = null;
        var tail = new Queue<string>();
        var exe = Environment.ProcessPath!;
        var key = await CohereRecovery.Key(pcm, language, ct);
        var args = new List<string> { "--cohere-worker", pcm, language, key };
        if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            args.Insert(0, Environment.GetCommandLineArgs()[0]);
        int code = await Runner.Run(exe, args, line =>
        {
            lock (tail)
            {
                if (line.StartsWith("MD_BACKEND ")) backend = line[11..];
                else if (line.StartsWith("MD_PROGRESS ") && int.TryParse(line[12..], out int percent)) progress(percent);
                else if (line.StartsWith("MD_RECOVERY ")) Log.Info("Cohere: " + line[12..]);
                else if (line.StartsWith("MD_ERROR ")) failure = line[9..];
                else { tail.Enqueue(line); if (tail.Count > 10) tail.Dequeue(); }
            }
        }, ct);
        if (code != 0 || backend == null || !File.Exists(Path.ChangeExtension(pcm, ".srt")))
        {
            Log.Error($"Cohere exit {code}, {failure}\n  " + string.Join("\n  ", tail));
            throw new InvalidOperationException(L("Cohere transcription failed. {0}", failure ?? $"Exit {code}"));
        }
        Log.Info($"{Tools.CohereName}, {backend}, batch 8, {language}");
        return CohereRecovery.Folder(pcm, key);
    }
}

// Raggruppa i tempi delle parole, anche tra due batch. L'inizio della battuta
// successiva delimita la precedente in caso di tempi sovrapposti.
sealed class SubtitleWriter(TextWriter writer, long durationMs)
{
    readonly StringBuilder text = new();
    int words, cues;
    long start, end;

    public void Add(long from, long to, string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        from = Math.Clamp(from, 0, durationMs - 1);
        // Se l'allineamento dà un intervallo nullo, lascia il testo leggibile finché arriva la prossima battuta.
        to = Math.Min(to <= from ? from + 300 : to, durationMs);
        if (words > 0 && from > start &&
            (from - end > 650 || to - start > 5300 || text.Length + 1 + word.Length > 77 ||
             (words >= 3 && text[^1] is '.' or '!' or '?' or '。' or '！' or '？')))
            Flush(from);
        if (words == 0) { start = from; end = to; }
        else { text.Append(' '); end = Math.Max(end, to); }
        text.Append(word);
        words++;
    }

    public void Finish()
    {
        if (words > 0) Flush(durationMs);
        if (cues == 0) throw new InvalidDataException("No speech detected");
    }

    void Flush(long limit)
    {
        writer.WriteLine(++cues);
        writer.WriteLine($"{Stamp(start)} --> {Stamp(Math.Min(end, limit))}");
        writer.WriteLine(text.ToString());
        writer.WriteLine();
        text.Clear();
        words = 0;
    }

    static string Stamp(long ms) => FormattableString.Invariant($"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00},{ms % 1000:000}");
}
