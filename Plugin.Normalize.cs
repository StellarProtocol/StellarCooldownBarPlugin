using System;
using System.Collections.Generic;
using Stellar.Abstractions.Domain;

namespace Stellar.CooldownBar;

// Stale saved-id conversion (SelectionNormalizer.cs holds the pure mapping) + the eager table load it needs.
// Game tables load lazily, so this runs once per session at the first moment BOTH picker tables are loaded — from the
// Settings window's first shown refresh (SelListCount) or the eager world-entry load below — never in the constructor.
// It saves once, only when something changed, and logs one line.
//
// Eager load: the picker tables are otherwise built on the first Settings open. The skill table loads at world entry
// every session (the bar's cooldown → skill mapping uses it). The buff table only until the conversion has run once per
// install (config "track.normalized" records it) — and, in Placed mode, every session: Plugin.Placed.cs needs the groups. The reflection walks are time-sliced
// (Plugin.Settings.TableLoad.cs, ≤2.5 ms per tick), retried every 2 s while the game tables aren't ready.
public sealed partial class Plugin
{
    // 2 = list-membership rule (SelectionNormalizer.cs). v1 asked the game whether an id had a named row and so kept
    // sub-ids like 392301; installs already marked 1 run the conversion once more under the new rule.
    private const int NormalizeVersion = 2;
    private const long EagerTableRetryMs = 2000;

    private bool _normDone;            // this session's conversion ran
    private bool _normPersisted;       // config says a conversion has run on this install
    private long _eagerTablesAt;       // next eager-load attempt (Environment.TickCount64)

    // 2.5.0: the marker lives in "prof.normalized" (seeded from the old "track.normalized" by the migration), so the old key
    // is never written. The conversion runs on the ACTIVE profile, again after a profile switch (_normDone reset).
    private void InitNormalize() => _normPersisted = _cfg.Get(CooldownBarProfile.NormalizedKey, 0) >= NormalizeVersion;

    // Who needs the tables before Settings opens: the first conversion, Floating items and "Keep showing" items (both sets
    // are built from the groups — Plugin.Placed.cs / Plugin.Kept.cs).
    private bool NeedEagerTables => !_normPersisted || _anyFloatingPick || _anyKeptPick;

    // OnUpdate: a couple of bool tests in the common case. Loaded → only the (rate-limited) conversion, until it ran;
    // not loaded → load only what someone needs now. The SKILL table loads every session: the bar's live cooldown →
    // skill mapping is the list's (Plugin.Seen.cs ResolveNamedBaseSkill), so a 392301 cooldown matches the 3923 tick
    // from the first fight, not only after Settings was opened (one reflection walk per session, at world entry).
    // Time-sliced (Plugin.Settings.TableLoad.cs): each table walk advances at most EagerSliceMs per tick and publishes
    // only when complete; one step per tick (skill walk → buff walk → conversion), so no tick does two of them. The
    // one-shot walks cost 11–30 ms in a single world-entry tick before ([Hitch] stellar.cooldownbar, 2026-11-13).
    private const double EagerSliceMs = 2.5;
    private static readonly long EagerSliceTicks = (long)(System.Diagnostics.Stopwatch.Frequency * EagerSliceMs / 1000.0);

    private void TickEagerTables()
    {
        bool loaded = _stBaseLoaded && _buffTabLoaded;
        if (_stBaseLoaded && (loaded ? _normDone : !NeedEagerTables)) return;
        bool walking = _stJob != null || _btJob != null;
        long now = Environment.TickCount64;
        if (!walking && now < _eagerTablesAt) return;
        // World down mid-walk (zone load, logout): drop the half-read walk; it restarts once the world is back.
        if (_services.ClientState.Phase != GamePhase.World) { CancelTableLoads(); return; }
        long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + EagerSliceTicks;
        if (!_stBaseLoaded)
        {
            if (!StepSkillLoad(deadline)) return;            // budget spent: resume next tick
            AfterSkillLoad();                                // merged list + filter + placed set (cheap)
            if (!_stBaseLoaded) _eagerTablesAt = now + EagerTableRetryMs;   // tables not ready: retry in 2 s
            return;
        }
        if (NeedEagerTables && !_buffTabLoaded)
        {
            if (StepBuffLoad(deadline) && !_buffTabLoaded) _eagerTablesAt = now + EagerTableRetryMs;
            return;                                          // the conversion runs on its own tick, after both tables
        }
        TryNormalizeSelection();
    }

    private void TryNormalizeSelection()
    {
        if (_normDone || !_stBaseLoaded || !_buffTabLoaded) return;
        // Readiness: the tables themselves. A drop means "exists nowhere in the game tables", so both full id sets must be
        // built (an empty set = not loaded yet, never "everything is stale").
        if (_stCount == 0 || _dtCount + _btCount == 0 || _stAllSet.Count == 0 || _buffAllSet.Count == 0) return;
        _normDone = true;

        int converted = 0, dropped = 0;
        var skills  = SelectionNormalizer.Skills(_selection.SkillIds, _stListSet, _stAllSet, ref converted, ref dropped);
        var debuffs = SelectionNormalizer.Groups(_selection.DebuffIds, _dtMembers, _dtCount, _buffAllSet, ref converted, ref dropped);
        var buffs   = SelectionNormalizer.Groups(_selection.BuffIds,   _btMembers, _btCount, _buffAllSet, ref converted, ref dropped);

        // 2.4.1 could record a group rep whose raw name is the unnamed placeholder (any Show-hidden row) — it then made
        // every hidden buff count as tracked. Matching ignores such reps already; drop them from the config too. Here,
        // not in CooldownBarSelection.Load: raw names need the game table, which this pass has just confirmed loaded.
        int badReps = _selection.DropPlaceholderReps(_rawBuffNameFn);
        bool changed = !skills.SetEquals(_selection.SkillIds) || !debuffs.SetEquals(_selection.DebuffIds)
                       || !buffs.SetEquals(_selection.BuffIds) || badReps > 0;
        if (changed)
        {
            // Item settings follow the ids: a converted skill (392301 → 3923) keeps its Show on / size.
            var moved = new List<(int Id, ItemCfg Cfg)>();
            foreach (int id in _selection.SkillIds)
                if (_selection.HasItem(TileKind.Cooldown, id))
                {
                    int m = SelectionNormalizer.MapSkill(id, _stListSet, _stAllSet);
                    if (m != 0 && m != id) moved.Add((m, _selection.Item(TileKind.Cooldown, id)));
                }
            _selection.ReplaceSkills(skills);
            _selection.ReplaceDebuffs(debuffs);
            _selection.ReplaceBuffs(buffs);
            foreach (var (id, cfg) in moved) if (!_selection.HasItem(TileKind.Cooldown, id)) _selection.SetItem(TileKind.Cooldown, id, cfg);
        }
        // A list row's members share ONE setting (the migration stored a tile size on the row's representative only, and a
        // group completed above gained members without one): spread it, then forget settings of ids no longer picked.
        int spread = SpreadGroupItems(TileKind.Debuff, _dtMembers, _dtCount) + SpreadGroupItems(TileKind.Buff, _btMembers, _btCount);
        changed |= spread > 0 | _selection.PruneItems() > 0;
        if (changed || !_normPersisted)
        {
            _cfg.Set(CooldownBarProfile.NormalizedKey, NormalizeVersion);
            _normPersisted = true;
            SaveProfile();   // one save (also persists the marker set above)
        }
        if (changed)
        {
            // Re-sort the lists (ticked to the top) and recompute the counts / row caches; the placed set follows.
            ApplySkillTabFilter(_stFilter);
            ApplyDebuffTabFilter(_dtFilter);
            ApplyBuffTabFilter(_btFilter);
            OnTrackedChanged();   // Plugin.Placed.cs — the placed set follows
        }
        _services.Log.Info($"[CooldownBar] saved tracked ids normalised: converted {converted}, dropped {dropped}, placeholder group reps dropped {badReps}, item settings spread {spread}");
    }

    // Every member of a group gets the settings of its first member that has any (the representative first). Returns how
    // many members changed. Selection-change path (once per session / profile switch).
    private int SpreadGroupItems(TileKind kind, int[][] members, int count)
    {
        int n = 0;
        for (int g = 0; g < count; g++)
        {
            var ms = members[g];
            if (ms.Length < 2) continue;
            ItemCfg? cfg = null;
            foreach (int m in ms) if (_selection.HasItem(kind, m)) { cfg = _selection.Item(kind, m); break; }
            if (cfg is not { } c) continue;
            foreach (int m in ms)
                if (_selection.Item(kind, m) != c) { _selection.SetItem(kind, m, c); n++; }
        }
        return n;
    }
}
