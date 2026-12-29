using System;
using System.Collections.Generic;
using Stellar.Abstractions.Domain;

namespace Stellar.CooldownBar;

/// <summary>
/// "When not active: Keep showing" at runtime (approved 2026-12-29, option A,
/// <c>_scratch\prototypes\cooldownbar-id-keepshown-APPROVED.md</c>). A PICKED list row whose item settings say Keep
/// (<see cref="ItemCfg.KeepsShown"/>: Bar or Floating) keeps a tile while it is not active:
/// <list type="bullet">
/// <item>skill off cooldown (or never cast): bright icon, EMPTY bar, footer "Ready" in the kind colour;</item>
/// <item>buff / debuff not on you (or never seen): card, ring, bar and text at full brightness (the whole-tile fade
/// looked odd — owner after the in-game test, 2026-12-29), only the ICON dimmed (<see cref="KeptIconFade"/>, the sample
/// amount); EMPTY bar; footer "-" (<see cref="CdTimeFormat.KeptInactive"/>) in the kind colour, styled and placed
/// exactly like "Ready";</item>
/// <item>Bar row: empty bar, "Ready" / "-" on the right where the time goes, a buff / debuff dims its icon only.</item>
/// </list>
/// The placeholder is an ordinary <see cref="TrackedTile"/> with <c>Kept = true</c>, appended by RebuildSnapshot
/// (Plugin.Seen.cs) for every kept row none of whose members produced a live tile this refresh, so the Bar, Floating Tiles
/// and Bar rows draw it with no second render path. Icon = the representative id (a skill's Imagine / skill art, a debuff's
/// Imagine card when it is a lockout — the same source as the layout-editor sample, Plugin.Placed.cs SampleTile — a buff's
/// own icon); a name group uses its representative.
/// <para>Bar order: kept rows are PINNED at the front in list order (skills, debuffs, buffs; each in table order), live or
/// not, so they never jump when they start or end; everything else follows in arrival order as before. Floating windows
/// stay where the user put them.</para>
/// <para>Cost: the kept set is rebuilt only on a selection change (<see cref="_trackVer"/>, allocates); per 10 Hz refresh it
/// is one dictionary read per picked live tile (<see cref="MarkKeptSeen"/>) plus a walk over the kept rows. Needs the
/// picker tables (groups), so a profile with a kept pick loads them at world entry (Plugin.Normalize.cs).</para>
/// </summary>
public sealed partial class Plugin
{
    private TrackedTile[] _keptTiles  = Array.Empty<TrackedTile>();   // one placeholder per kept row (representative id)
    private ShowOn[]      _keptShowOn = Array.Empty<ShowOn>();
    private int[]         _keptSeen   = Array.Empty<int>();           // == _keptStamp: a member is live this refresh
    // (kind, member id) → the kept row's index = its rank at the front of the Bar (TileComparer).
    private readonly Dictionary<long, int> _keptByMember = new();
    private int _keptStamp, _keptSyncVer = -1, _keptOnBar;
    private bool _anyKeptPick;   // a picked id with Keep showing (ScanPicks) — the eager table load needs it

    // Picked rows with Keep showing, in LIST order (the picker's own row data, like SyncPlaced). Selection-change path only.
    private void SyncKept()
    {
        _keptSyncVer = _trackVer;
        _keptByMember.Clear();
        var tiles = new List<TrackedTile>();
        var shows = new List<ShowOn>();
        var sel = _selection;
        void Add(TileKind k, int rep, int[]? members, ShowOn on)
        {
            int r = tiles.Count;
            if (!_keptByMember.TryAdd(PKey(k, rep), r)) return;   // already kept through another row
            if (members != null) foreach (int m in members) _keptByMember.TryAdd(PKey(k, m), r);
            tiles.Add(SampleTile(k, rep) with { RemAtSample = 0f, TotalSec = 1f, Kept = true });   // Plugin.Placed.cs
            shows.Add(on);
        }
        for (int i = 0; i < _stCount; i++)
        {
            int id = _stIds[i];
            if (!sel.IsCooldownTracked(id)) continue;
            var c = sel.Item(TileKind.Cooldown, id);
            if (c.KeepsShown) Add(TileKind.Cooldown, id, null, c.ShowOn);
        }
        var isDb = _isDebuffTrackedFn ??= sel.IsDebuffTracked;
        var isBf = _isBuffTrackedFn ??= IsBuffTrackedOrGrouped;
        for (int g = 0; g < _dtCount; g++)
        {
            var c = sel.Item(TileKind.Debuff, _dtIds[g]);
            if (c.KeepsShown && GroupAllTracked(_dtMembers[g], isDb)) Add(TileKind.Debuff, _dtIds[g], _dtMembers[g], c.ShowOn);
        }
        for (int g = 0; g < _btCount; g++)
        {
            var c = sel.Item(TileKind.Buff, _btIds[g]);
            if (c.KeepsShown && GroupAllTracked(_btMembers[g], isBf)) Add(TileKind.Buff, _btIds[g], _btMembers[g], c.ShowOn);
        }
        _keptTiles = tiles.ToArray();
        _keptShowOn = shows.ToArray();
        _keptSeen = new int[_keptTiles.Length];
    }

    private void ClearKept()
    {
        _keptTiles = Array.Empty<TrackedTile>();
        _keptShowOn = Array.Empty<ShowOn>();
        _keptSeen = Array.Empty<int>();
        _keptByMember.Clear();
        _keptSyncVer = -1;
        _keptOnBar = 0;
    }

    // RebuildSnapshot, once per refresh before the passes.
    private void BeginKeptPass() => _keptStamp++;

    // RebuildSnapshot: a picked item produced a live tile → its kept row needs no placeholder this refresh. O(1).
    private void MarkKeptSeen(TileKind k, int id)
    {
        if (_keptTiles.Length != 0 && _keptByMember.TryGetValue(PKey(k, id), out int r)) _keptSeen[r] = _keptStamp;
    }

    // RebuildSnapshot, after the three passes: a placeholder for every kept row with no live member, on the Bar or in its
    // Floating window (Floating only while the row has a window — over the cap it is on the Bar, like a live tile).
    private void AppendKeptTiles(ref int nb, ref int nf)
    {
        _keptOnBar = 0;
        for (int r = 0; r < _keptTiles.Length; r++)
        {
            if (_keptSeen[r] == _keptStamp) continue;
            if (nb + nf >= MaxTiles) break;
            var t = _keptTiles[r];
            var where = ShowRules.Decide(true, _keptShowOn[r], IsPlacedMember(t.Kind, t.Id), false, false, false);
            if (where == Where.None) continue;
            if (where == Where.Bar) _keptOnBar++;
            Put(where, t, ref nb, ref nf);
        }
    }

    // A kept row's rank at the front of the Bar (any member, live or placeholder); int.MaxValue = not kept.
    private int KeptRank(in TrackedTile t)
        => _keptByMember.Count != 0 && _keptByMember.TryGetValue(PKey(t.Kind, t.Id), out int r) ? r : int.MaxValue;

    // The ICON's alpha multiplier (GameTextureElement.Opacity): an inactive kept buff / debuff dims its icon alone, by the
    // layout-editor sample amount; card, ring, bar and "-" stay bright (owner 2026-12-29). A kept skill is READY → bright.
    // Polled per frame: read in place, no struct copy.
    private float KeptIconFade(int idx)
    {
        if (!SlotValid(idx)) return 1f;
        ref readonly var t = ref _tiles[idx];
        return t.Kept && t.Kind != TileKind.Cooldown ? SampleFade : 1f;
    }
}
