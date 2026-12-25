using System;
using System.Collections.Generic;
using Stellar.Abstractions.Services;
using Xunit;

namespace Stellar.CooldownBar.Tests;

// Owner report 2026-11-21: "Physical Immunity" (55226) vanished from the picker. 2.4.1 bundled the raw Season-4 buff
// table (Chinese placeholder 气刃突刺计数), so every hidden buff got that one label. And because every hidden buff
// shares the placeholder as its RAW game name, a name group keyed on it would have tracked all ~10k of them.
// Since 2.5.0 the English text comes from the framework (IGameText); these tests pin the plugin's side of the contract
// with a fake that answers like the framework's GameTextService.
[Collection(EffectTextGameTextCollection.Name)]
public class PlaceholderBuffTests
{
    private sealed class FakeConfig : IConfigSection
    {
        public readonly Dictionary<string, object?> Store = new();
        public T? Get<T>(string key, T? defaultValue) => Store.TryGetValue(key, out var v) && v is T t ? t : defaultValue;
        public void Set<T>(string key, T value) => Store[key] = value;
        public void Save() { }
        public void SaveQuiet() { }
        public void RemoveByPrefix(string prefix) { }
    }

    // Answers like GameTextService (fw 2.33): placeholder list + the name → design → game name → "Buff <id>" chain.
    private sealed class FakeGameText : IGameText
    {
        public readonly Dictionary<int, (string? Name, string? Design)> Rows = new();
        public bool IsReady => true;
        public event Action Ready { add { } remove { } }
        public string? GetName(GameTextKind kind, int id) => Rows.TryGetValue(id, out var r) ? r.Name : null;
        public string? GetDesignName(GameTextKind kind, int id) => Rows.TryGetValue(id, out var r) ? r.Design : null;
        public string? GetDescription(GameTextKind kind, int id) => null;
        public EffectCategory GetEffectCategory(int buffId) => default;
        public bool IsPlaceholderName(string? name) => string.IsNullOrWhiteSpace(name) || name == PhEn || name == PhCn;
        public string ResolveDisplayName(GameTextKind kind, int id, string? gameName, out bool isDesignFallback)
        {
            isDesignFallback = false;
            bool has = Rows.TryGetValue(id, out var row);
            if (!IsPlaceholderName(gameName) && (!has || row.Name != null)) return gameName!;
            if (has && row.Name != null) return row.Name;
            if (has && row.Design != null) { isDesignFallback = true; return row.Design; }
            if (!string.IsNullOrWhiteSpace(gameName)) return gameName!;
            return "Buff " + id;
        }
    }

    private const string PhEn = "Spirit Blade Thrust count";
    private const string PhCn = "气刃突刺计数";
    private const int PhysImmunity = 55226, PhysImmunity2 = 683314, OtherHidden = 201;

    private static void WithGameText(IGameText? gt, Action body)
    {
        var old = EffectText.GameText;
        EffectText.GameText = gt;
        try { body(); } finally { EffectText.GameText = old; }
    }

    [Fact]
    public void A_placeholder_named_buff_resolves_through_the_framework_to_its_design_name()
    {
        var gt = new FakeGameText();
        gt.Rows[PhysImmunity]  = (null, "Physical immunity BUFF");
        gt.Rows[PhysImmunity2] = (null, "Physical immunity buff");
        WithGameText(gt, () =>
        {
            // The live game hands the placeholder as the buff's own name; the label must be the distinct design name.
            Assert.Equal("Physical immunity BUFF", EffectText.ResolveLabel(PhysImmunity, PhEn));
            Assert.Equal("Physical immunity buff", EffectText.ResolveLabel(PhysImmunity2, PhCn));
            // A row the table lacks never labels as the placeholder.
            Assert.Equal("Buff 10104", EffectText.ResolveLabel(10104, PhCn));
        });
    }

    [Fact]
    public void Placeholder_check_works_with_and_without_the_framework_and_never_flags_an_empty_name()
    {
        foreach (var gt in new IGameText?[] { null, new FakeGameText() })
            WithGameText(gt, () =>
            {
                Assert.True(EffectText.IsPlaceholderName(PhEn));
                Assert.True(EffectText.IsPlaceholderName(PhCn));
                Assert.False(EffectText.IsPlaceholderName(""));     // "no name" is CooldownBarSelection's own case
                Assert.False(EffectText.IsPlaceholderName(null));
                Assert.False(EffectText.IsPlaceholderName("Potion"));
            });
    }

    [Theory]
    [InlineData(PhEn)]
    [InlineData(PhCn)]
    [InlineData("")]
    public void A_group_whose_raw_name_is_a_placeholder_or_empty_is_never_recorded(string raw)
    {
        var sel = CooldownBarSelection.Load(new FakeConfig());
        sel.SetBuffGroup(PhysImmunity, raw, true, _ => raw);
        Assert.Empty(sel.BuffGroupReps);
        Assert.False(sel.IsBuffGroupTracked(raw, _ => raw));
    }

    [Fact]
    public void A_saved_placeholder_rep_tracks_nothing_and_is_dropped()
    {
        var cfg = new FakeConfig();
        cfg.Store["track.buffs"] = new[] { PhysImmunity };
        cfg.Store["track.buffGroups"] = new[] { PhysImmunity };   // what 2.4.1 saved when the row was ticked
        var sel = CooldownBarSelection.Load(cfg);
        Func<int, string> raw = _ => PhEn;                         // every hidden buff's raw game name
        Assert.False(sel.IsBuffGroupTracked(raw(OtherHidden), raw));
        Assert.Equal(1, sel.DropPlaceholderReps(raw));
        Assert.Empty(sel.BuffGroupReps);
        Assert.True(sel.IsBuffTracked(PhysImmunity));              // the ticked row itself stays ticked by id
        Assert.False(sel.IsBuffTracked(OtherHidden));
    }

    [Fact]
    public void An_empty_named_rep_is_kept_by_the_drop()
    {
        var cfg = new FakeConfig();
        cfg.Store["track.buffGroups"] = new[] { KnownSeasonGroups.PotionRep };
        var sel = CooldownBarSelection.Load(cfg);
        Assert.Equal(0, sel.DropPlaceholderReps(_ => ""));   // "" = the raw-name read failed, not the placeholder
    }
}

// EffectText.GameText is a static the tests swap; every class that reads it runs in this one serial collection.
[CollectionDefinition(Name)]
public sealed class EffectTextGameTextCollection { public const string Name = "EffectText.GameText"; }
