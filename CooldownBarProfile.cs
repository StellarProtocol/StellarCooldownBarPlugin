using System;
using System.Collections.Generic;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// Every setting of the Settings window (approved 2026-12-25): per type Show all + Show hidden, the Always-show list with
/// each item's settings (<see cref="CooldownBarSelection"/>), the Floating placement order, and DISPLAY (Bar background,
/// Hide when empty, Floating default size). Window positions / sizes are NOT here: they stay in the framework's layout
/// storage, shared by every profile (same item = same spot). Unity-free — unit-tested.
/// Persisted under the profile's key prefix "p&lt;id&gt;." (<see cref="Prefix"/>); the pre-2.5.0 keys are never written.
/// Type index everywhere: 0 = skills, 1 = debuffs, 2 = buffs (= (int)TileKind).
/// </summary>
internal sealed partial class CooldownBarProfile
{
    public const int DefaultFloatSize = 100;

    public CooldownBarSelection Selection { get; private set; } = new();
    public readonly bool[] ShowAll    = new bool[3];
    public readonly bool[] ShowHidden = new bool[3];
    public float BgOpacity;
    public bool  HideEmpty;
    /// <summary>DISPLAY "Show names on tiles": the Bar's tiles, and the default for Floating Tiles. Default off.</summary>
    public bool  ShowTileNames;
    public int   FloatSize = DefaultFloatSize;
    /// <summary>Floating placement order (row keys, ShowRules.Key) — rows already placed keep their window.</summary>
    public readonly List<long> FloatOrder = new();

    public static string Prefix(int id) => "p" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".";

    /// <summary>New-install defaults (also "New profile → Fresh"): Show all ON for every type, Show hidden OFF, nothing
    /// picked, Floating default size 100 %, Bar background 0 %.</summary>
    public static CooldownBarProfile NewInstall()
    {
        var p = new CooldownBarProfile();
        for (int k = 0; k < 3; k++) p.ShowAll[k] = true;
        return p;
    }

    public static CooldownBarProfile Load(IConfigSection cfg, string prefix)
    {
        var p = new CooldownBarProfile { Selection = CooldownBarSelection.Load(cfg, prefix) };
        ReadFlags(cfg.Get<int[]?>(prefix + "show.all", null), p.ShowAll, true);
        ReadFlags(cfg.Get<int[]?>(prefix + "show.hidden", null), p.ShowHidden, false);
        p.BgOpacity = Math.Clamp(cfg.Get(prefix + "bar.bg_opacity", 0f), 0f, 1f);
        p.HideEmpty = cfg.Get(prefix + "bar.hide_empty", false);
        p.ShowTileNames = cfg.Get(prefix + "tile.names", false);
        p.FloatSize = ItemCfg.NormalizeSize(cfg.Get(prefix + "float.size", DefaultFloatSize));
        foreach (var k in cfg.Get(prefix + "float.order", Array.Empty<long>()) ?? Array.Empty<long>()) p.FloatOrder.Add(k);
        return p;
    }

    private static void ReadFlags(int[]? src, bool[] dst, bool dflt)
    {
        for (int k = 0; k < dst.Length; k++) dst[k] = src != null && k < src.Length ? src[k] != 0 : dflt;
    }

    private static int[] Flags(bool[] src)
    {
        var a = new int[src.Length];
        for (int k = 0; k < src.Length; k++) a[k] = src[k] ? 1 : 0;
        return a;
    }

    /// <summary>Writes every setting under <paramref name="prefix"/> (in memory; the caller calls Save).</summary>
    public void Write(IConfigSection cfg, string prefix)
    {
        Selection.Write(cfg, prefix);
        cfg.Set(prefix + "show.all",    Flags(ShowAll));
        cfg.Set(prefix + "show.hidden", Flags(ShowHidden));
        cfg.Set(prefix + "bar.bg_opacity", BgOpacity);
        cfg.Set(prefix + "bar.hide_empty", HideEmpty);
        cfg.Set(prefix + "tile.names", ShowTileNames);
        cfg.Set(prefix + "float.size", FloatSize);
        cfg.Set(prefix + "float.order", FloatOrder.ToArray());
    }

    /// <summary>A deep copy (profile "New → Copy of …").</summary>
    public CooldownBarProfile Clone()
    {
        var c = new CooldownBarProfile
        {
            Selection = Selection.Clone(), BgOpacity = BgOpacity, HideEmpty = HideEmpty, ShowTileNames = ShowTileNames, FloatSize = FloatSize,
        };
        Array.Copy(ShowAll, c.ShowAll, 3);
        Array.Copy(ShowHidden, c.ShowHidden, 3);
        c.FloatOrder.AddRange(FloatOrder);
        return c;
    }
}
