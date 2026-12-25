using System;
using System.Collections.Generic;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// One-time, versioned migration of the pre-2.5.0 settings into profile 0 ("Default"), approved 2026-12-25:
/// <list type="bullet">
/// <item>Type in "Only ticked" → Show all OFF; its ticks become picked items.</item>
/// <item>Type in "All except ticked" → Show all ON; its ticks become ShowOn = Never.</item>
/// <item>Picked items' ShowOn = the old display mode (Bar for display.mode 0, Floating for 1), keeping each tile's old size
/// and placed.order, style Tile. ⚠️ Placed mode FORCED "Only ticked" for every type (old RebuildSnapshot ignored the
/// mode there), so in Placed mode an "All except" type migrates as Only ticked — that is what the screen showed.</item>
/// <item>Each type's Show hidden = old bar.show_hidden; Floating default size = old placed.size; Bar background and Hide
/// when empty copied.</item>
/// </list>
/// The old keys are only READ (downgrade safety: 2.4.x still finds its settings). An install with none of them gets the
/// new-install defaults (<see cref="NewInstall"/>). <see cref="SchemaKey"/> records that the migration ran.
/// </summary>
internal sealed partial class CooldownBarProfile
{
    public const string SchemaKey = "prof.schema";
    public const int Schema = 1;
    /// <summary>The stale-id conversion marker (Plugin.Normalize.cs); seeded from the old "track.normalized".</summary>
    public const string NormalizedKey = "prof.normalized";

    // Any of these present = a pre-2.5.0 install that has saved something (track.normalized is written on the first world
    // entry of every install, so an install that ever reached the world has it).
    private static readonly string[] LegacyKeys =
    {
        "track.skills", "track.debuffs", "track.buffs", "track.normalized", "mode.skills", "mode.debuffs", "mode.buffs",
        "display.mode", "placed.size", "placed.order", "bar.bg_opacity", "bar.show_hidden", "bar.hide_empty",
    };

    public static bool HasLegacyData(IConfigSection cfg)
    {
        foreach (var k in LegacyKeys) if (cfg.Get<object?>(k, null) != null) return true;
        return false;
    }

    /// <summary>The pre-2.5.0 settings as a profile (reads only; no config write).</summary>
    public static CooldownBarProfile FromLegacy(IConfigSection cfg)
    {
        if (!HasLegacyData(cfg)) return NewInstall();
        var sel = CooldownBarSelection.Load(cfg, "");
        var p = new CooldownBarProfile { Selection = sel };
        bool placed = cfg.Get("display.mode", 0) == 1;

        var sizes = new Dictionary<long, int>();
        var sk = cfg.Get("placed.sizeKeys", Array.Empty<long>()) ?? Array.Empty<long>();
        var sv = cfg.Get("placed.sizeVals", Array.Empty<int>()) ?? Array.Empty<int>();
        for (int i = 0; i < sk.Length && i < sv.Length; i++) if (ItemCfg.ValidSize(sv[i])) sizes[sk[i]] = sv[i];

        MigrateKind(p, TileKind.Cooldown, sel.SkillMode,  sel.SkillIds,  placed, sizes);
        MigrateKind(p, TileKind.Debuff,   sel.DebuffMode, sel.DebuffIds, placed, sizes);
        MigrateKind(p, TileKind.Buff,     sel.BuffMode,   sel.BuffIds,   placed, sizes);

        bool hidden = cfg.Get("bar.show_hidden", false);
        for (int k = 0; k < 3; k++) p.ShowHidden[k] = hidden;
        p.BgOpacity = Math.Clamp(cfg.Get("bar.bg_opacity", 0f), 0f, 1f);
        p.HideEmpty = cfg.Get("bar.hide_empty", false);
        p.FloatSize = ItemCfg.NormalizeSize(cfg.Get("placed.size", DefaultFloatSize));
        foreach (var k in cfg.Get("placed.order", Array.Empty<long>()) ?? Array.Empty<long>()) p.FloatOrder.Add(k);
        return p;
    }

    private static void MigrateKind(CooldownBarProfile p, TileKind kind, TrackMode mode, IReadOnlyCollection<int> ids,
        bool placed, Dictionary<long, int> sizes)
    {
        bool except = !placed && mode == TrackMode.ExcludeBelow;
        p.ShowAll[(int)kind] = except;
        var on = except ? ShowOn.Never : placed ? ShowOn.Floating : ShowOn.Bar;
        foreach (var id in new List<int>(ids))
        {
            sizes.TryGetValue(ShowRules.Key(kind, id), out int size);
            p.Selection.SetItem(kind, id, new ItemCfg(on, FloatStyle.Tile, size));
        }
    }

    /// <summary>Profile 0 as saved, or — the first 2.5.0 start — migrated from the old keys (or the new-install defaults),
    /// written under "p0." with the schema marker, in one save.</summary>
    public static CooldownBarProfile LoadOrMigrate(IConfigSection cfg)
    {
        if (cfg.Get(SchemaKey, 0) >= Schema) return Load(cfg, Prefix(0));
        var p = FromLegacy(cfg);
        p.Write(cfg, Prefix(0));
        cfg.Set(NormalizedKey, cfg.Get("track.normalized", 0));
        cfg.Set(SchemaKey, Schema);
        cfg.Save();
        return p;
    }
}
