using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using GlamourSaver.Models;
using Dalamud.Plugin.Services;

namespace GlamourSaver.Services;

public sealed unsafe class CoordinateReader(
    IDataManager dataManager,
    IPluginLog log,
    LocalizationService localization)
{
    private static readonly string[] EnglishSlotNames =
    [
        "Main Hand", "Off Hand", "Head", "Body", "Hands", "Legs", "Feet",
        "Earrings", "Necklace", "Bracelets", "Right Ring", "Left Ring", "Soul Crystal",
    ];

    // Only numeric display state crosses the native read boundary. No pointer or item is cached.
    public readonly record struct EquipmentStatus(int Count, uint FetchStatus)
    {
        public bool Ready => Count > 0;
    }

    public bool IsReady => GetStatus(firstOnly: true).Ready;

    internal EquipmentStatus GetStatus(bool firstOnly) => Inspect(GetAgent(), firstOnly);

    private static EquipmentStatus Inspect(AgentInspect* agent, bool firstOnly)
    {
        if (agent == null) return new(-1, 0);
        var count = 0;
        for (var i = 0; i < EnglishSlotNames.Length; i++)
        {
            ref readonly var equipped = ref agent->Items[i];
            if (agent->GlamourItems[i].ItemId == 0 && equipped.GlamourItemId == 0 && equipped.ItemId == 0)
                continue;
            if (firstOnly) return new(1, 0);
            count++;
        }
        return new(count, count == 0 ? agent->FetchCharacterDataStatus : 0);
    }

    private static uint AppearanceId(AgentInspect* agent, int index)
    {
        var coordinate = agent->GlamourItems[index].ItemId;
        if (coordinate != 0) return coordinate;
        ref readonly var equipped = ref agent->Items[index];
        return equipped.GlamourItemId != 0 ? equipped.GlamourItemId : equipped.ItemId;
    }

    private static int CollectIds(AgentInspect* agent, Span<uint> ids)
    {
        var count = 0;
        for (var i = 0; i < ids.Length; i++)
        {
            ids[i] = AppearanceId(agent, i);
            if (ids[i] != 0) count++;
        }
        return count;
    }

    /// <summary>
    /// 7.3で追加されたコーディネート表示用配列が埋まっている間だけtrue。
    /// 通常の「調べる」画面ではItemsだけが有効なため、ボタン表示状態の判定に使える。
    /// </summary>
    public bool IsCoordinateViewActive
    {
        get
        {
            var agent = GetAgent();
            if (agent == null)
                return false;
            for (var i = 0; i < EnglishSlotNames.Length; i++)
            {
                if (agent->GlamourItems[i].ItemId != 0)
                    return true;
            }
            return false;
        }
    }

    public string StateDescription => Describe(GetStatus(firstOnly: false));

    internal string Describe(EquipmentStatus state)
    {
        if (state.Count < 0)
            return localization.Text("Inspect agent was not found.", "Inspect Agentが見つかりません");
        if (state.Ready)
            return localization.Format("Equipment data ready ({0} slots)", state.Count);
        return state.FetchStatus switch
        {
            0 => localization.Text("Waiting for character data", "キャラクターデータ待機中"),
            1 => localization.Text("Loading character data", "キャラクターデータ取得中"),
            2 => localization.Text("Equipment data ready", "装備データ取得済み"),
            3 => localization.Text("Failed to load character data", "キャラクターデータ取得失敗"),
            var value => localization.Format("Character data status: {0}", value),
        };
    }

    public CoordinateSnapshot? Read()
    {
        try
        {
            var agent = GetAgent();
            var uiState = UIState.Instance();
            // FetchCharacterDataStatus は画面反映後に 0 へ戻るため、完了フラグには使わない。
            // 実際の装備配列が埋まっていることを読み取り可能条件とする。
            if (agent == null || uiState == null)
                return null;

            Span<uint> ids = stackalloc uint[EnglishSlotNames.Length];
            var count = CollectIds(agent, ids);
            if (count == 0) return null;

            var name = uiState->Inspect.NameString.Trim();
            if (name.Length == 0)
                name = localization.Format("Character {0:X8}", agent->CurrentEntityId);

            var itemSheet = dataManager.GetExcelSheet<Item>();
            var result = new List<CoordinateItem>(count);
            var prefix = DatabasePrefix(localization.ResolvedLanguage);
            for (var i = 0; i < ids.Length; i++)
            {
                var itemId = ids[i] % 1_000_000;
                if (itemId == 0 || !itemSheet.TryGetRow(itemId, out var row))
                    continue;

                var itemName = row.Name.ToString();
                if (string.IsNullOrWhiteSpace(itemName))
                    continue;

                result.Add(new CoordinateItem(i, localization.Text(EnglishSlotNames[i]), itemId, itemName,
                    prefix + Uri.EscapeDataString(itemName)));
            }

            return new CoordinateSnapshot(name, result);
        }
        catch (Exception ex)
        {
            log.Error(ex, "コーディネート情報の読み取りに失敗しました");
            return null;
        }
    }

    private static AgentInspect* GetAgent()
    {
        var module = AgentModule.Instance();
        return module == null
            ? null
            : (AgentInspect*)module->GetAgentByInternalId(AgentId.Inspect);
    }

    private static string DatabasePrefix(DisplayLanguage language) => language switch
    {
        DisplayLanguage.Japanese => "https://jp.finalfantasyxiv.com/lodestone/playguide/db/item/?q=",
        DisplayLanguage.German => "https://de.finalfantasyxiv.com/lodestone/playguide/db/item/?q=",
        DisplayLanguage.French => "https://fr.finalfantasyxiv.com/lodestone/playguide/db/item/?q=",
        _ => "https://na.finalfantasyxiv.com/lodestone/playguide/db/item/?q=",
    };
}
