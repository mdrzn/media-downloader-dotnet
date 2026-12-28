using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MediaDownloader;

enum ChapterProvider { ClaudeCode, Codex, OpenRouter, CustomApi }

sealed record ChapterTarget(ChapterProvider Provider, string Model, string Endpoint, string Distro, string LegacyCommand = "")
{
    public const string Router = "https://openrouter.ai/api/v1/chat/completions";
    public const string DefaultClaude = "claude -p --model sonnet --output-format json";
    public bool Api => Provider is ChapterProvider.OpenRouter or ChapterProvider.CustomApi;
    public string Name => Provider switch
    {
        ChapterProvider.ClaudeCode => "Claude Code",
        ChapterProvider.Codex => "Codex",
        ChapterProvider.OpenRouter => "OpenRouter",
        _ => "API"
    };

    public static ChapterTarget From(Settings s) => new(s.ChapterProvider, s.ChapterProvider switch
    {
        ChapterProvider.ClaudeCode => s.ClaudeModel,
        ChapterProvider.Codex => s.CodexModel,
        ChapterProvider.OpenRouter => s.OpenRouterModel,
        _ => s.ChapterApiModel
    }, s.ChapterProvider == ChapterProvider.OpenRouter ? Router : s.ChapterApiEndpoint,
       s.WslDistro, s.ChapterProvider == ChapterProvider.ClaudeCode && s.ChaptersCommand != DefaultClaude ? s.ChaptersCommand : "");

    public Uri Address()
    {
        if (!Api || !Uri.TryCreate(Endpoint, UriKind.Absolute, out var u) ||
            !(u.Scheme == "https" || (u.Scheme == "http" && u.IsLoopback)) ||
            u.UserInfo.Length != 0 || u.Query.Length != 0 || u.Fragment.Length != 0 ||
            u.AbsolutePath == "/" || (Provider == ChapterProvider.OpenRouter && u.AbsoluteUri != Router))
            throw new ArgumentException(L("Use the full HTTPS chat completions URL. HTTP is allowed only on localhost."));
        return u;
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Provider)) throw new ArgumentException("Unknown chapter provider");
        if (Api) _ = Address();
        if (Model.Length > 200 || (Api && string.IsNullOrWhiteSpace(Model)) ||
            (Model.Length > 0 && !Regex.IsMatch(Model, @"\A[A-Za-z0-9~][A-Za-z0-9:@._/+~-]*\z")))
            throw new ArgumentException(L("Enter a valid model ID."));
        if (!Api && Distro.Length != 0 && !Regex.IsMatch(Distro, @"\A[\p{L}\d][\p{L}\d_. -]*\z"))
            throw new ArgumentException(L("Check the WSL distribution name."));
    }
}

static class ChapterClient
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 12 * 1024 * 1024
    };

    public static async Task<string[]> RouterModels(CancellationToken ct)
    {
        using var r = await Http.GetAsync("https://openrouter.ai/api/v1/models", ct);
        if (!r.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)r.StatusCode}");
        using var models = JsonDocument.Parse(await r.Content.ReadAsByteArrayAsync(ct));
        return models.RootElement.GetProperty("data").EnumerateArray()
            .Select(x => x.GetProperty("id").GetString() ?? "").Where(x => x.Length is > 0 and <= 200)
            .Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static async Task<string> Api(ChapterTarget target, string prompt, string? key, CancellationToken ct, HttpClient? client = null)
    {
        target.Validate();
        if (target.Provider == ChapterProvider.OpenRouter && string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException(L("Add an OpenRouter API key in Settings → Chapters."));
        using var req = new HttpRequestMessage(HttpMethod.Post, target.Address());
        if (!string.IsNullOrEmpty(key))
        {
            if (key.Any(ch => ch < 33 || ch > 126)) throw new ArgumentException(L("Invalid API key."));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        req.Content = JsonContent.Create(new {
            model = target.Model, stream = false, messages = new[] { new { role = "user", content = prompt } }
        });
        await req.Content.LoadIntoBufferAsync();
        using var res = await (client ?? Http).SendAsync(req, ct);
        // Never include a response body in diagnostics. It can contain the prompt.
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{target.Name} HTTP {(int)res.StatusCode}");
        using var data = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(ct));
        if (data.RootElement.TryGetProperty("error", out _)) throw new InvalidDataException($"{target.Name} API error");
        var choices = data.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() == 0) throw new InvalidDataException("No chapter response");
        var choice = choices[0];
        if (choice.TryGetProperty("finish_reason", out var finish) && finish.GetString() == "length")
            throw new InvalidDataException("Chapter response truncated");
        return choice.GetProperty("message").GetProperty("content").GetString() ?? "";
    }

    public static List<string> WslArgs(ChapterTarget target)
    {
        target.Validate();
        if (target.Api) throw new ArgumentException("Expected a CLI provider");
        var args = new List<string>();
        if (target.Distro != "") args.AddRange(["-d", target.Distro]);
        // Pass the transcript on stdin and the model as a positional argument.
        const string init = """
            export PATH="$HOME/.local/bin:$PATH"
            work=$(mktemp -d) || exit 1
            trap 'rm -rf -- "$work"' EXIT
            cd "$work" || exit 1
            model=()
            if [[ -n "$1" ]]; then model=(--model "$1"); fi

            """;
        const string codex = """
            codex exec --ephemeral --ignore-user-config --skip-git-repo-check --sandbox read-only --color never --web-search disabled --no-subagents "${model[@]}" -
            """;
        const string claude = """
            claude -p --tools "" --strict-mcp-config --mcp-config '{"mcpServers":{}}' --no-session-persistence --disable-slash-commands --output-format json "${model[@]}"
            """;
        args.AddRange(["--exec", "/bin/bash", "-lc",
            target.LegacyCommand != "" ? target.LegacyCommand : init.Replace("\r","") + (target.Provider == ChapterProvider.Codex ? codex : claude),
            "media-downloader", target.Model]);
        return args;
    }

    public static async Task<string> Ask(ChapterTarget target, string input, CancellationToken ct)
    {
        target.Validate();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            if (target.Api)
                return await Api(target, input, ChapterKeys.Read(target.Address()), timeout.Token);
            var (code, output, _) = await Runner.RunWithInput(Path.Combine(Environment.SystemDirectory, "wsl.exe"),
                WslArgs(target), input, timeout.Token);
            if (code != 0) throw new InvalidOperationException($"{target.Name} exit {code}. {L("Check the WSL installation and login.")}");
            if (target.Provider == ChapterProvider.Codex) return output;
            using var doc = JsonDocument.Parse(output);
            if (doc.RootElement.TryGetProperty("is_error", out var err) && err.ValueKind == JsonValueKind.True)
                throw new InvalidOperationException("Claude Code error");
            return doc.RootElement.GetProperty("result").GetString() ?? "";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"{target.Name} timeout (5 min)");
        }
    }

    public static List<(string start, string title)> Parse(string text)
    {
        var trimmed = text.Trim();
        int n = trimmed.IndexOf('\n');
        if (trimmed.StartsWith("```", StringComparison.Ordinal) && trimmed.EndsWith("```", StringComparison.Ordinal)
            && n >= 3 && n < trimmed.Length - 3)
            trimmed = trimmed[(n + 1)..^3].Trim();
        using var list = JsonDocument.Parse(trimmed);
        if (list.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Expected an array of chapters");
        return list.RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("start").GetString() ?? "", e.GetProperty("title").GetString() ?? "")).ToList();
    }
}
