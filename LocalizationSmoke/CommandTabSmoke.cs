using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using GlamourSaver;
using GlamourSaver.Services;
using GlamourSaver.Windows;

// Exercise the actual settings window in a private ImGui context. No OS input or clipboard.
internal static unsafe class CommandTabSmoke
{
    private static readonly List<string?> Writes = [];

    [UnmanagedCallersOnly]
    private static void Capture(void* _, byte* text) => Writes.Add(Marshal.PtrToStringUTF8((nint)text));

    public static void Run(string path)
    {
        using var store = new ConfigurationStore<Configuration>(path);
        var config = store.Value;
        config.DisplayLanguage = DisplayLanguage.English;
        var language = new LocalizationService(config);
        using var ui = new PluginUi(config, null!, null!, null!, null!, null!,
            new DiscordWebhookService(config, language), language, store);
        ui.OpenSettings();
        var draw = typeof(PluginUi).GetMethod("DrawSettings", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateDelegate<Action>(ui);
        var ctx = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.GetClipboardTextFn = null;
            io.SetClipboardTextFn = (delegate* unmanaged<void*, byte*, void>)&Capture;
            io.DisplaySize = new Vector2(1280, 900);
            io.DeltaTime = 1f / 60;
            io.Fonts.AddFontDefault();
            if (!io.Fonts.Build()) throw new Exception("Font atlas");
            void Frame(bool log = false)
            {
                ImGui.NewFrame();
                if (log) ImGui.LogToClipboard();
                draw();
                if (log) ImGui.LogFinish();
                ImGui.Render();
            }
            void Click(float x, float y)
            {
                io.AddMousePosEvent(x, y);
                Frame();
                io.AddMouseButtonEvent(0, true);
                Frame();
                io.AddMouseButtonEvent(0, false);
                Frame();
                Frame();
            }
            Frame();
            Frame();
            if (ctx.TabBars.Buf.Size != 1) throw new Exception("Tab bar missing");
            var bar = ctx.TabBars.Buf.Data[0];
            if (bar.Tabs.Size != 4) throw new Exception("Expected four tabs");
            var commands = bar.Tabs.Data[1];
            Click(bar.BarRect.Min.X + commands.Offset + commands.Width / 2, bar.BarRect.Min.Y + 5);
            if (Writes.Count != 0) throw new Exception("Opening Commands wrote to clipboard");
            foreach (var selected in LocalizationService.SelectionOrder)
            {
                config.DisplayLanguage = selected;
                var (title, effect) = language.LanguageCode switch
                {
                    "ja" => ("コマンド", "設定画面を開きます"),
                    "en" => ("Commands", "Open the Glamour Saver settings"),
                    "de" => ("Befehle", "Öffnet die Einstellungen"),
                    "fr" => ("Commandes", "Ouvre les paramètres"),
                    "ko" => ("명령어", "설정 창을 엽니다"),
                    "zh-Hans" => ("命令", "打开 Glamour Saver 设置窗口"),
                    "zh-Hant" => ("指令", "開啟 Glamour Saver 設定視窗"),
                    _ => throw new Exception($"Unexpected language {selected}")
                };
                Frame();
                Frame(true);
                bar = ctx.TabBars.Buf.Data[0];
                string Tab(int i) => Marshal.PtrToStringUTF8((nint)(bar.TabsNames.Buf.Data + bar.Tabs.Data[i].NameOffset))!;
                if (bar.Tabs.Size != 4 || bar.SelectedTabId != commands.ID ||
                    !Tab(0).EndsWith("###SettingsTab") || Tab(1) != title + "###PluginCommandReference" ||
                    !Tab(2).EndsWith("###LanguageSettings") || !Tab(3).EndsWith("###Support"))
                    throw new Exception($"Tab order or selection in {selected}");
                if (ctx.Tables.Buf.Size != 1 || ctx.Tables.Buf.Data[0].ColumnsCount != 3)
                    throw new Exception("Expected one table with no subcommand column");
                var table = ctx.Tables.Buf.Data[0];
                // LogToClipboard uses the same private callback. Clear its output before testing a click.
                var log = Writes.Single()!;
                if (!log.Contains("| /glamoursaver |") || !log.Contains(effect))
                    throw new Exception($"Missing command or translation in {selected}");
                Writes.Clear();
                Click(table.Columns.Data[2].WorkMinX + 6, table.RowPosY1 + 7);
                if (Writes.Single() != "/glamoursaver") throw new Exception($"Clipboard in {selected}");
                Writes.Clear();
                Console.WriteLine($"{selected} — {title}, translated effect, three columns and exact copy passed.");
            }
        }
        finally { ImGui.DestroyContext(ctx); }
    }
}
