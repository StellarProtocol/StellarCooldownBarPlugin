using System;
using System.Collections.Generic;
using System.Reflection;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

internal static partial class BuffTrackPatch
{
    // ── Show-hidden: full (unfiltered) buff list source ──────────────────────────
    // When ShowHidden is on the bar reads the FULL server buff list (pBuffList_ / buffList_) instead of the game's
    // display-filtered "showed" list (pShowedBuffList_ / showedBuffList_), so icon-less / internal buffs appear.
    // Both list getters resolve once and are bound to delegates (the showed one via ResolveShowedList in .Resolve.cs, the full one here);
    // RefreshActiveBuffs picks between them at read-time from this flag. 2.5.0: on while the debuff OR the buff type has
    // "Show hidden items" on (Plugin.Profile.cs ApplyReadMode); the bar then filters hidden ones per type.
    internal static bool ShowHidden;

    // Picked buff / debuff ids (the Always-show list): a picked hidden effect ALWAYS shows, so with ShowHidden off the
    // always-shown pass below also upserts these from the full list. Replaced on a selection change, never per refresh.
    internal static readonly HashSet<int> PickedIds = new();

    private static Func<object, object?>? _getFullBuffList;
    private static bool                   _fullListResolved;

    // Prefer the FULL unfiltered lists (mirrors TargetLens' ResolveShowedList priority), showed lists only as fallback.
    private static void ResolveFullBuffList(object comp)
    {
        _fullListResolved = true;
        PropertyInfo? best = null; int bestPrio = 99;
        foreach (var p in comp.GetType().GetProperties(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
        {
            int prio = p.Name switch { "pBuffList_" => 0, "buffList_" => 1, "pShowedBuffList_" => 2, "showedBuffList_" => 3, _ => 99 };
            if (prio < bestPrio) { best = p; bestPrio = prio; if (bestPrio == 0) break; }
        }
        _getFullBuffList = Getters.Obj(best);
    }

    // The server buff list to iterate this refresh: full (unfiltered) when ShowHidden, else the display-filtered list.
    private static object? GetActiveServerList(object comp)
    {
        if (ShowHidden)
        {
            if (!_fullListResolved) ResolveFullBuffList(comp);
            return _getFullBuffList?.Invoke(comp);
        }
        if (!_showedListResolved) ResolveShowedList();
        return _getShowedBuffList?.Invoke(comp);
    }

    // ── Always-shown overrides while Show-hidden is OFF ─────────────────────────
    // A curated AlwaysShow buff (EffectText.cs, e.g. Dreamlike Arrow Rain) is a hidden placeholder row, so the game's
    // display-filtered list may leave it out. With Show-hidden off, one extra walk of the FULL list upserts only those
    // ids (an int read + a set lookup per buff; no allocation). Own accessor cache: the full list's type can differ from
    // the showed list's, and sharing one cache would re-bind both every refresh.
    private static Type?                       _aswListType;
    private static Func<object, long>?         _aswCount;
    private static Func<object, int, object?>? _aswItem;

    private static void UpsertAlwaysShown(object comp, HashSet<int> live)
    {
        if (ShowHidden || EffectText.AlwaysShownIds.Count == 0 && PickedIds.Count == 0) return;   // ON: the main pass already reads the full list
        if (!_fullListResolved) ResolveFullBuffList(comp);
        var list = _getFullBuffList?.Invoke(comp);
        if (list == null || !EnsureListAccess(list, ref _aswListType, ref _aswCount, ref _aswItem)) return;
        for (int i = 0, n = (int)_aswCount!(list); i < n; i++)
        {
            var item = ItemAt(_aswItem!, list, i);
            if (item == null) continue;
            if (!_buffItemFieldsResolved) ResolveBuffItemFields(item);
            if (_bItemUuid == null || _bItemBaseId == null) return;
            int baseId = (int)_bItemBaseId(item);
            if (!EffectText.AlwaysShownIds.Contains(baseId) && !PickedIds.Contains(baseId)) continue;
            int uuid = (int)_bItemUuid(item);
            if (uuid == 0 || !live.Add(uuid)) continue;   // already read by the showed-list pass
            int layer     = _bItemLayer      != null ? (int)_bItemLayer(item)  : 1;
            int level     = _bItemLevel      != null ? (int)_bItemLevel(item)  : 0;
            long durMs    = _bItemDuration   != null ? _bItemDuration(item)    : 0L;
            long createMs = _bItemCreateTime != null ? _bItemCreateTime(item)  : 0L;
            UpsertServerBuff(uuid, baseId, layer, level, durMs, createMs);
        }
    }

    // Reset the show-hidden list caches on Uninstall (called from BuffTrackPatch.cs Uninstall).
    private static void ResetShowHiddenCaches()
    {
        _getFullBuffList = null; _fullListResolved = false;
        _aswListType = null; _aswCount = null; _aswItem = null;
    }

    // ── Server clock (true buff remaining = CreateTime + Duration − serverNow) ────
    // Ported from TargetBuffTracker.ServerNowMs / ComputeSnapRemain. Seeding SnapRemain at full duration is only
    // correct for a just-created buff; a re-polled buff (or one re-synced with a changed CreateTime on a zone change)
    // is usually partway through its life, so full-duration seeding over-reads remaining — and on a zone change
    // re-syncs the tile back to full. The game itself computes remaining as CreateTime + Duration − serverNow (all
    // ms, server-synced Unix epoch); mirror that. See Buff-Tracking.md §7.
    // ⛔ Do NOT reflect into the game's ZServerTime singleton for "now" (the old path here did GetSingleton +
    // GetServerTime): touching that instance from a plugin stalls its heartbeat, freezing the ping HUD at 0 ms AND
    // day/night game-wide (Server-Clock-and-Ping-HUD.md). The framework's interpolated clock
    // IPluginServices.CombatSnapshot.ServerNowMs is the same Unix-epoch-ms domain and never touches ZServerTime;
    // Plugin hands it in at Install. 0 = not yet synced → ComputeSnapRemain's ≥1.6e12 guard falls back to full.
    private static Func<long>? _serverNowMs;

    private static long ServerNowMs()
    {
        var f = _serverNowMs;
        if (f == null) return 0L;
        try { return f(); } catch { return 0L; }
    }

    // True remaining seconds from the server clock: CreateTime + Duration − serverNow (all ms, same epoch),
    // clamped to [0, full]. Falls back to full duration (old behavior) unless BOTH the server clock AND the
    // create time are plausible synced Unix-epoch ms (≥ 1.6e12 ≈ 2020-09):
    //  • serverNow guard — the framework clock reads 0 (and ZServerTime a 1970 value) before the first sync; trusting it
    //    would hide every timed buff until sync.
    //  • createMs guard — server buffs (BuffItem.CreateTime) are verified server-epoch, but client buffs
    //    (ClientBuffInfo.CreateTime, double→long) have an UNVERIFIED epoch. If it were a small game-time value,
    //    createMs + durMs − serverNow would be hugely negative and hide every client buff (worse than the original
    //    bug). This guard keeps the client path on full-duration fallback until/unless its epoch is confirmed.
    private static float ComputeSnapRemain(long durMs, long createMs, long serverNow)
    {
        if (durMs <= 0) return -1f;                       // permanent → no timer
        if (serverNow >= 1_600_000_000_000L && createMs >= 1_600_000_000_000L)
        {
            float remain = (createMs + durMs - serverNow) / 1000f;
            float full   = durMs / 1000f;
            return remain < 0f ? 0f : (remain > full ? full : remain);   // clamp [0, full]
        }
        return durMs / 1000f;                             // pre-sync / unverified-epoch client buff → full (unchanged)
    }

    private static MethodInfo?   _miGetBuffTable;
    private static object?       _buffTableInst;
    private static MethodInfo?   _miGetBuffRow;
    private static PropertyInfo? _piBuffRowName;
    private static PropertyInfo? _piBuffRowIcon;
    private static PropertyInfo? _piBuffRowVisible;
    private static PropertyInfo? _piBuffRowType;
    private static PropertyInfo? _piBuffRowSkillId;
    private static bool          _tableReflResolved;

    private static object?       _skillTableInst;
    private static MethodInfo?   _miGetSkillRow;
    private static PropertyInfo? _piSkillRowName;
    private static bool          _skillTableResolved;

    // Table rows are only looked up on (re)init of a buff identity — rare — so these stay reflection; the arg array is
    // shared (main thread only) instead of a new object[] per lookup.
    private static readonly object[] _rowArgs = new object[1];

    private static void ResetTableCaches()
    {
        _tableReflResolved = false;
        _miGetBuffTable = _miGetBuffRow = null; _buffTableInst = null;
        _rawNameCache.Clear();
        _piBuffRowName = _piBuffRowIcon = _piBuffRowVisible = _piBuffRowType = _piBuffRowSkillId = null;
        _skillTableResolved = false;
        _skillTableInst = null; _miGetSkillRow = null; _piSkillRowName = null;
        _rowArgs[0] = null!;
    }

    // Raw game Name per buff id, cached: the bar's per-frame group check (Plugin.Seen.cs) and Settings' ticked state
    // resolve a group representative's name through here, and a reflective row read per frame would be a hot-path cost.
    private static readonly Dictionary<int, string> _rawNameCache = new();

    /// <summary>The buff's RAW game Name (empty when the table is not ready or the row is unknown; not cached then).</summary>
    public static string RawBuffName(int baseId)
    {
        if (_rawNameCache.TryGetValue(baseId, out var n)) return n;
        GetBuffInfo(baseId, out _, out _, out _, out _, out _, out var raw);
        if (raw.Length > 0) _rawNameCache[baseId] = raw;
        return raw;
    }

    private static void GetBuffInfo(int baseId, out string name, out int? visible, out int? buffType, out int skillId, out bool hidden)
        => GetBuffInfo(baseId, out name, out visible, out buffType, out skillId, out hidden, out _);

    private static void GetBuffInfo(int baseId, out string name, out int? visible, out int? buffType, out int skillId, out bool hidden, out string rawName)
    {
        name = ""; visible = null; buffType = null; skillId = 0; hidden = false; rawName = "";
        if (!_tableReflResolved) ResolveBuffTable();
        if (_miGetBuffRow == null || _buffTableInst == null) return;   // table not ready → leave hidden=false so real buffs aren't hidden by a transient miss
        try
        {
            var args = _rowArgs; args[0] = baseId;                     // reused arg array (reinit-only path; low rate)
            var row = _miGetBuffRow.Invoke(_buffTableInst, args);
            if (row == null) return;                                    // row not resolvable → hidden stays false (bias to NOT hiding)
            var t = row.GetType();
            _piBuffRowName    ??= t.GetProperty("Name",     BindingFlags.Public | BindingFlags.Instance);
            _piBuffRowIcon    ??= t.GetProperty("Icon",     BindingFlags.Public | BindingFlags.Instance);
            _piBuffRowVisible ??= t.GetProperty("Visible",  BindingFlags.Public | BindingFlags.Instance);
            _piBuffRowType    ??= t.GetProperty("BuffType", BindingFlags.Public | BindingFlags.Instance);
            _piBuffRowSkillId ??= t.GetProperty("SkillId",  BindingFlags.Public | BindingFlags.Instance);
            // Resolve to the translated display label (game Name for real buffs, NameDesign for hidden / placeholder-
            // named ones) so a hidden buff's BuffName is never empty. The hidden flag — NOT the (never-empty) label —
            // is what the bar's off-mode gate uses; compute it from the RAW row exactly like the settings list does
            // (empty game Name OR empty Icon = an internal/hidden buff that off-mode must not render).
            string gameName = (string?)(_piBuffRowName?.GetValue(row)) ?? "";
            string icon     = (string?)(_piBuffRowIcon?.GetValue(row)) ?? "";
            hidden   = string.IsNullOrEmpty(gameName) || string.IsNullOrEmpty(icon);
            rawName  = gameName;
            name     = EffectText.ResolveLabel(baseId, gameName);
            visible  = (int?)(_piBuffRowVisible?.GetValue(row));
            buffType = (int?)(_piBuffRowType?.GetValue(row));
            // Curated override (EffectText.cs), the same decision the picker makes: AlwaysShow = not hidden (the off-mode
            // bar keeps it), AsBuff = BuffType 1 "Gain", so the bar's buff pass (not the debuff pass) picks it up.
            if (EffectText.TryGetOverride(baseId, out var ov))
            {
                if (ov.AlwaysShow) hidden = false;
                if (ov.AsBuff) buffType = 1;
            }
            skillId  = (int?)(_piBuffRowSkillId?.GetValue(row)) ?? 0;
        }
        catch { }
    }

    private static void ResolveBuffTable()
    {
        _tableReflResolved = true;
        var t = StellarInterop.FindType("Bokura.BuffTableBase") ?? StellarInterop.FindType("BuffTableBase");
        if (t == null) return;
        foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (m.Name != "GetTable") continue;
            var ps = m.GetParameters();
            if (ps.Length == 1 && ps[0].ParameterType == typeof(bool)) { _miGetBuffTable = m; break; }
        }
        if (_miGetBuffTable == null) return;
        try { _buffTableInst = _miGetBuffTable.Invoke(null, new object[] { false }); }
        catch (Exception ex) { _log?.Invoke($"[Buff] GetTable threw: {ex.InnerException?.Message ?? ex.Message}"); return; }
        if (_buffTableInst == null) return;
        foreach (var m in _buffTableInst.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (m.Name != "get_Item") continue;
            var ps = m.GetParameters();
            if (ps.Length == 1 && ps[0].ParameterType == typeof(int)) { _miGetBuffRow = m; break; }
        }
    }

    private static string GetSkillName(int skillId)
    {
        if (skillId <= 0) return "";
        if (!_skillTableResolved) ResolveSkillTable();
        if (_miGetSkillRow == null || _skillTableInst == null) return "";
        try
        {
            var args = _rowArgs; args[0] = skillId;                    // reused arg array
            var row = _miGetSkillRow.Invoke(_skillTableInst, args);
            if (row == null) return "";
            _piSkillRowName ??= row.GetType().GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
            return (string?)(_piSkillRowName?.GetValue(row)) ?? "";
        }
        catch { return ""; }
    }

    private static void ResolveSkillTable()
    {
        _skillTableResolved = true;
        var t = StellarInterop.FindType("Bokura.SkillTableBase") ?? StellarInterop.FindType("SkillTableBase");
        if (t == null) return;
        foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (m.Name != "GetTable") continue;
            var ps = m.GetParameters();
            if (ps.Length == 1 && ps[0].ParameterType == typeof(bool))
            { try { _skillTableInst = m.Invoke(null, new object[] { false }); } catch { } break; }
        }
        if (_skillTableInst == null) return;
        foreach (var m in _skillTableInst.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (m.Name != "get_Item") continue;
            var ps = m.GetParameters();
            if (ps.Length == 1 && ps[0].ParameterType == typeof(int)) { _miGetSkillRow = m; break; }
        }
    }
}
