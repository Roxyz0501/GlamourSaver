using System;
using System.Linq;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;

namespace Roxyz0501.Dalamud.CommonUi;

/// <summary>One literal slash command and its ordered subcommand tokens. Arguments may include quotes or spaces.</summary>
internal sealed class PluginCommand
{
    public PluginCommand(string command, InfoText description, string[]? subcommands = null, string? arguments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        Description = description;
        Cells = [command.Trim(), .. (subcommands ?? []).Select(token =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(token);
            return token.Trim();
        })];
        // Arguments belong to the last command token, even for plugins that have no subcommands.
        if (!string.IsNullOrWhiteSpace(arguments))
            Cells[^1] += " " + arguments.Trim();
        ClipboardText = string.Join(" ", Cells);
    }

    internal string[] Cells { get; }
    public InfoText Description { get; }
    public string ClipboardText { get; }
}

/// <summary>Create once with the plugin's own command definitions. InfoText is shared with StandardPluginInfo.</summary>
internal sealed class StandardPluginCommands(params PluginCommand[] commands)
{
    private static readonly InfoText TitleText = new("Commands", "コマンド", "Befehle", "Commandes", "명령어", "命令", "指令");
    private static readonly InfoText CommandText = new("Command", "コマンド", "Befehl", "Commande", "명령어", "命令", "指令");
    private static readonly InfoText SubcommandText = new("Subcommand", "サブコマンド", "Unterbefehl", "Sous-commande", "하위 명령어", "子命令", "子指令");
    private static readonly InfoText DescriptionText = new("Description", "説明", "Beschreibung", "Description", "설명", "说明", "說明");
    private static readonly InfoText CopyText = new("Copy", "コピー", "Kopieren", "Copier", "복사", "复制", "複製");
    private static readonly InfoText CopyHelp = new("Copy command", "コマンドをコピー", "Befehl kopieren", "Copier la commande", "명령어 복사", "复制命令", "複製指令");
    private static readonly InfoText EmptyText = new("This plugin has no commands.", "このプラグインにコマンドはありません。",
        "Dieses Plugin hat keine Befehle.", "Ce plugin ne propose aucune commande.", "이 플러그인에는 명령어가 없습니다.",
        "此插件没有命令。", "此外掛程式沒有指令。");

    private readonly string[] syntaxHeaders = new string[commands.Length == 0 ? 0 : commands.Max(row => row.Cells.Length)];
    private readonly float[] syntaxWidths = new float[commands.Length == 0 ? 0 : commands.Max(row => row.Cells.Length)];
    private string? layoutLanguage;
    private ImFontPtr layoutFont;
    private float layoutFontSize;

    public static string Title(string code) => TitleText.Get(code);

    /// <summary>Include this text when building a custom font atlas for the specified language.</summary>
    public string GetFontText(string code)
    {
        var text = new StringBuilder("0123456789 ");
        text.Append(Title(code)).Append(CommandText.Get(code)).Append(SubcommandText.Get(code))
            .Append(DescriptionText.Get(code)).Append(CopyText.Get(code)).Append(CopyHelp.Get(code)).Append(EmptyText.Get(code));
        foreach (var row in commands)
            text.Append(row.ClipboardText).Append(row.Description.Get(code));
        return text.ToString();
    }

    public void Draw(string code)
    {
        if (commands.Length == 0)
        {
            ImGui.TextWrapped(EmptyText.Get(code));
            return;
        }

        PrepareLayout(code);
        float em = layoutFontSize;
        float copyWidth = MathF.Max(em * 1.6f, ImGui.CalcTextSize(CopyText.Get(code)).X);
        int columnCount = syntaxHeaders.Length + 2;
        float padding = ImGui.GetStyle().CellPadding.X * 2 + 1;
        float minimumWidth = syntaxWidths.Sum() + copyWidth + em * 12 + padding * columnCount;
        float tableWidth = MathF.Max(minimumWidth, ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ScrollbarSize);
        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX |
                                      ImGuiTableFlags.ScrollY | ImGuiTableFlags.NoSavedSettings;
        if (!ImGui.BeginTable("###PluginCommandsTable", columnCount, flags, Vector2.Zero, tableWidth))
            return;
        try
        {
            for (int i = 0; i < syntaxHeaders.Length; i++)
                ImGui.TableSetupColumn(syntaxHeaders[i], ImGuiTableColumnFlags.WidthFixed, syntaxWidths[i]);
            ImGui.TableSetupColumn(DescriptionText.Get(code), ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn(CopyText.Get(code), ImGuiTableColumnFlags.WidthFixed, copyWidth);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();

            for (int i = 0; i < commands.Length; i++)
            {
                var row = commands[i];
                ImGui.TableNextRow();
                for (int cell = 0; cell < row.Cells.Length; cell++)
                {
                    ImGui.TableSetColumnIndex(cell);
                    ImGui.TextWrapped(row.Cells[cell]);
                }
                // Wrapped cells contribute row height even when scrolled out horizontally.
                ImGui.TableSetColumnIndex(syntaxHeaders.Length);
                ImGui.TextWrapped(row.Description.Get(code));
                if (ImGui.TableSetColumnIndex(syntaxHeaders.Length + 1))
                {
                    ImGui.PushID(i);
                    try { DrawCopyButton(row.ClipboardText, code); }
                    finally { ImGui.PopID(); }
                }
            }
        }
        finally { ImGui.EndTable(); }
    }

    private void PrepareLayout(string code)
    {
        var font = ImGui.GetFont();
        float size = ImGui.GetFontSize();
        if (layoutLanguage == code && layoutFont.Equals(font) && layoutFontSize == size)
            return;
        layoutLanguage = code;
        layoutFont = font;
        layoutFontSize = size;
        for (int i = 0; i < syntaxHeaders.Length; i++)
        {
            syntaxHeaders[i] = i == 0 ? CommandText.Get(code) : $"{SubcommandText.Get(code)} {i}";
            syntaxWidths[i] = ImGui.CalcTextSize(syntaxHeaders[i]).X;
        }
        foreach (var row in commands)
        {
            for (int i = 0; i < row.Cells.Length; i++)
            {
                float width = MathF.Min(ImGui.CalcTextSize(row.Cells[i]).X, size * 14);
                syntaxWidths[i] = MathF.Max(syntaxWidths[i], width);
            }
        }
    }

    private static void DrawCopyButton(string command, string code)
    {
        float height = ImGui.GetTextLineHeight();
        if (ImGui.Button("###CopyCommand", new Vector2(height * 1.6f, height)))
            ImGui.SetClipboardText(command);

        // Draw overlapping sheets so the symbol works with every plugin's language font.
        var origin = ImGui.GetItemRectMin() + new Vector2(height * .45f, height * .12f);
        var sheet = new Vector2(height * .48f, height * .55f);
        var shift = new Vector2(height * .17f);
        var draw = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(ImGuiCol.Text);
        draw.AddLine(origin, origin + new Vector2(sheet.X, 0), color);
        draw.AddLine(origin, origin + new Vector2(0, sheet.Y), color);
        draw.AddRect(origin + shift, origin + shift + sheet, color);

        if (ImGui.IsItemHovered() || ImGui.IsItemFocused())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(CopyHelp.Get(code));
            ImGui.TextUnformatted(command);
            ImGui.EndTooltip();
        }
    }
}
