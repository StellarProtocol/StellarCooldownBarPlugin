using System;
using System.Collections.Generic;
using System.Linq;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>How the checked list for a type was interpreted BEFORE 2.5.0 (Only ticked / All except ticked). Read only
/// by the one-time migration (CooldownBarProfile.Migration.cs); the 2.5.0 model is Show all + per-item ShowOn.</summary>
internal enum TrackMode
{
    /// <summary>Show only items that are checked (default — preserves existing behaviour).</summary>
    IncludeOnly  = 0,
    /// <summary>Show every active item EXCEPT the ones that are checked.</summary>
    ExcludeBelow = 1,
}

/// <summary>
/// Persisted user selection for the CooldownBar: the "Always show" (picked) skill cooldowns, debuffs and buffs, each
/// picked item's settings (<see cref="ItemCfg"/>: Show on / Floating style / size), plus an imagine opt-out set so
/// auto-tracking an Imagine-lockout debuff never overrides a user who un-ticked it.
/// Unity-free — unit-testable. Stored as arrays in the "cooldownbar" config section, under a key prefix (2.5.0: one
/// prefix per profile, "p&lt;id&gt;."; the pre-2.5.0 keys have no prefix and are only READ, by the migration).
/// </summary>
internal sealed class CooldownBarSelection
{
    private readonly HashSet<int> _skills = new();
    private readonly HashSet<int> _debuffs = new();
    private readonly HashSet<int> _buffs   = new();
    private readonly HashSet<int> _imagineOptOut = new();

    // Per picked MEMBER id (ShowRules.Key(kind, id)), non-default settings only — absent = ItemCfg.Default. Keyed per member
    // (not per list row) so the bar's 10 Hz decision for a live effect needs no table (a group's row writes every member).
    // A buff that is picked only through its NAME group (a member a later season adds) reads its group representative's.
    private readonly Dictionary<long, ItemCfg> _items = new();

    /// <summary>The settings of picked member <paramref name="id"/> (Default when it has none stored).</summary>
    public ItemCfg Item(TileKind kind, int id)
        => _items.TryGetValue(ShowRules.Key(kind, id), out var c) ? c : ItemCfg.Default;

    /// <summary>True when <paramref name="id"/> has stored (non-default) settings.</summary>
    public bool HasItem(TileKind kind, int id) => _items.ContainsKey(ShowRules.Key(kind, id));

    /// <summary>Sets one member's settings (Default = forget). Call for every member of a list row.</summary>
    public void SetItem(TileKind kind, int id, ItemCfg cfg)
    {
        long k = ShowRules.Key(kind, id);
        if (cfg.IsDefault) _items.Remove(k); else _items[k] = cfg;
    }

    /// <summary>Every stored item (read-only view; enumerate, never mutate through it).</summary>
    public IReadOnlyDictionary<long, ItemCfg> Items => _items;

    /// <summary>The settings for a live buff: its own, else — picked through its name group only — the representative's.</summary>
    public ItemCfg BuffItem(int baseId, string? rawName, Func<int, string> rawNameOf)
    {
        if (_items.TryGetValue(ShowRules.Key(TileKind.Buff, baseId), out var c)) return c;
        if (_buffs.Contains(baseId) || _buffGroupReps.Count == 0 || !Groupable(rawName)) return ItemCfg.Default;
        foreach (var rep in _buffGroupReps)
            if (string.Equals(rawNameOf(rep), rawName, StringComparison.Ordinal)) return Item(TileKind.Buff, rep);
        return ItemCfg.Default;
    }

    public TrackMode SkillMode  { get; private set; } = TrackMode.IncludeOnly;
    public TrackMode DebuffMode { get; private set; } = TrackMode.IncludeOnly;
    public TrackMode BuffMode   { get; private set; } = TrackMode.IncludeOnly;

    public void SetSkillMode(TrackMode m)  => SkillMode  = m;
    public void SetDebuffMode(TrackMode m) => DebuffMode = m;
    public void SetBuffMode(TrackMode m)   => BuffMode   = m;

    /// <summary>Returns true when the skill cooldown with <paramref name="skillId"/> is in the tracked set.</summary>
    public bool IsCooldownTracked(int skillId) => _skills.Contains(skillId);

    /// <summary>Returns true when the debuff with <paramref name="baseId"/> is in the tracked set.</summary>
    public bool IsDebuffTracked(int baseId) => _debuffs.Contains(baseId);

    /// <summary>Returns true when the buff with <paramref name="baseId"/> is in the tracked set.</summary>
    public bool IsBuffTracked(int baseId) => _buffs.Contains(baseId);

    // GROUP intent (owner 2026-11-20: Season-4 Potion/Cuisine never showed). Settings tick buffs by NAME group, but only
    // the ids existing at the time were saved. A group ticked as a whole is also kept as one representative buff id;
    // any buff whose RAW game name equals the representative's counts as tracked, so the group follows every member a
    // later season adds. An id, not a name string: names are in the client's language.
    private readonly HashSet<int> _buffGroupReps = new();

    /// <summary>Representative ids of the buff name groups ticked as a whole.</summary>
    public IReadOnlyCollection<int> BuffGroupReps => _buffGroupReps;

    // A raw name that can NOT key a group: empty, or the game's unnamed placeholder. Every hidden / internal buff (~10k)
    // carries the same placeholder raw Name, while Settings groups them by their distinct translated NameDesign label
    // (Show hidden). Keyed on the raw name, ticking ONE such row ("Physical immunity BUFF") would count every hidden buff
    // as tracked. Those rows stay tracked by id only (2.4.2).
    private static bool Groupable(string? rawName) => !string.IsNullOrEmpty(rawName) && !EffectText.IsPlaceholderName(rawName);

    /// <summary>True when <paramref name="rawName"/> is the raw game name of a ticked group's representative.</summary>
    public bool IsBuffGroupTracked(string? rawName, Func<int, string> rawNameOf)
    {
        if (_buffGroupReps.Count == 0 || !Groupable(rawName)) return false;
        // A placeholder-named rep can't match here: rawName is already known not to be a placeholder (or empty).
        foreach (var rep in _buffGroupReps)
            if (string.Equals(rawNameOf(rep), rawName, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Ticks/unticks a whole buff name group: on records <paramref name="repId"/> (never for an empty or
    /// placeholder raw name — see <see cref="Groupable"/>); off drops every representative whose raw name is
    /// <paramref name="rawName"/> (the group may have been recorded through another member).</summary>
    public void SetBuffGroup(int repId, string rawName, bool on, Func<int, string> rawNameOf)
    {
        if (on) { if (Groupable(rawName)) _buffGroupReps.Add(repId); return; }
        _buffGroupReps.RemoveWhere(rep => rep == repId || (rawName.Length > 0 && string.Equals(rawNameOf(rep), rawName, StringComparison.Ordinal)));
    }

    /// <summary>Drops every representative whose raw name is the unnamed placeholder — reps 2.4.1 recorded before the
    /// guard. Returns how many were dropped. The reps' ids stay in the per-id set, so those rows stay ticked.
    /// An EMPTY raw name is NOT dropped: the raw-name lookup also answers "" when its own table read failed, and dropping
    /// then would lose a real group (Potion). An empty-named rep is inert anyway — <see cref="IsBuffGroupTracked"/>
    /// never matches an empty name.</summary>
    public int DropPlaceholderReps(Func<int, string> rawNameOf)
        => _buffGroupReps.RemoveWhere(rep => EffectText.IsPlaceholderName(rawNameOf(rep)));

    /// <summary>Adds or removes <paramref name="skillId"/> from the tracked-cooldowns set. Removing forgets its settings.</summary>
    public void SetCooldown(int skillId, bool on)
    {
        if (on) _skills.Add(skillId); else { _skills.Remove(skillId); _items.Remove(ShowRules.Key(TileKind.Cooldown, skillId)); }
    }

    /// <summary>Adds or removes <paramref name="baseId"/> from the tracked-buffs set. Removing forgets its settings.</summary>
    public void SetBuff(int baseId, bool on)
    {
        if (on) _buffs.Add(baseId); else { _buffs.Remove(baseId); _items.Remove(ShowRules.Key(TileKind.Buff, baseId)); }
    }

    /// <summary>
    /// Adds or removes <paramref name="baseId"/> from the tracked-debuffs set.
    /// Removing records it in the imagine opt-out set (and forgets its settings); re-adding clears it.
    /// </summary>
    public void SetDebuff(int baseId, bool on)
    {
        if (on) { _debuffs.Add(baseId); _imagineOptOut.Remove(baseId); }
        else    { _debuffs.Remove(baseId); _imagineOptOut.Add(baseId); _items.Remove(ShowRules.Key(TileKind.Debuff, baseId)); }
    }

    /// <summary>The raw tracked ids per kind (read-only views; enumerate, never mutate through them).</summary>
    public IReadOnlyCollection<int> SkillIds  => _skills;
    public IReadOnlyCollection<int> DebuffIds => _debuffs;
    public IReadOnlyCollection<int> BuffIds   => _buffs;

    /// <summary>Replace a kind's whole tracked set (the stale-id normalisation, Plugin.Normalize.cs). Debuffs: every id
    /// now tracked leaves the imagine opt-out set, exactly as ticking it by hand would.</summary>
    public void ReplaceSkills(IEnumerable<int> ids)  { _skills.Clear();  _skills.UnionWith(ids); }
    public void ReplaceBuffs(IEnumerable<int> ids)   { _buffs.Clear();   _buffs.UnionWith(ids); }
    public void ReplaceDebuffs(IEnumerable<int> ids)
    {
        _debuffs.Clear();
        _debuffs.UnionWith(ids);
        _imagineOptOut.ExceptWith(_debuffs);
    }

    /// <summary>Number of tracked (ticked) ids per kind — raw ids, not name groups.</summary>
    public int SkillCount  => _skills.Count;
    public int DebuffCount => _debuffs.Count;
    public int BuffCount   => _buffs.Count;

    /// <summary>"Untick all" for one kind. Debuffs go through <see cref="SetDebuff"/> so every cleared id is also
    /// recorded as an imagine opt-out — exactly like unticking each row by hand (auto-track never re-ticks them).</summary>
    public void ClearSkills() { foreach (var id in _skills.ToArray()) SetCooldown(id, false); }
    public void ClearBuffs()  { foreach (var id in _buffs.ToArray()) SetBuff(id, false); }
    public void ClearDebuffs()
    {
        foreach (var id in _debuffs.ToArray()) SetDebuff(id, false);
    }

    /// <summary>True when an imagine-lockout debuff should be auto-tracked (not already tracked, not opted out).</summary>
    public bool ShouldAutoTrackImagine(int baseId) =>
        !_debuffs.Contains(baseId) && !_imagineOptOut.Contains(baseId);

    /// <summary>Auto-track an imagine-lockout debuff on first sight (no-op when already tracked or opted out).</summary>
    public void AutoTrackImagine(int baseId)
    {
        if (ShouldAutoTrackImagine(baseId)) _debuffs.Add(baseId);
    }

    /// <summary>Populates a new <see cref="CooldownBarSelection"/> from a persisted config section. <paramref name="prefix"/>
    /// "" = the pre-2.5.0 keys (+ their Only ticked / All except modes); "p&lt;id&gt;." = a 2.5.0 profile.</summary>
    public static CooldownBarSelection Load(IConfigSection cfg, string prefix = "")
    {
        var sel = new CooldownBarSelection();
        foreach (var id in cfg.Get(prefix + "track.skills",        Array.Empty<int>()) ?? Array.Empty<int>()) sel._skills.Add(id);
        foreach (var id in cfg.Get(prefix + "track.debuffs",       Array.Empty<int>()) ?? Array.Empty<int>()) sel._debuffs.Add(id);
        foreach (var id in cfg.Get(prefix + "track.buffs",         Array.Empty<int>()) ?? Array.Empty<int>()) sel._buffs.Add(id);
        var groups = cfg.Get<int[]?>(prefix + "track.buffGroups", null);
        if (groups != null)
            foreach (var rep in groups) sel._buffGroupReps.Add(rep);
        else
            // Saved before group tracking: a group whose EVERY Season-3 member is ticked was ticked as a whole.
            foreach (var (rep, members) in KnownSeasonGroups.Buffs)
                if (Array.TrueForAll(members, sel._buffs.Contains)) sel._buffGroupReps.Add(rep);
        foreach (var id in cfg.Get(prefix + "track.imagineOptOut", Array.Empty<int>()) ?? Array.Empty<int>()) sel._imagineOptOut.Add(id);
        var ik = cfg.Get(prefix + "items.keys", Array.Empty<long>()) ?? Array.Empty<long>();
        var iv = cfg.Get(prefix + "items.vals", Array.Empty<int>()) ?? Array.Empty<int>();
        for (int i = 0; i < ik.Length && i < iv.Length; i++)
        {
            var c = ItemCfg.Unpack(iv[i]);
            if (!c.IsDefault) sel._items[ik[i]] = c;
        }
        sel.SkillMode  = (TrackMode)cfg.Get(prefix + "mode.skills",  0);
        sel.DebuffMode = (TrackMode)cfg.Get(prefix + "mode.debuffs", 0);
        sel.BuffMode   = (TrackMode)cfg.Get(prefix + "mode.buffs",   0);
        return sel;
    }

    /// <summary>Persists every set (and the modes — pre-2.5.0 layout) and calls <see cref="IConfigSection.Save"/>.
    /// 2.5.0 never writes the unprefixed keys (downgrade safety); this overload stays for the tests.</summary>
    public void Save(IConfigSection cfg)
    {
        Write(cfg, "");
        cfg.Set("mode.skills",  (int)SkillMode);
        cfg.Set("mode.debuffs", (int)DebuffMode);
        cfg.Set("mode.buffs",   (int)BuffMode);
        cfg.Save();
    }

    /// <summary>Writes the sets + item settings under <paramref name="prefix"/> (in memory; the caller saves).</summary>
    public void Write(IConfigSection cfg, string prefix)
    {
        cfg.Set(prefix + "track.skills",        _skills.ToArray());
        cfg.Set(prefix + "track.debuffs",       _debuffs.ToArray());
        cfg.Set(prefix + "track.buffs",         _buffs.ToArray());
        cfg.Set(prefix + "track.buffGroups",    _buffGroupReps.ToArray());
        cfg.Set(prefix + "track.imagineOptOut", _imagineOptOut.ToArray());
        var keys = new long[_items.Count];
        var vals = new int[_items.Count];
        int i = 0;
        foreach (var kv in _items) { keys[i] = kv.Key; vals[i] = kv.Value.Pack(); i++; }
        cfg.Set(prefix + "items.keys", keys);
        cfg.Set(prefix + "items.vals", vals);
    }

    /// <summary>A deep copy (profile "New → Copy of …").</summary>
    public CooldownBarSelection Clone()
    {
        var c = new CooldownBarSelection
        {
            SkillMode = SkillMode, DebuffMode = DebuffMode, BuffMode = BuffMode,
        };
        c._skills.UnionWith(_skills); c._debuffs.UnionWith(_debuffs); c._buffs.UnionWith(_buffs);
        c._imagineOptOut.UnionWith(_imagineOptOut); c._buffGroupReps.UnionWith(_buffGroupReps);
        foreach (var kv in _items) c._items[kv.Key] = kv.Value;
        return c;
    }

    /// <summary>Drops stored settings of ids that are no longer picked (an id can leave the sets by a conversion).</summary>
    public int PruneItems()
    {
        List<long>? drop = null;
        foreach (var k in _items.Keys)
        {
            int id = ShowRules.IdOf(k);
            bool picked = ShowRules.KindOf(k) switch
            {
                TileKind.Cooldown => _skills.Contains(id),
                TileKind.Debuff   => _debuffs.Contains(id),
                _                 => _buffs.Contains(id) || _buffGroupReps.Contains(id),
            };
            if (!picked) (drop ??= new List<long>()).Add(k);
        }
        if (drop != null) foreach (var k in drop) _items.Remove(k);
        return drop?.Count ?? 0;
    }
}
