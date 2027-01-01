using System.Security.Cryptography;
using System.Text.Json;

namespace MediaDownloader;

// The samples are pinned by the PCM reader. Slices share a buffer and have exact
// sample boundaries. Cut on a quiet 20 ms window near the middle, aligned to ms.
readonly record struct SpeechClip(float[] Samples, int Start, int Length, long OffsetMs)
{
    internal int SplitPoint()
    {
        const int radius = 160;
        int middle = Length / 32 * 16;
        int search = Math.Min(16000, Length / 10 / 16 * 16);
        int cut = middle;
        double best = double.MaxValue;
        for (int i = middle - search; i <= middle + search; i += 320)
        {
            double energy = 0;
            for (int j = Start + i - radius; j < Start + i + radius; j++)
                energy += Samples[j] * Samples[j];
            if (energy < best || (energy == best && Math.Abs(i - middle) < Math.Abs(cut - middle)))
            {
                best = energy;
                cut = i;
            }
        }
        return cut;
    }
}

readonly record struct TimedWord(long From, long To, string Text);
readonly record struct ClipResult(int Status, TimedWord[] Words);

sealed class CohereRecovery(Func<SpeechClip[], ClipResult[]> decode, Action<string> report)
{
    // transcribe.cpp 0.6.0 returns these errors per utterance. Do not retry
    // backend or model errors as if a shorter clip could fix them.
    internal static bool CanSplit(int status) => status is 17 or 18 or 19;

    TimedWord[] Recover(SpeechClip clip, ClipResult result, int depth)
    {
        if (result.Status == 0) return result.Words;
        if (!CanSplit(result.Status) || depth >= 4 || clip.Length < 32000)
        {
            string reason = result.Status switch
            {
                17 => L("input too long"),
                18 => L("output token limit reached"),
                19 => L("repeated output"),
                _ => $"transcribe.cpp ({result.Status})"
            };
            throw new InvalidDataException(L("Cohere at {0}: {1} (code {2}). Retry the file to resume.",
                TimeSpan.FromMilliseconds(clip.OffsetMs).ToString(@"hh\:mm\:ss\.fff"), reason, result.Status));
        }

        int cut = clip.SplitPoint();
        report($"Split at {clip.OffsetMs} ms, status {result.Status}, {clip.Length} samples into {cut}+{clip.Length-cut}");
        SpeechClip left = clip with { Length = cut };
        SpeechClip right = new(clip.Samples, clip.Start + cut, clip.Length - cut, clip.OffsetMs + cut / 16);
        var halves = decode([left, right]);
        return [.. Recover(left, halves[0], depth + 1), .. Recover(right, halves[1], depth + 1)];
    }

    public void Process(SpeechClip[] batch, SubtitleWriter output, string? folder)
    {
        string? path = folder == null ? null : Path.Combine(folder, $"{batch[0].OffsetMs}.json");
        var done = Load(path, batch);
        int[] missing = Enumerable.Range(0, batch.Length).Where(i => done[i] == null).ToArray();
        if (missing.Length < batch.Length)
            report($"Resumed {batch.Length - missing.Length}/{batch.Length} clips at {batch[0].OffsetMs} ms");

        if (missing.Length != 0)
        {
            // Copy all successful native results before the next decode invalidates them.
            var results = decode(missing.Select(i => batch[i]).ToArray());
            if (results.Length != missing.Length) throw new InvalidDataException("Incomplete Cohere batch");
            for (int j = 0; j < missing.Length; j++)
                if (results[j].Status == 0) done[missing[j]] = results[j].Words;

            if (results.Any(r => r.Status != 0))
            {
                Save(path, done);
                for (int j = 0; j < missing.Length; j++)
                {
                    if (results[j].Status == 0) continue;
                    int i = missing[j];
                    done[i] = Recover(batch[i], results[j], 0);
                    Save(path, done);
                }
            }
            else Save(path, done);
        }

        // Output is rebuilt in sample order on every run, never appended to a partial SRT.
        foreach (var clip in done)
            foreach (var word in clip!)
                output.Add(word.From, word.To, word.Text);
    }

    static TimedWord[]?[] Load(string? path, SpeechClip[] batch)
    {
        if (path != null && File.Exists(path))
        {
            try
            {
                var done = JsonSerializer.Deserialize<TimedWord[]?[]>(File.ReadAllBytes(path));
                if (done != null && done.Length == batch.Length &&
                    done.Select((words, i) => words == null || words.All(w =>
                        w.Text != null && w.From >= batch[i].OffsetMs && w.From < batch[i].OffsetMs + batch[i].Length / 16 &&
                        w.To >= batch[i].OffsetMs && w.To <= batch[i].OffsetMs + batch[i].Length / 16)).All(valid => valid))
                    return done;
            }
            catch (JsonException) { /* Rebuild this batch only. */ }
        }
        return new TimedWord[batch.Length][];
    }

    static void Save(string? path, TimedWord[]?[] words)
    {
        if (path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(words));
        File.Move(path + ".tmp", path, true);
    }

    // Identify decoded audio, not the temporary job GUID or download location.
    internal static async Task<string> Key(string pcm, string language, CancellationToken ct)
    {
        await using var file = new FileStream(pcm, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(file, ct);
        return $"v1-{Tools.CohereVersion}-2b-f16-{language}-{Convert.ToHexString(hash)}";
    }

    internal static string Folder(string pcm, string key) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pcm))!, ".cohere-resume", key);

    internal static void Clear(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
                if (long.TryParse(Path.GetFileNameWithoutExtension(file), out _)) File.Delete(file);
            Directory.Delete(folder, recursive: false);
        }
        catch (Exception ex) { Log.Warn($"Cannot clean Cohere checkpoint: {ex.Message}"); }
    }
}
