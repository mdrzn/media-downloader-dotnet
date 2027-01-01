using MediaDownloader;

static class CohereRecoveryTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
    }

    static ClipResult Ok(SpeechClip clip) => new(0, [new TimedWord(clip.OffsetMs, clip.OffsetMs + 450, $"t{clip.OffsetMs}.")]);

    static string Process(string? path, SpeechClip[] batch, Func<SpeechClip[], ClipResult[]> decode)
    {
        var sink = new StringWriter();
        var output = new SubtitleWriter(sink, 100000);
        new CohereRecovery(decode, _ => { }).Process(batch, output, path);
        output.Finish();
        return sink.ToString();
    }

    public static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory("md-checkpoints-");
        try
        {
            string pcm = Path.Combine(temp.FullName, "a.pcm");
            string copy = Path.Combine(temp.FullName, "b.pcm");
            File.WriteAllBytes(pcm, [1, 2]);
            File.Copy(pcm, copy);
            var key = await CohereRecovery.Key(pcm, "en", default);
            Check(key == await CohereRecovery.Key(copy, "en", default), "Resume after move");
            Check(key != await CohereRecovery.Key(copy, "it", default), "Different language");
            File.WriteAllBytes(copy, [1, 3]);
            Check(key != await CohereRecovery.Key(copy, "en", default), "Different audio");
            string folder = CohereRecovery.Folder(pcm, key);

            var batch = Enumerable.Range(0, 3).Select(i => new SpeechClip(new float[256000], 0, 256000, i * 16000)).ToArray();
            foreach (int status in new[] { 17, 18, 19 })
            {
                int calls = 0;
                var text = Process(null, batch, clips =>
                {
                    if (calls++ == 0) return [Ok(clips[0]), new(status, [new(16000, 16001, "partial")]), Ok(clips[2])];
                    Check(clips.Length == 2 && clips.All(c => c.Samples == batch[1].Samples), "Only retry failing audio");
                    Check(clips[0].Start == 0 && clips[0].Length == clips[1].Start &&
                        clips[1].Start + clips[1].Length == batch[1].Length, "Exact coverage");
                    return clips.Select(Ok).ToArray();
                });
                Check(calls == 2 && !text.Contains("partial") && text.IndexOf("t16000.") < text.IndexOf("t24000.") &&
                    text.IndexOf("t24000.") < text.IndexOf("t32000.") && text.Contains("00:00:24,000"), "Retry timing and order");
            }

            int n = 0;
            try
            {
                Process(folder, batch, clips =>
                {
                    if (n++ == 0) return [Ok(clips[0]), new(18, []), Ok(clips[2])];
                    throw new OperationCanceledException();
                });
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException) { }
            var expected = Process(null, batch, clips => clips.Select(Ok).ToArray());
            var resumed = Process(folder, batch, clips =>
            {
                Check(clips.Length == 1 && clips[0] == batch[1], "Lost batch siblings after interruption");
                return [Ok(clips[0])];
            });
            Check(resumed == expected, "No missing or repeated cues");
            Check(Process(folder, batch, _ => throw new Exception("Cache missed")) == expected, "Completed cache hit");
            File.WriteAllText(Path.Combine(folder, "0.json"), "[[");
            Check(Process(folder, batch, clips => clips.Select(Ok).ToArray()) == expected, "Corrupt checkpoint");
            CohereRecovery.Clear(folder);
            Check(!Directory.Exists(folder), "Cleanup");

            int retries = 0;
            try
            {
                Process(null, [batch[0]], clips => { retries++; return clips.Select(_ => new ClipResult(18, [])).ToArray(); });
                throw new Exception("Published an incomplete transcript");
            }
            catch (InvalidDataException ex) { Check(retries <= 5 && ex.Message.Contains("18"), "Bounded retries"); }
            try
            {
                Process(null, batch, _ => throw new InvalidOperationException("backend fault"));
                throw new Exception("Hidden backend failure");
            }
            catch (InvalidOperationException ex) when (ex.Message == "backend fault") { }
            Console.WriteLine("Cohere split, resume, cancellation, retry bounds, cleanup and error checks passed.");
        }
        finally { temp.Delete(true); }
    }
}
