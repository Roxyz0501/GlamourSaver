using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GlamourSaver.Models;
using GlamourSaver.Services;
using Roxyz0501.Dalamud.CommonUi;

namespace GlamourSaver.Windows;

public sealed class PluginUi : IDisposable
{
    private readonly Configuration configuration;
    private readonly IGameGui gameGui;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly CoordinateReader reader;
    private readonly ScreenCaptureService capture;
    private readonly DiscordWebhookService discord;
    private readonly LocalizationService localization;
    private readonly StandardPluginCommands commandsTab = new(
        new PluginCommand(Plugin.Command, new InfoText(
            "Open the Glamour Saver settings.",
            "Glamour Saverの設定画面を開きます。",
            "Öffnet die Einstellungen von Glamour Saver.",
            "Ouvre les paramètres de Glamour Saver.",
            "Glamour Saver 설정 창을 엽니다.",
            "打开 Glamour Saver 设置窗口。",
            "開啟 Glamour Saver 設定視窗。")));
    private readonly ConfigurationStore<Configuration> store;
    private readonly OwnedOperation operation = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> completions = new();

    private bool settingsOpen;
    private bool inspectWasVisible;
    private FFXIVClientStructs.FFXIV.Common.Math.Bounds frameBounds;
    private CoordinateReader.EquipmentStatus? frameStatus;
    private (int Width, int Height, CoordinateReader.EquipmentStatus State, DisplayLanguage Language,
        System.Globalization.CultureInfo Culture) detectionKey;
    private string? detectionText;
    private bool positionEditing;
    private int draftButtonOffsetX;
    private int draftButtonOffsetY;
    private int posting;
    private string status = string.Empty;
    private string? lastPersistenceNotice;
    private volatile bool disposed;

    public PluginUi(
        Configuration configuration,
        IGameGui gameGui,
        IChatGui chat,
        IPluginLog log,
        CoordinateReader reader,
        ScreenCaptureService capture,
        DiscordWebhookService discord,
        LocalizationService localization,
        ConfigurationStore<Configuration> store)
    {
        this.configuration = configuration;
        this.gameGui = gameGui;
        this.chat = chat;
        this.log = log;
        this.reader = reader;
        this.capture = capture;
        this.discord = discord;
        this.localization = localization;
        this.store = store;
    }

    public void OpenSettings() => settingsOpen = true;

    public void Draw()
    {
        if (disposed) return;
        if (store.Notice != lastPersistenceNotice)
        {
            lastPersistenceNotice = store.Notice;
            if (lastPersistenceNotice is not null)
                chat.Print($"[Glamour Saver] {localization.Text(lastPersistenceNotice)}");
        }
        while (completions.TryDequeue(out var completion)) completion();
        DrawCaptureButton();
        DrawSettings();
    }

    private unsafe void DrawCaptureButton()
    {
        var inspectVisible = TryGetInspectAddon(out _, out var bounds);
        frameBounds = bounds;
        frameStatus = null;
        if (!inspectVisible)
        {
            if (positionEditing)
            {
                CancelPositionEditing(T(
                    "Position editing was canceled because the Examine window was closed.",
                    "「調べる」画面が閉じられたため、位置変更をキャンセルしました。"));
            }
            else if (inspectWasVisible)
                status = string.Empty;
            inspectWasVisible = false;
            return;
        }
        inspectWasVisible = true;

        var offsetX = positionEditing ? draftButtonOffsetX : configuration.ButtonOffsetX;
        var offsetY = positionEditing ? draftButtonOffsetY : configuration.ButtonOffsetY;
        var position = CalculateButtonPosition(bounds, offsetX, offsetY);
        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(0.92f);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar
                                       | ImGuiWindowFlags.NoResize
                                       | ImGuiWindowFlags.NoMove
                                       | ImGuiWindowFlags.AlwaysAutoResize
                                       | ImGuiWindowFlags.NoSavedSettings
                                       | ImGuiWindowFlags.NoFocusOnAppearing;
        if (!ImGui.Begin("SendDiscord###GlamourSaverCapture", flags))
        {
            ImGui.End();
            return;
        }

        if (positionEditing)
        {
            ImGui.Button("SendDiscord##PositionPreview");
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                var delta = ImGui.GetIO().MouseDelta;
                draftButtonOffsetX = Math.Clamp(draftButtonOffsetX + (int)MathF.Round(delta.X), -1000, 1000);
                draftButtonOffsetY = Math.Clamp(draftButtonOffsetY + (int)MathF.Round(delta.Y), -1000, 1000);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(T("Drag to change the position", "ドラッグして位置を変更"));
        }
        else
        {
            var busy = Volatile.Read(ref posting) != 0 || operation.Busy;
            var state = reader.GetStatus(firstOnly: !settingsOpen);
            if (settingsOpen) frameStatus = state;
            var dataReady = state.Ready;
            if (busy || !dataReady)
                ImGui.BeginDisabled();
            var buttonLabel = busy
                ? T("Sending...", "送信中...")
                : dataReady ? "SendDiscord" : T("Loading...", "読み込み中...");
            if (ImGui.Button(buttonLabel))
                BeginPost(bounds);
            if (busy || !dataReady)
                ImGui.EndDisabled();

            if (!dataReady)
            {
                ImGui.Separator();
                ImGui.TextDisabled(reader.Describe(state));
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                ImGui.Separator();
                ImGui.TextWrapped(status);
            }
        }
        ImGui.End();
    }

    private unsafe void DrawSettings()
    {
        if (!settingsOpen)
            return;

        ImGui.SetNextWindowSize(new Vector2(780, 620), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin(T(
                "Glamour Saver Settings###GlamourSaverSettings",
                "Glamour Saver 設定###GlamourSaverSettings"), ref settingsOpen))
        {
            ImGui.End();
            return;
        }

        if (ImGui.BeginTabBar("##GlamourSaverTabs"))
        {
            StandardPluginTabs.DrawStandardTrailingTabs(
                T("Settings", "設定"),
                "SettingsTab",
                DrawGeneralSettings,
                T("Language settings", "言語設定"),
                DrawLanguageSettings,
                T("Support", "支援"),
                DrawSupportTab,
                infoLabel: StandardPluginInfo.Title(localization.LanguageCode),
                drawInfo: null, // No required or feature-specific external plugin dependencies.
                commandsLabel: StandardPluginCommands.Title(localization.LanguageCode),
                drawCommands: DrawCommands);

            ImGui.EndTabBar();
        }
        ImGui.End();
    }

    private void DrawCommands() => commandsTab.Draw(localization.LanguageCode);

    private unsafe void DrawGeneralSettings()
    {
        ImGui.TextWrapped(localization.Text("Settings autosave every 60 seconds when changed, and on logout or shutdown. Backups may contain the Webhook URL."));
        if (store.Notice is { } notice)
        {
            ImGui.TextWrapped(localization.Text(notice));
            if (store.FailureKind is { } failure) ImGui.TextUnformatted(failure);
            if (store.CanRetry && ImGui.Button(localization.Text("Retry saving"))) store.Retry();
        }
        ImGui.TextUnformatted(T("Discord Webhook URL", "Discord Webhook URL"));
        var webhook = configuration.DiscordWebhookUrl;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##GlamourSaverWebhook", ref webhook, 2048, ImGuiInputTextFlags.Password))
        {
            store.Change(c => c.DiscordWebhookUrl = webhook);
        }
        ImGui.TextDisabled(T(
            "Only https://discord.com/api/webhooks/... URLs are accepted.",
            "https://discord.com/api/webhooks/... のURLだけを受け付けます。"));
        ImGui.TextDisabled(T(
            "The URL is stored as plain text in the Dalamud Glamour Saver config, but is never written to logs or message content.",
            "URLはDalamudのGlamour Saver設定ファイルへ平文で保存され、ログや投稿本文には出力しません。"));

        var webhookMissing = string.IsNullOrWhiteSpace(configuration.DiscordWebhookUrl);
        if (webhookMissing)
            ImGui.BeginDisabled();
        if (ImGui.Button(T("Delete saved Webhook URL", "保存済みWebhook URLを削除")))
        {
            store.Change(c => c.DiscordWebhookUrl = string.Empty);
            status = localization.Text("Webhook URL cleared. Autosave is pending; older backups may still contain it.");
        }
        if (webhookMissing)
            ImGui.EndDisabled();

        var includeSlots = configuration.IncludeSlotNames;
        if (ImGui.Checkbox(T("Include equipment slot names", "装備部位名も投稿する"), ref includeSlots))
        {
            store.Change(c => c.IncludeSlotNames = includeSlots);
        }

        ImGui.BeginDisabled(operation.Busy);
        if (ImGui.Button(T("Test Webhook connection", "Webhook接続テスト")))
            operation.Start(TestWebhookAsync);
        ImGui.SameLine();
        if (ImGui.Button(T("Apply bundled icon to Webhook", "作成したアイコンをWebhookへ適用")))
            operation.Start(ApplyWebhookIconAsync);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextWrapped(status);

        ImGui.Separator();
        ImGui.TextColored(new Vector4(1.00f, 0.68f, 0.25f, 1f),
            T("Data sent to Discord", "Discordへ送信する内容"));
        ImGui.BulletText(T("Target character name", "対象キャラクター名"));
        ImGui.BulletText(T(
            "PNG crop of the Examine window",
            "「調べる」画面を切り出したPNG画像"));
        ImGui.BulletText(T(
            "Equipment slot names (optional), item names, and Eorzea Database search links",
            "各装備の部位名（設定で省略可能）、アイテム名、エオルゼアデータベース検索リンク"));
        ImGui.TextWrapped(T(
            "Data is sent only when you explicitly press SendDiscord. Nothing is sent automatically.",
            "送信は、ユーザーが「SendDiscord」を明示的に押した場合だけ実行します。自動送信は行いません。"));

        ImGui.Separator();
        ImGui.TextUnformatted(T("SendDiscord button position", "SendDiscordボタンの位置"));
        if (ImGui.Button(positionEditing
                ? T("Cancel", "キャンセル")
                : T("Change button position", "ボタンの位置を変更")))
        {
            if (positionEditing)
            {
                CancelPositionEditing(T("Position editing was canceled.", "位置変更をキャンセルしました。"));
            }
            else if (!TryGetInspectAddon(out _, out _))
            {
                status = T(
                    "Open the Examine window before changing the button position.",
                    "位置を変更するには、先に「調べる」画面を表示してください。");
            }
            else
            {
                draftButtonOffsetX = configuration.ButtonOffsetX;
                draftButtonOffsetY = configuration.ButtonOffsetY;
                positionEditing = true;
                status = T(
                    "Drag the SendDiscord button next to the Examine window, then press Save position.",
                    "「調べる」画面上のSendDiscordボタンをドラッグし、「位置を保存」を押してください。");
            }
        }
        ImGui.SameLine();
        var savePositionDisabled = !positionEditing;
        if (savePositionDisabled)
            ImGui.BeginDisabled();
        if (ImGui.Button(T("Save position", "位置を保存")))
        {
            if (!TryGetInspectAddon(out _, out _))
            {
                CancelPositionEditing(T(
                    "Position editing was canceled because the Examine window was closed.",
                    "「調べる」画面が閉じられたため、位置変更をキャンセルしました。"));
            }
            else
            {
                store.Change(c => { c.ButtonOffsetX = draftButtonOffsetX; c.ButtonOffsetY = draftButtonOffsetY; });
                store.Flush(); // Explicit Save position confirmation keeps its durability boundary.
                positionEditing = false;
                status = store.Notice is { } saveNotice ? localization.Text(saveNotice)
                    : T("The SendDiscord button position was saved.", "SendDiscordボタンの位置を保存しました。");
            }
        }
        if (savePositionDisabled)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(T("Reset to default", "位置をデフォルトへ戻す")))
        {
            if (positionEditing)
            {
                draftButtonOffsetX = 0;
                draftButtonOffsetY = 0;
                status = T(
                    "The preview was reset to the default position. Press Save position to confirm.",
                    "プレビュー位置をデフォルトへ戻しました。「位置を保存」で確定してください。");
            }
            else
            {
                store.Change(c => { c.ButtonOffsetX = 0; c.ButtonOffsetY = 0; });
                status = T(
                    "The SendDiscord button was reset to its default position.",
                    "SendDiscordボタンの位置をデフォルトへ戻しました。");
            }
        }
        ImGui.TextDisabled(positionEditing
            ? T(
                "Drag the preview button next to the Examine window to choose its position.",
                "「調べる」画面上のプレビューボタンをドラッグして位置を決めてください。")
            : T(
                "The button can be dragged only while position editing is active.",
                "位置変更中だけ、「調べる」画面上のボタンをドラッグできます。"));

        ImGui.Separator();
        ImGui.TextWrapped(T(
            "Usage: Right-click another character, open Examine, then press the displayed SendDiscord button.",
            "使い方: 他キャラクターを右クリックして「調べる」を開き、表示された「SendDiscord」を押します。"));
        ImGui.TextDisabled(GetInspectDetectionText());
    }

    private void DrawSupportTab()
    {
        StandardPluginTabs.DrawSupportContent(
            T("Support Roxyz0501's development", "Roxyz0501の開発を支援"),
            T("If you enjoy Glamour Saver, you can optionally support development through Ko-fi. All features remain available whether or not you contribute.",
                "Glamour Saverを気に入っていただけた場合、Ko-fiから任意で開発を支援できます。支援の有無で機能が変わることはありません。"),
            T("Recipient: Roxyz0501", "支援先: Roxyz0501"),
            T("Support Roxyz0501 on Ko-fi", "Ko-fiでRoxyz0501を支援する"));
    }

    private void DrawLanguageSettings()
    {
        var changed = StandardPluginTabs.DrawLanguageSelector(
            T("Display language", "表示言語"),
            T("The initial language follows the game client once. Your selection is then kept until you change it.",
                "初回のみゲームクライアント言語から選択し、その後はここで選んだ言語を維持します。"),
            localization.LanguageCode);
        if (changed is not null && LocalizationService.TryFromCode(changed, out var language))
        {
            store.Change(c => c.DisplayLanguage = language);
            status = string.Empty;
        }
    }

    private void BeginPost(FFXIVClientStructs.FFXIV.Common.Math.Bounds bounds)
    {
        if (disposed || operation.Busy) return;
        if (Interlocked.CompareExchange(ref posting, 1, 0) != 0)
            return;

        try
        {
            if (!DiscordWebhookService.IsValidWebhook(configuration.DiscordWebhookUrl))
                throw new InvalidOperationException(T(
                    "Configure a Discord Webhook URL with /glamoursaver first.",
                    "先に /glamoursaver でDiscord Webhook URLを設定してください。"));

            var snapshot = reader.Read() ?? throw new InvalidOperationException(T(
                "The character's glamour could not be read.",
                "キャラクターのコーディネートを取得できませんでした。"));
            if (snapshot.Items.Count == 0)
                throw new InvalidOperationException(T(
                    "Appearance data is not ready. Open the Coordinate view and try again.",
                    "見た目装備がまだ読み込まれていません。コーディネート画面を開いてから再度お試しください。"));

            var region = ToScreenRegion(bounds, configuration.CapturePadding);
            var pixels = capture.CapturePixels(region);
            status = T("Sending to Discord...", "Discordへ送信中...");
            if (!operation.Start(token => PostAsync(snapshot, pixels, region, token)))
                Interlocked.Exchange(ref posting, 0);
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref posting, 0);
            status = ex.Message;
            chat.PrintError($"[Glamour Saver] {ex.Message}");
            log.Error(ex, "ミラプリ取得処理に失敗しました");
        }
    }

    private async Task PostAsync(CoordinateSnapshot snapshot, byte[] pixels, ScreenRegion region, CancellationToken cancellationToken)
    {
        try
        {
            var png = await ScreenCaptureService.EncodePngAsync(pixels, region, cancellationToken).ConfigureAwait(false);
            await discord.SendAsync(snapshot, png, cancellationToken).ConfigureAwait(false);
            completions.Enqueue(() =>
            {
                status = localization.Format("Posted {0}'s glamour.", snapshot.CharacterName);
                chat.Print($"[Glamour Saver] {status}");
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // プラグインのアンロード時は通知せず終了する。
        }
        catch (Exception) when (disposed)
        {
            // アンロードと通信完了が競合した場合も通知せず終了する。
        }
        catch (Exception ex)
        {
            completions.Enqueue(() =>
            {
                status = localization.Format("Post failed: {0}", ex.Message);
                chat.PrintError($"[Glamour Saver] {status}");
                log.Error("Discord post failed.");
            });
        }
        finally
        {
            Interlocked.Exchange(ref posting, 0);
        }
    }

    private async Task TestWebhookAsync(CancellationToken cancellationToken)
    {
        try
        {
            status = T("Testing connection...", "接続テスト中...");
            await discord.TestAsync(cancellationToken).ConfigureAwait(false);
            status = T("Connection test succeeded.", "接続テストに成功しました。");
        }
        catch (OperationCanceledException) when (disposed)
        {
        }
        catch (Exception) when (disposed)
        {
        }
        catch (Exception ex)
        {
            status = localization.Format("Connection test failed: {0}", ex.Message);
            log.Warning(ex, "Discord Webhook接続テストに失敗しました");
        }
    }

    private async Task ApplyWebhookIconAsync(CancellationToken cancellationToken)
    {
        try
        {
            status = T("Applying the Webhook icon...", "Webhookアイコンを適用中...");
            await discord.ApplyIconAsync(cancellationToken).ConfigureAwait(false);
            status = T(
                "Applied the Glamour Saver icon to the Webhook.",
                "WebhookアイコンをGlamour Saverへ適用しました。");
        }
        catch (OperationCanceledException) when (disposed)
        {
        }
        catch (Exception) when (disposed)
        {
        }
        catch (Exception ex)
        {
            status = localization.Format("Failed to apply icon: {0}", ex.Message);
            log.Warning(ex, "Discord Webhookアイコンの適用に失敗しました");
        }
    }

    private unsafe bool TryGetInspectAddon(out AtkUnitBase* addon, out FFXIVClientStructs.FFXIV.Common.Math.Bounds bounds)
    {
        addon = null;
        bounds = default;
        var addonPtr = gameGui.GetAddonByName("CharacterInspect", 1);
        addon = (AtkUnitBase*)addonPtr.Address;
        if (addon == null || !addon->IsVisible)
            return false;
        FFXIVClientStructs.FFXIV.Common.Math.Bounds localBounds;
        addon->GetWindowBounds(&localBounds);
        bounds = localBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            var width = (int)MathF.Round(addon->GetScaledWidth(true));
            var height = (int)MathF.Round(addon->GetScaledHeight(true));
            bounds.Pos1.X = addon->X;
            bounds.Pos1.Y = addon->Y;
            bounds.Pos2.X = addon->X + width;
            bounds.Pos2.Y = addon->Y + height;
        }
        return bounds.Width > 0 && bounds.Height > 0;
    }

    private string GetInspectDetectionText()
    {
        if (!inspectWasVisible)
            return T(
                "Window detection: CharacterInspect is not currently visible.",
                "画面検出: CharacterInspectは現在表示されていません。");
        var state = frameStatus ?? reader.GetStatus(firstOnly: false);
        return FormatDetection(frameBounds.Width, frameBounds.Height, state);
    }

    private string FormatDetection(int width, int height, CoordinateReader.EquipmentStatus state)
    {
        var key = (width, height, state, localization.ResolvedLanguage, System.Globalization.CultureInfo.CurrentCulture);
        if (detectionText is null || detectionKey != key)
        {
            detectionText = localization.Format("Window detected: CharacterInspect ({0}x{1}) / {2}",
                width, height, reader.Describe(state));
            detectionKey = key;
        }
        return detectionText;
    }

    private Vector2 CalculateButtonPosition(
        FFXIVClientStructs.FFXIV.Common.Math.Bounds bounds,
        int offsetX,
        int offsetY)
    {
        const float estimatedWidth = 230;
        var displaySize = ImGui.GetIO().DisplaySize;
        var x = bounds.Pos2.X + 8f;
        if (x + estimatedWidth > displaySize.X - 8)
            x = bounds.Pos1.X - estimatedWidth - 8;
        x += offsetX;
        var y = bounds.Pos1.Y + 42f + offsetY;
        x = Math.Clamp(x, 8, Math.Max(8, displaySize.X - estimatedWidth - 8));
        y = Math.Clamp(y, 8, Math.Max(8, displaySize.Y - 100f));
        return new Vector2(x, y);
    }

    private void CancelPositionEditing(string message)
    {
        positionEditing = false;
        draftButtonOffsetX = configuration.ButtonOffsetX;
        draftButtonOffsetY = configuration.ButtonOffsetY;
        status = message;
    }

    private string T(string english, string japanese)
        => localization.Text(english, japanese);

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try { operation.Dispose(); }
        finally
        {
            completions.Clear();
            discord.Dispose();
        }
    }

    private static ScreenRegion ToScreenRegion(FFXIVClientStructs.FFXIV.Common.Math.Bounds bounds, int padding)
    {
        var hwnd = Process.GetCurrentProcess().MainWindowHandle;
        var origin = new NativePoint();
        ClientToScreen(hwnd, ref origin);
        padding = Math.Clamp(padding, 0, 20);
        return new ScreenRegion(
            origin.X + bounds.Pos1.X - padding,
            origin.Y + bounds.Pos1.Y - padding,
            bounds.Width + (padding * 2),
            bounds.Height + (padding * 2));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);
}
