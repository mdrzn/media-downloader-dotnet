using System.IO.Compression;

namespace MediaDownloader;

static partial class Tools
{
    internal const string CohereName = "Cohere Transcribe 2 · 2B FP16";
    internal const string CohereVersion = "0.6.0";
    const string ModelName = "cohere-transcribe-2.0-F16.gguf";
    const long ModelBytes = 4_343_263_616;
    const string ModelDigest = "f5a2c13d6c99ec4f86a9107c997b776bb025c934f4b517985b409b26e8bee3f2";
    internal static string CohereModel => Path.Combine(Dir, "models", ModelName);
    internal static string CohereDir => Path.Combine(Dir, $"cohere-{CohereVersion}-cu12");
    internal static bool CohereModelReady => File.Exists(CohereModel) && new FileInfo(CohereModel).Length == ModelBytes;

    // Wheel = archivio ZIP. Estraiamo solo le DLL previste e le licenze. Nessun interprete Python.
    sealed record Package(string Name, string Url, string Digest, string[] Libraries);
    static readonly Package[] Packages =
    [
        new("transcribe.cpp",
            $"https://github.com/handy-computer/transcribe.cpp/releases/download/v{CohereVersion}/transcribe_cpp_native_cu12-{CohereVersion}-py3-none-win_amd64.whl",
            "7dc835d3bc2225746e726c6b5b9e71158e86276e80ee2fee93019363e07b7bbc",
            ["transcribe.dll", "ggml.dll", "ggml-base.dll", "ggml-cpu.dll", "ggml-cuda.dll"]),
        new("CUDA",
            "https://files.pythonhosted.org/packages/30/a5/a515b7600ad361ea14bfa13fb4d6687abf500adc270f19e89849c0590492/nvidia_cuda_runtime_cu12-12.8.90-py3-none-win_amd64.whl",
            "c0c6027f01505bfed6c3b21ec546f69c687689aad5f1a377554bc6ca4aa993a8",
            ["cudart64_12.dll"]),
        new("cuBLAS",
            "https://files.pythonhosted.org/packages/70/61/7d7b3c70186fb651d0fbd35b01dbfc8e755f69fd58f817f3d0f642df20c3/nvidia_cublas_cu12-12.8.4.1-py3-none-win_amd64.whl",
            "47e9b82132fa8d2b4944e708049229601448aaad7e6f296f630f2d1a32de35af",
            ["cublas64_12.dll", "cublasLt64_12.dll"])
    ];

    static bool LibrariesPresent(string folder) =>
        Packages.SelectMany(p => p.Libraries).All(lib => File.Exists(Path.Combine(folder, lib)));

    internal static bool CohereReady => CohereModelReady && LibrariesPresent(CohereDir);

    internal static async Task EnsureCohere(Action<string> status, CancellationToken ct)
    {
        if (!HasNvidiaGpu) throw new InvalidOperationException(L("Cohere requires an NVIDIA GPU and a CUDA 12 driver. Choose Whisper in Settings to use another device."));
        await gate.WaitAsync(ct);
        try
        {
            if (!LibrariesPresent(CohereDir))
            {
                var stage = CohereDir + ".install";
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                Directory.CreateDirectory(stage);
                foreach (var pkg in Packages)
                {
                    var path = Path.Combine(stage, pkg.Name + ".zip");
                    await Download(pkg.Url, path, pkg.Name, status, ct, pkg.Digest);
                    using (var zip = ZipFile.OpenRead(path))
                    {
                        foreach (var entry in zip.Entries)
                        {
                            var lib = pkg.Libraries.Contains(entry.Name);
                            if (!lib && !entry.Name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)) continue;
                            var file = Path.Combine(stage, lib ? entry.Name : pkg.Name + "-" + entry.Name);
                            await using var input = entry.Open();
                            await using var output = File.Create(file);
                            await input.CopyToAsync(output, ct);
                        }
                    }
                    File.Delete(path);
                }
                if (!LibrariesPresent(stage)) throw new InvalidDataException(L("The Cohere installation is incomplete."));
                ct.ThrowIfCancellationRequested();
                if (Directory.Exists(CohereDir)) Directory.Delete(CohereDir, true);
                Directory.Move(stage, CohereDir);
            }
            if (!CohereModelReady)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CohereModel)!);
                await Download("https://huggingface.co/handy-computer/cohere-transcribe-2.0-gguf/resolve/c5ee570b152bafdede71a08da15a10526d889209/" + ModelName,
                    CohereModel, CohereName, status, ct, ModelDigest);
            }
        }
        finally { gate.Release(); }
    }
}
