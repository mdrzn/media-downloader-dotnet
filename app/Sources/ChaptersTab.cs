namespace MediaDownloader;

sealed partial class SettingsForm
{
    readonly ComboBox provider = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox chapterModel = new() { DropDownStyle = ComboBoxStyle.DropDown, MaxDropDownItems = 12, IntegralHeight = false, DropDownHeight = 250 };
    readonly TextBox distro = new(), endpoint = new(), apiKey = new() { UseSystemPasswordChar = true };
    readonly CheckBox removeKey = new() { AutoSize = true, Text = L("Remove saved key on save") };
    readonly Button getModels = new() { AutoSize = true, Text = L("Load models") };
    readonly Label chapterTip = Ui.Note("");
    readonly string[] chapterModels = new string[4];
    int previous = -1;

    TabPage ChaptersTab()
    {
        var g = Ui.Grid(3);
        Ui.Full(g, Ui.Heading(L("Topic chapters")));
        Ui.Full(g, Ui.Note(L("When enabled for a channel or download, the selected provider receives transcript text with timestamps. API usage may cost money.")));
        provider.Items.AddRange(["Claude Code (WSL)", "Codex (WSL)", L("OpenRouter (recommended API)"), L("Custom API (OpenAI compatible)")]);
        Ui.Row(g, L("Provider"), provider);
        Ui.Row(g, L("Model ID"), chapterModel, getModels);
        Ui.Row(g, L("WSL distribution"), distro);
        Ui.Row(g, L("Chat completions URL"), endpoint);
        Ui.Row(g, L("API key"), apiKey);
        Ui.Row(g, "", removeKey);
        Ui.Full(g, chapterTip);
        Ui.Full(g, Ui.Note(L("Enable automatic chapters in Channels. For an existing video, choose Add topic chapters from the tray menu.")));

        var s = Store.Settings;
        chapterModels[0] = s.ClaudeModel;
        chapterModels[1] = s.CodexModel;
        chapterModels[2] = s.OpenRouterModel;
        chapterModels[3] = s.ChapterApiModel;
        endpoint.Tag = s.ChapterApiEndpoint;
        endpoint.PlaceholderText = "https://…/v1/chat/completions";
        distro.Text = s.WslDistro;
        distro.PlaceholderText = L("Default distribution");
        provider.SelectedIndexChanged += (_, _) => SwitchProvider();
        endpoint.TextChanged += (_, _) => ResetSecret();
        removeKey.CheckedChanged += (_, _) => apiKey.Enabled = provider.SelectedIndex >= 2 && !removeKey.Checked;
        getModels.Click += async (_, _) => await LoadModels();
        provider.SelectedIndex = Enum.IsDefined(s.ChapterProvider) ? (int)s.ChapterProvider : 0;
        return Page(L("Chapters"), g);
    }

    void SwitchProvider()
    {
        int i = provider.SelectedIndex;
        if (previous >= 0) chapterModels[previous] = chapterModel.Text.Trim();
        if (previous == 3) endpoint.Tag = endpoint.Text;
        previous = i;
        getModels.Enabled = i == 2;
        distro.Enabled = i < 2;
        endpoint.Enabled = i == 3;
        endpoint.Text = i == 2 ? ChapterTarget.Router : i == 3 ? (string?)endpoint.Tag ?? "" : "";
        chapterModel.Items.Clear();
        if (i == 0) chapterModel.Items.AddRange(["sonnet", "opus", "haiku"]);
        chapterModel.Text = chapterModels[i];
        chapterModel.Enabled = i != 0 || Store.Settings.ChaptersCommand == ChapterTarget.DefaultClaude;
        chapterTip.Text = i switch {
            0 when !chapterModel.Enabled => L("Using your custom chapters_command from config.json."),
            0 or 1 => L("Sign in to the CLI inside WSL. Leave the model empty to use its default."),
            2 => L("Load the OpenRouter catalog or enter a model ID. Keys are saved in Windows Credential Manager."),
            _ => L("Enter the full endpoint and model ID. The key is optional for local servers and is saved per URL.")
        };
        ResetSecret();
    }

    void ResetSecret()
    {
        apiKey.Clear();
        removeKey.Checked = false;
        int i = provider.SelectedIndex;
        apiKey.Enabled = i >= 2;
        removeKey.Enabled = false;
        apiKey.PlaceholderText = "";
        if (i < 2 || Store.Demo) return;
        try
        {
            var address = new ChapterTarget((ChapterProvider)i, "", endpoint.Text.Trim(), "").Address();
            if (ChapterKeys.Read(address) != null)
            {
                removeKey.Enabled = true;
                apiKey.PlaceholderText = L("Saved • enter a new key to replace it");
            }
        }
        catch (ArgumentException) { } // URL still being typed
        catch (System.ComponentModel.Win32Exception) { apiKey.PlaceholderText = L("Credential Manager unavailable"); }
    }

    async Task LoadModels()
    {
        getModels.Enabled = false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var models = await ChapterClient.RouterModels(cts.Token);
            if (IsDisposed || provider.SelectedIndex != 2) return;
            var typed = chapterModel.Text;
            chapterModel.Items.Clear();
            chapterModel.Items.AddRange(models);
            chapterModel.Text = typed;
            chapterModel.DroppedDown = true;
        }
        catch (Exception)
        {
            if (!IsDisposed && provider.SelectedIndex == 2)
                chapterTip.Text = L("Could not load the model catalog. Enter a model ID manually.");
        }
        finally { if (!IsDisposed) getModels.Enabled = provider.SelectedIndex == 2; }
    }

    bool SaveChapters(Settings s)
    {
        try
        {
            int i = provider.SelectedIndex;
            var target = new ChapterTarget((ChapterProvider)i, chapterModel.Text.Trim(), endpoint.Text.Trim(), distro.Text.Trim());
            target.Validate();
            if (target.Api)
            {
                var address = target.Address();
                string key = apiKey.Text.Trim();
                if (i == 2 && key == "" && !removeKey.Checked && s.ChapterProvider != ChapterProvider.OpenRouter && ChapterKeys.Read(address) == null)
                    throw new ArgumentException(L("Add an OpenRouter API key in Settings → Chapters."));
                if (removeKey.Checked || key != "") ChapterKeys.Set(address, removeKey.Checked ? "" : key);
            }
            chapterModels[i] = target.Model;
            s.ChapterProvider = target.Provider;
            s.WslDistro = target.Distro;
            s.ClaudeModel = chapterModels[0];
            s.CodexModel = chapterModels[1];
            s.OpenRouterModel = chapterModels[2];
            s.ChapterApiModel = chapterModels[3];
            s.ChapterApiEndpoint = i == 3 ? target.Endpoint : ((string?)endpoint.Tag ?? "").Trim();
            return true;
        }
        catch (Exception ex)
        {
            tabs.SelectedIndex = 3;
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }
}
