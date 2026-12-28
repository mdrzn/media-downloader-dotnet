using System.Net;
using System.Text;
using System.Text.Json;
using MediaDownloader;

static class ChapterTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
    }

    static void Reject(Action f)
    {
        try { f(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or JsonException) { return; }
        throw new Exception("Invalid input accepted");
    }

    const string Answer = """[{"start":"0:00:00","title":"Arrival"},{"start":"0:02:00","title":"Return"}]""";

    public static async Task Run()
    {
        var settings = JsonSerializer.Deserialize<Settings>("{}", Store.Json)!;
        var target = ChapterTarget.From(settings);
        Check(target.Provider == ChapterProvider.ClaudeCode && target.Model == "sonnet" && !settings.ManualChapters, "Legacy settings");
        var cli = ChapterClient.WslArgs(target);
        Check(cli[^3].Contains("claude -p") && cli[^1] == "sonnet", "Claude arguments");
        settings.ChapterProvider = ChapterProvider.Codex;
        settings.CodexModel = "custom-v1";
        settings.WslDistro = "Ubuntu";
        var codex = ChapterClient.WslArgs(ChapterTarget.From(settings));
        Check(codex[1] == "Ubuntu" && codex[^3].Contains("codex exec") && codex[^1] == "custom-v1", "Codex args");
        Reject(() => ChapterClient.WslArgs(target with { Model = "unsafe; exit" }));
        Reject(() => ChapterClient.WslArgs(target with { Distro = "--help" }));
        var api = new ChapterTarget(ChapterProvider.OpenRouter, "org/model:free", ChapterTarget.Router, "");
        Reject(() => (api with { Endpoint = "https://example.test/api" }).Validate());
        (api with { Model = "~vendor/latest" }).Validate();
        var custom = api with { Provider = ChapterProvider.CustomApi };
        foreach (var url in new[] { "https://a@b/api", "https://host/path?key=abc", "file:///C:/test", "http://example.test/api" })
            Reject(() => (custom with { Endpoint = url }).Validate());
        (custom with { Endpoint = "http://127.0.0.1:8080/v1/chat/completions" }).Validate();
        using var client = new HttpClient(new Stub());
        var result = await ChapterClient.Api(api, "Dati fittizi", "test-token", default, client);
        var parsed = ChapterClient.Parse(result);
        var chapters = Chapters.Validate(parsed, TimeSpan.FromMinutes(4));
        Check(chapters.Count == 2 && chapters[1].Start == TimeSpan.FromMinutes(2), "Response");
        Reject(() => ChapterClient.Parse("not JSON"));
        Reject(() => Chapters.Validate([("0:00","a"),("0:00","b")], TimeSpan.FromMinutes(3)));
        var fault = new HttpClient(new Stub(true));
        try { await ChapterClient.Api(api, "Dati fittizi", "test-token", default, fault); throw new Exception("HTTP error ignored"); }
        catch (HttpRequestException e) { Check(!e.Message.Contains("sensitive") && e.Message.Contains("401"), "Error redaction"); }
        Console.WriteLine("Provider routing, settings, request schema, response validation and redaction passed.");
    }

    sealed class Stub(bool error = false) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Check(req.Method == HttpMethod.Post && req.RequestUri!.AbsoluteUri == ChapterTarget.Router, "URL");
            Check(req.Headers.Authorization?.ToString() == "Bearer test-token", "Auth header");
            using var json = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            var body = json.RootElement;
            Check(body.GetProperty("model").GetString() == "org/model:free" &&
                body.GetProperty("messages")[0].GetProperty("content").GetString() == "Dati fittizi", "Payload");
            var payload = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = Answer } } } });
            return new HttpResponseMessage(error ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
                { Content = new StringContent(error ? "sensitive" : payload, Encoding.UTF8, "application/json") };
        }
    }

    public static async Task Components()
    {
        // Only a unique, temporary test entry is touched in Credential Manager.
        var addr = new Uri($"https://example.invalid/{Guid.NewGuid():N}");
        try
        {
            ChapterKeys.Set(addr, "fake-key");
            Check(ChapterKeys.Read(addr) == "fake-key", "Credential round trip");
            Check(ChapterKeys.Read(new Uri(addr + "/other")) == null, "Credential scope");
        }
        finally { ChapterKeys.Set(addr, ""); }

        foreach (var provider in new[] { ChapterProvider.ClaudeCode, ChapterProvider.Codex })
        {
            var target = new ChapterTarget(provider, "model-test", "", "");
            var cmd = ChapterClient.WslArgs(target);
            // Exercise WSL quoting and stdin without calling any paid inference service.
            cmd[^3] = "claude(){ printf 'claude:%s\\n' \"$*\"; cat; }\ncodex(){ printf 'codex:%s\\n' \"$*\"; cat; }\n" + cmd[^3];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var (code, output, _) = await Runner.RunWithInput(Path.Combine(Environment.SystemDirectory,"wsl.exe"), cmd, "sample α", timeout.Token);
            Check(code == 0 && output.Contains("sample α") && output.Contains("--model model-test") &&
                output.StartsWith(provider == ChapterProvider.Codex ? "codex:" : "claude:"), $"WSL {provider}");
        }
        Console.WriteLine("Windows credential storage and both WSL stdin paths passed.");
        using var catalogTime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var catalog = await ChapterClient.RouterModels(catalogTime.Token);
        Check(catalog.Length > 0, "Empty catalog");
        Console.WriteLine($"OpenRouter public catalog: {catalog.Length} models");
    }
}
