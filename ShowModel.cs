using System;
using System.Collections.Generic;

namespace Stellar.CooldownBar;

/// <summary>Where a PICKED item ("Always show" list) is shown (approved 2026-12-25,
/// <c>_scratch\prototypes\cooldownbar-showall-floating-APPROVED.md</c>).</summary>
internal enum ShowOn
{
    /// <summary>Always on the Bar (the default for a newly ticked item and an imagine auto-pick).</summary>
    Bar = 0,
    /// <summary>Its own Floating window (Tile or Bar row), max <see cref="ShowRules.MaxFloating"/>.</summary>
    Floating = 1,
    /// <summary>Hidden, even when "Show all &lt;type&gt;" is on.</summary>
    Never = 2,
}

/// <summary>The look of a Floating item's window.</summary>
internal enum FloatStyle
{
    /// <summary>The T1 tile (the old Placed window).</summary>
    Tile = 0,
    /// <summary>A TargetLens-like time-bar row with the icon inside the bar.</summary>
    BarRow = 1,
}

/// <summary>A Floating Tile's name caption: follow the DISPLAY "Show names on tiles" switch, or always / never.</summary>
internal enum TileNames
{
    Default = 0,
    On = 1,
    Off = 2,
}

/// <summary>Where one active effect ends up this refresh.</summary>
internal enum Where { None = 0, Bar = 1, Floating = 2 }

/// <summary>
/// One picked item's settings. Absent from the selection = <see cref="Default"/> (Bar, Tile, Default size), so only
/// non-default items are stored. <see cref="Size"/> 0 = Default (= the profile's Floating default size). <see cref="Names"/>
/// = a Floating Tile's name caption (Default = the DISPLAY switch). <see cref="Keep"/> = "When not active: Keep showing"
/// (approved 2026-12-29, <c>_scratch\prototypes\cooldownbar-id-keepshown-APPROVED.md</c>): the tile stays on screen while
/// the skill is off cooldown / the effect is not on you (false = Hide, the behaviour before).
/// Persisted packed in one int: ShowOn | Style &lt;&lt; 4 | Size &lt;&lt; 8 | Names &lt;&lt; 16 | Keep &lt;&lt; 20 (the higher bits were
/// always 0 before, so older saves read as Names = Default, Keep = Hide — no migration).
/// </summary>
internal readonly record struct ItemCfg(ShowOn ShowOn, FloatStyle Style, int Size, TileNames Names = TileNames.Default,
    bool Keep = false)
{
    public static readonly ItemCfg Default = new(ShowOn.Bar, FloatStyle.Tile, 0);

    /// <summary>The size steps (%), shared by the Floating default size and the per-item size.</summary>
    public static readonly int[] Sizes = { 75, 100, 125, 150, 200 };

    public static bool ValidSize(int pct) => Array.IndexOf(Sizes, pct) >= 0;
    public static int NormalizeSize(int pct) => ValidSize(pct) ? pct : 100;

    public bool IsDefault => this == Default;

    public int Pack() => (int)ShowOn | ((int)Style << 4) | ((Size & 0xFF) << 8) | ((int)Names << 16) | (Keep ? 1 << 20 : 0);

    /// <summary>A picked item with these settings keeps its tile while inactive: Keep showing AND shown somewhere (Bar or
    /// Floating — Never hides it whatever Keep says).</summary>
    public bool KeepsShown => Keep && ShowOn != ShowOn.Never;

    // Unknown values fall back to the defaults, never throw (a hand-edited / future config must not break the bar).
    public static ItemCfg Unpack(int v)
    {
        int on = v & 0xF, st = (v >> 4) & 0xF, sz = (v >> 8) & 0xFF, nm = (v >> 16) & 0xF, kp = (v >> 20) & 0xF;
        return new ItemCfg(on <= (int)ShowOn.Never ? (ShowOn)on : ShowOn.Bar,
                           st <= (int)FloatStyle.BarRow ? (FloatStyle)st : FloatStyle.Tile,
                           ValidSize(sz) ? sz : 0,
                           nm <= (int)TileNames.Off ? (TileNames)nm : TileNames.Default,
                           kp == 1);
    }
}

/// <summary>
/// The visibility model, Unity-free so it is unit-tested:
/// <list type="bullet">
/// <item>Bar = picked items with ShowOn=Bar + for each type with Show all ON every active item of that type, minus hidden
/// items unless that type's Show hidden is ON, minus items picked as Floating or Never.</item>
/// <item>Floating = picked items with ShowOn=Floating, max <see cref="MaxFloating"/>; over the cap → the Bar ("Bar · limit").</item>
/// <item>A picked item ALWAYS shows (hidden or not): Show hidden only filters the automatic part.</item>
/// </list>
/// </summary>
internal static class ShowRules
{
    public const int MaxFloating = 50;   // 30 until 2026-12-25 (owner: raise to 50)

    /// <summary>Does a Floating Tile show its name caption? Its own On / Off wins; Default follows the DISPLAY switch
    /// <paramref name="globalOn"/> (which alone decides for the Bar's tiles).</summary>
    public static bool TileNameShown(TileNames own, bool globalOn)
        => own == TileNames.On || own == TileNames.Default && globalOn;

    /// <summary>(kind, id) → one long key (the old Placed key layout, so persisted "placed.order" keys stay valid).</summary>
    public static long Key(TileKind kind, int id) => ((long)kind << 32) | (uint)id;
    public static TileKind KindOf(long key) => (TileKind)(int)(key >> 32);
    public static int IdOf(long key) => (int)(uint)key;

    /// <param name="picked">The item is on the Always-show list (by id or by its buff name group).</param>
    /// <param name="showOn">Its settings (ignored when not picked).</param>
    /// <param name="floatingPlaced">A Floating window exists for it (false = over the cap or not synced yet → Bar).</param>
    /// <param name="showAll">"Show all &lt;type&gt;" for its type.</param>
    /// <param name="showHidden">"Show hidden items" for its type.</param>
    /// <param name="hidden">It is an internal effect (no name or no icon).</param>
    public static Where Decide(bool picked, ShowOn showOn, bool floatingPlaced, bool showAll, bool showHidden, bool hidden)
    {
        if (picked)
            return showOn switch
            {
                ShowOn.Never    => Where.None,
                ShowOn.Floating => floatingPlaced ? Where.Floating : Where.Bar,
                _               => Where.Bar,
            };
        return showAll && (!hidden || showHidden) ? Where.Bar : Where.None;
    }

    /// <summary>
    /// Stable Floating placement: rows already placed (in <paramref name="order"/>) keep their place, new ones are appended
    /// in <paramref name="wanted"/> order while there is room (<paramref name="cap"/>); the rest go to <paramref name="over"/>
    /// (shown on the Bar). Returns the placed keys in placement order. Allocates (selection-change path only).
    /// </summary>
    public static List<long> PlaceFloating(IReadOnlyList<long> wanted, IReadOnlyList<long> order, int cap, out List<long> over)
    {
        var want = new HashSet<long>(wanted);
        var placed = new List<long>(Math.Min(cap, wanted.Count));
        var taken = new HashSet<long>();
        foreach (var k in order)
            if (placed.Count < cap && want.Contains(k) && taken.Add(k)) placed.Add(k);
        foreach (var k in wanted)
        {
            if (placed.Count >= cap) break;
            if (taken.Add(k)) placed.Add(k);
        }
        over = new List<long>();
        foreach (var k in wanted) if (!taken.Contains(k) && !over.Contains(k)) over.Add(k);
        return placed;
    }

    /// <summary>
    /// Is Floating full for this item (true = the user may NOT choose Floating)? True when <see cref="MaxFloating"/> windows
    /// already exist and this item has none of them (owner 2026-12-25: warn + refuse the 51st instead of a silent
    /// "Bar · limit" fallback). An item that already has a window can always keep / re-pick Floating. Configs that
    /// already exceed the cap (migrated or hand-edited) keep their over-cap items on the Bar
    /// ("Bar · limit") — this only gates NEW choices.
    /// </summary>
    public static bool FloatingFull(int placedCount, bool itemPlaced) => !itemPlaced && placedCount >= MaxFloating;
}
