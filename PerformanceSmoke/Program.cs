using System.Diagnostics;
using System.Reflection;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using GlamourSaver;
using GlamourSaver.Models;
using GlamourSaver.Services;
using GlamourSaver.Windows;
using State = GlamourSaver.Services.CoordinateReader.EquipmentStatus;

// Synthetic stack storage only. Never call a native agent getter or send an HTTP request.
unsafe class Program
{
    delegate State Inspect(AgentInspect* agent, bool firstOnly);
    delegate int Collect(AgentInspect* agent, Span<uint> ids);
    static int sink;
    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

    static void Main()
    {
        const BindingFlags stat = BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags member = BindingFlags.NonPublic | BindingFlags.Instance;
        var inspect = typeof(CoordinateReader).GetMethod("Inspect", stat)!.CreateDelegate<Inspect>();
        var collect = typeof(CoordinateReader).GetMethod("CollectIds", stat)!.CreateDelegate<Collect>();
        var prefix = typeof(CoordinateReader).GetMethod("DatabasePrefix", stat)!.CreateDelegate<Func<DisplayLanguage, string>>();
        var config = new Configuration { DisplayLanguage = DisplayLanguage.Japanese };
        var l = new LocalizationService(config);
        var reader = new CoordinateReader(null!, null!, l);
        using var discord = new DiscordWebhookService(config, l);
        using var ui = new PluginUi(config, null!, null!, null!, reader, null!, discord, l, null!);
        var format = typeof(PluginUi).GetMethod("FormatDetection", member)!.CreateDelegate<Func<int,int,State,string>>(ui);
        var render = typeof(DiscordWebhookService).GetMethod("BuildDescription", member)!.CreateDelegate<Func<CoordinateSnapshot,string>>(discord);
        AgentInspect data = default;
        AgentInspect* p = &data;
        Check(!inspect(null, false).Ready, "missing agent");
        Span<uint> ids = stackalloc uint[13];
        Span<uint> oldIds = stackalloc uint[13];
        for (int mask = 0; mask < 8192; mask++)
        {
            for (int i = 0; i < 13; i++)
            {
                uint item = (mask & (1 << i)) == 0 ? 0u : 1000001u + (uint)i;
                p->Items[i].ItemId = item;
                p->Items[i].GlamourItemId = i % 3 == 0 ? 0 : item * 2;
                p->GlamourItems[i].ItemId = i % 3 == 2 ? item * 3 : 0;
            }
            oldIds.Clear();
            Check(collect(p, ids) == OldCollect(p, oldIds) && oldIds.SequenceEqual(ids), "appearance priority and slot order");
            Check(inspect(p, false).Count == OldCount(p) && inspect(p, true).Ready == (mask != 0), "availability");
        }
        foreach (var (language,host) in new[] { (DisplayLanguage.English,"na"), (DisplayLanguage.Japanese,"jp"),
            (DisplayLanguage.German,"de"), (DisplayLanguage.French,"fr"), (DisplayLanguage.Korean,"na"),
            (DisplayLanguage.SimplifiedChinese,"na"), (DisplayLanguage.TraditionalChinese,"na") })
        {
            config.DisplayLanguage = language;
            Check(prefix(language) == $"https://{host}.finalfantasyxiv.com/lodestone/playguide/db/item/?q=", "host");
            foreach (var width in new[]{400,500})
            foreach (var height in new[]{600,700})
            foreach (var state in new State[]{new(13,0),new(1,0),new(0,99),new(0,0),new(-1,0)})
            {
                var expected = l.Format("Window detected: CharacterInspect ({0}x{1}) / {2}",width,height,
                    state.Count > 0 ? l.Format("Equipment data ready ({0} slots)",state.Count)
                    : state.Count < 0 ? l.Text("Inspect agent was not found.", "Inspect Agentが見つかりません")
                    : state.FetchStatus == 0 ? l.Text("Waiting for character data", "キャラクターデータ待機中")
                    : l.Format("Character data status: {0}",state.FetchStatus));
                Check(format(width,height,state) == expected, "detection text");
            }
        }
        config.DisplayLanguage = DisplayLanguage.Japanese;
        var items = Enumerable.Range(0,13).Select(i => new CoordinateItem(i, "部位"+i, (uint)i,
            "テスト装備"+i,prefix(DisplayLanguage.Japanese)+Uri.EscapeDataString("テスト装備"+i))).ToArray();
        var snapshot = new CoordinateSnapshot("Synthetic",items);
        foreach (bool slots in new[]{false,true})
        {
            config.IncludeSlotNames = slots;
            foreach (var name in new[]{@"a\b_c*[x]", "テスト", "Été 🐾"})
            foreach (var n in new[]{1,7,13})
            {
                var test = new CoordinateSnapshot("Synthetic", items.Take(n).Select(i=>i with { ItemName=name }).ToArray());
                Check(render(test) == OldRender(test,config), "Discord markdown");
            }
        }
        Console.WriteLine("PASS 8192 slot masks, appearance precedence, languages, status keys and Markdown.");
        nint addr = (nint)p;
        var buffer = new uint[13];
        Measure("appearance ID collection", 300000, () => OldCollect((AgentInspect*)addr, buffer),
            () => collect((AgentInspect*)addr, buffer));
        Measure("ready, first slot filled", 500000, () => OldCount((AgentInspect*)addr)>0 ? 1 : 0,
            () => inspect((AgentInspect*)addr,true).Ready ? 1 : 0);
        Measure("settings + preview", 50000, () =>
        {
            int ready = OldCount((AgentInspect*)addr);
            int total = OldCount((AgentInspect*)addr);
            return l.Format("Window detected: CharacterInspect ({0}x{1}) / {2}",420,600,
                l.Format("Equipment data ready ({0} slots)",total)).Length + (ready>0 ? 1 : 0);
        }, () => format(420,600,inspect((AgentInspect*)addr,false)).Length + 1);
        Measure("Discord 13 rows", 10000, () => OldRender(snapshot,config).Length, () => render(snapshot).Length);
        data = default;
        Measure("empty agent, waiting", 300000, () => OldCount((AgentInspect*)addr) + OldCount((AgentInspect*)addr),
            () => inspect((AgentInspect*)addr,true).Count);
    }

    // v1.0.0.3 plugin-specific display and post work, excluding game access and ImGui.
    static int OldCollect(AgentInspect* agent, Span<uint> ids)
    {
        int count = OldCount(agent);
        if (count == 0) return 0;
        for (int i = 0; i < 13; i++)
        {
            var eq = agent->Items[i];
            var glam = agent->GlamourItems[i];
            ids[i] = glam.ItemId != 0 ? glam.ItemId : eq.GlamourItemId != 0 ? eq.GlamourItemId : eq.ItemId;
        }
        return count;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int OldCount(AgentInspect* agent)
    {
        int count = 0;
        for (int i = 0; i < 13; i++)
        {
            var eq = agent->Items[i];
            var glam = agent->GlamourItems[i];
            if (glam.ItemId != 0 || eq.GlamourItemId != 0 || eq.ItemId != 0) count++;
        }
        return count;
    }

    static string OldRender(CoordinateSnapshot snapshot, Configuration config)
    {
        static string Escape(string s) => s.Replace("\\","\\\\").Replace("*","\\*").Replace("_","\\_").Replace("[","\\[").Replace("]","\\]");
        return string.Join("\n",snapshot.Items.Select(item => config.IncludeSlotNames
            ? $"**{item.SlotName}**: [{Escape(item.ItemName)}]({item.DatabaseUrl})"
            : $"[{Escape(item.ItemName)}]({item.DatabaseUrl})"));
    }

    static void Measure(string label,int count,Func<int> before,Func<int> after)
    {
        (double time,double bytes) Run(Func<int> f)
        {
            long start = GC.GetAllocatedBytesForCurrentThread(), t = Stopwatch.GetTimestamp();
            int result = 0;
            for (int i = 0; i < count; i++) result += f();
            sink = result;
            return (Stopwatch.GetElapsedTime(t).TotalNanoseconds/count,(GC.GetAllocatedBytesForCurrentThread()-start)/(double)count);
        }
        var a = new double[7]; var b = new double[7];
        var old = Run(before); var latest = Run(after);
        // Allow tiered methods to reach optimized code before timed samples.
        Thread.Sleep(100);
        Run(before); Run(after);
        for (int i = 0; i < 7; i++)
        {
            if (i%2==0) { old=Run(before); latest=Run(after); }
            else { latest=Run(after); old=Run(before); }
            a[i]=old.time; b[i]=latest.time;
        }
        Array.Sort(a); Array.Sort(b);
        Console.WriteLine($"{label} n={count} median ns {a[3]:F1} -> {b[3]:F1}, B/op {old.bytes:F1} -> {latest.bytes:F1}");
    }
}
