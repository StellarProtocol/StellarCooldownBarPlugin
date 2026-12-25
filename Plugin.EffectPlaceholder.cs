using System.Collections.Generic;
using Stellar.Abstractions.Domain;

namespace Stellar.CooldownBar;

// Placeholder art for an effect with no icon of its own (framework ≥ 2.34.0, the tiles CombatMeter 3.0 draws; TargetLens
// Plugin.EffectPlaceholder.cs is the reference): a white category glyph (IGameText.GetEffectCategory) on a green (buff) /
// red (debuff) tile, from IGameAssets.LoadEffectPlaceholder. Used where the NAME is shown next to the icon — the
// Always-show list rows, the Item window header and the Floating Bar row — once the real chain comes back null.
// ⚠️ NOT on a Tile (the Bar's tiles and Floating Tile windows): there the 2-letter badge is the only way to tell which
// effect it is (owner 2026-12-25). Skills keep their own icons.
//
// Game icons load asynchronously (null = "not yet"), so an effect that HAS art to load waits PlaceholderWaitMs from its
// first miss before the placeholder shows — no placeholder flash before the real icon (CombatMeter's 1.5 s rule). An
// effect with nothing to load (no buff icon path, no source skill, no override icon) shows it at once. Cost per call
// after an id's first miss: one dictionary read; the category is cached per id by the framework, the textures per size.
public sealed partial class Plugin
{
    private const long PlaceholderWaitMs = 1500;
    // Base id → tick of its first icon miss (long.MinValue = nothing to load: no wait). Small (effects seen without art).
    private readonly Dictionary<int, long> _effIconMiss = new();

    // Placeholder for buff `baseId` once its wait is over; null while real art may still load. `units` = the icon's size in
    // canvas units (the art is picked for its on-screen pixel size). `otherArt` = a source-skill / override icon may still
    // arrive besides the buff's own icon.
    private object? EffectPlaceholder(int baseId, bool debuff, float units, bool otherArt, ref UvRect uv)
    {
        long now = System.Environment.TickCount64;
        if (!_effIconMiss.TryGetValue(baseId, out var since))
        {
            bool mayLoad = otherArt || !string.IsNullOrEmpty(_services.GameData.Combat.GetBuff(baseId)?.IconPath);
            since = mayLoad ? now : long.MinValue;
            _effIconMiss[baseId] = since;
        }
        if (since != long.MinValue && now - since < PlaceholderWaitMs) return null;
        var fw = _services.Framework;
        float pxPerUnit = fw.CanvasWidth > 0 && fw.ScreenWidth > 0 ? (float)fw.ScreenWidth / fw.CanvasWidth : 1f;
        int px = (int)System.Math.Ceiling(units * pxPerUnit - 0.01f);
        return _services.GameAssets.LoadEffectPlaceholder(_services.GameText.GetEffectCategory(baseId), debuff, px, out uv);
    }

    // The Floating Bar row's icon: the tile's resolver (Plugin.Bar.Cache.cs), else — buffs / debuffs only — the placeholder.
    private object? RowIcon(int idx, float units)
    {
        var tex = TileIcon(idx);
        if (tex != null || !SlotValid(idx)) return tex;
        var t = _tiles[idx];
        if (t.Kind == TileKind.Cooldown) return null;
        bool other = t.IconSkillId > 0 || EffectText.TryGetOverride(t.Id, out var ov) && ov.IconSkill > 0;
        return EffectPlaceholder(t.Id, t.Kind == TileKind.Debuff, units, other, ref _uv[idx]);
    }
}
