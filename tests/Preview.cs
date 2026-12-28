using MediaDownloader;
static class Preview {
    public static void Check(string dir) {
        var t = new Thread(() => {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            foreach (var language in new[] { "en", "it" }) {
                Strings.Italian = language == "it";
                Store.Settings = new Settings { ChapterProvider=ChapterProvider.OpenRouter, OpenRouterModel="openai/gpt-4.1-mini" };
                using var f = new SettingsForm(null!, new ChannelWatcher(new JobQueue(new SynchronizationContext())));
                f.StartPosition=FormStartPosition.Manual;
                f.Location=new Point(-16000,-16000);
                f.ShowInTaskbar=false;
                f.Show();
                f.SelectTab(3);
                Application.DoEvents();
                var tabs=f.Controls.OfType<TabControl>().Single();
                var panel=tabs.TabPages[3].Controls.OfType<TableLayoutPanel>().Single();
                var combos=panel.Controls.OfType<ComboBox>().ToList();
                if (combos[0].SelectedIndex!=2 || combos[1].Text!="openai/gpt-4.1-mini") throw new Exception("OpenRouter settings");
                var rect=new Rectangle(0,0,tabs.Width,tabs.Height);
                using var image=new Bitmap(tabs.Width,tabs.Height);
                tabs.DrawToBitmap(image,rect);
                image.Save(Path.Combine(dir,$"chapters-{language}.png"));
                combos[0].SelectedIndex=1;
                combos[1].Text="test-model";
                combos[0].SelectedIndex=2;
                if(combos[1].Text!="openai/gpt-4.1-mini") throw new Exception("provider switched models");
                f.Close();
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
    }
}
