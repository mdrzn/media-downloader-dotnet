// ABI x64 di transcribe.cpp 0.6.0 (include/transcribe.h). Solo il processo
// di trascrizione carica CUDA. La tray non mantiene il modello in memoria.
using System.Runtime.InteropServices;

namespace MediaDownloader;

internal sealed class CohereNative : IDisposable
{
    const string Lib = "transcribe.dll";
    const int Cuda = 5, WordTimes = 3;
    nint session;
    readonly nint language;
    RunParams options;

    [StructLayout(LayoutKind.Sequential)]
    struct ModelParams
    {
        public ulong Size;
        public int Backend;
        public nint Device;
        public byte NoMmap, MetadataOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RunParams
    {
        public ulong Size;
        public int Task, Timestamps, Pnc, Itn, Diarize;
        public nint Language, TargetLanguage;
        public byte KeepSpecialTags;
        public nint Family;
        public int SpecK;
        public nint Vocabulary;
        public int VocabularySize;
        public nint Prompt, Prefix;
        public int TranscriptStyle;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Word
    {
        public ulong Size;
        public long Start, End;
        public int Segment, FirstToken, Tokens;
        public nint Text;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern nint AddDllDirectory(string path);
    [DllImport(Lib)] static extern nint transcribe_version();
    [DllImport(Lib)] static extern nuint transcribe_abi_struct_size(int which);
    [DllImport(Lib)] static extern nint transcribe_status_string(int status);
    [DllImport(Lib)] static extern int transcribe_init_backends([MarshalAs(UnmanagedType.LPUTF8Str)] string dir);
    [DllImport(Lib)] static extern void transcribe_model_load_params_init(out ModelParams model);
    [DllImport(Lib)] static extern void transcribe_run_params_init(out RunParams options);
    [DllImport(Lib)] static extern int transcribe_open([MarshalAs(UnmanagedType.LPUTF8Str)] string model,
        in ModelParams options, nint defaults, out nint session);
    [DllImport(Lib)] static extern nint transcribe_get_model(nint session);
    [DllImport(Lib)] static extern nint transcribe_model_backend(nint model);
    [DllImport(Lib)] static extern void transcribe_session_free(nint session);
    [DllImport(Lib)] static extern int transcribe_run_batch(nint session, [In] nint[] samples, [In] int[] lengths, int count, in RunParams options);
    [DllImport(Lib)] static extern int transcribe_batch_n_results(nint session);
    [DllImport(Lib)] static extern int transcribe_batch_status(nint session, int index);
    [DllImport(Lib)] static extern int transcribe_batch_n_words(nint session, int index);
    [DllImport(Lib)] static extern nint transcribe_batch_full_text(nint session, int index);
    [DllImport(Lib)] static extern void transcribe_word_init(out Word word);
    [DllImport(Lib)] static extern int transcribe_batch_get_word(nint session, int index, int j, ref Word word);

    static string Text(nint p) => Marshal.PtrToStringUTF8(p) ?? "";
    static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException($"transcribe.cpp ({status}) {Text(transcribe_status_string(status))}");
    }

    public CohereNative(string lang)
    {
        // Solo System32 e la directory versionata. Evita conflitti con le DLL di Whisper o altre copie nel PATH.
        if (!SetDefaultDllDirectories(0x800 | 0x400) || AddDllDirectory(Tools.CohereDir) == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        NativeLibrary.SetDllImportResolver(typeof(CohereNative).Assembly, (name, _, _) =>
            name == Lib ? NativeLibrary.Load(Path.Combine(Tools.CohereDir, Lib)) : 0);
        if (Text(transcribe_version()) != Tools.CohereVersion ||
            transcribe_abi_struct_size(0) != (nuint)Marshal.SizeOf<ModelParams>() ||
            transcribe_abi_struct_size(2) != (nuint)Marshal.SizeOf<RunParams>() ||
            transcribe_abi_struct_size(7) != (nuint)Marshal.SizeOf<Word>())
            throw new InvalidOperationException("Incompatible transcribe.cpp ABI");
        Check(transcribe_init_backends(Tools.CohereDir));
        transcribe_model_load_params_init(out var model);
        model.Backend = Cuda;
        Check(transcribe_open(Tools.CohereModel, in model, 0, out session));
        try
        {
            var backend = Text(transcribe_model_backend(transcribe_get_model(session)));
            if (!backend.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cohere requires CUDA");
            Console.Error.WriteLine($"MD_BACKEND {backend}");
            transcribe_run_params_init(out options);
            language = Marshal.StringToCoTaskMemUTF8(lang);
            options.Language = language;
            options.Timestamps = WordTimes;
        }
        catch { Dispose(); throw; }
    }

    public ClipResult[] Process(SpeechClip[] clips)
    {
        int count = clips.Length;
        var samples = new nint[count];
        var lengths = new int[count];
        for (int i = 0; i < count; i++)
        {
            samples[i] = Marshal.UnsafeAddrOfPinnedArrayElement(clips[i].Samples, clips[i].Start);
            lengths[i] = clips[i].Length;
        }
        var rc = transcribe_run_batch(session, samples, lengths, count, in options);
        GC.KeepAlive(clips);
        Check(rc);
        if (transcribe_batch_n_results(session) != count) throw new InvalidDataException("Incomplete CUDA batch");
        var results = new ClipResult[count];
        for (int i = 0; i < count; i++)
        {
            int status = transcribe_batch_status(session, i);
            if (CohereRecovery.CanSplit(status))
            {
                results[i] = new ClipResult(status, []);
                continue;
            }
            Check(status);
            int words = transcribe_batch_n_words(session, i);
            long offset = clips[i].OffsetMs;
            if (words < 0 || (words == 0 && !string.IsNullOrWhiteSpace(Text(transcribe_batch_full_text(session, i)))))
                throw new InvalidDataException($"Missing word timestamps at {offset} ms");
            long end = lengths[i] / 16;
            var copy = new TimedWord[words];
            for (int j = 0; j < words; j++)
            {
                transcribe_word_init(out var word);
                Check(transcribe_batch_get_word(session, i, j, ref word));
                if (word.Start < 0 || word.End < 0) throw new InvalidDataException("Invalid word timestamp");
                copy[j] = new TimedWord(offset + Math.Min(word.Start, end - 1),
                    offset + Math.Min(word.End, end), Text(word.Text).Trim());
            }
            results[i] = new ClipResult(0, copy);
        }
        return results;
    }

    public void Dispose()
    {
        if (session == 0) return;
        transcribe_session_free(session);
        Marshal.FreeCoTaskMem(language);
        session = 0;
    }
}
