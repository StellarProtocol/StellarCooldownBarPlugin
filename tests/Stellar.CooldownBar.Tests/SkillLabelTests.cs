using System;
using System.Collections.Generic;
using Stellar.Abstractions.Services;
using Xunit;

namespace Stellar.CooldownBar.Tests;

// Owner report 2026-12-25: skill names never went through the framework game text, so an unnamed skill (1202: empty
// runtime Name, raw table filler 场地标记01) showed "Skill 1202" although the framework has its English design name
// "Boyce ATK 02". EffectText.ResolveSkillLabel is the skill twin of ResolveLabel; these pin its chain.
[Collection(EffectTextGameTextCollection.Name)]
public class SkillLabelTests
{
    private const string SkillFiller = "场地标记01";
    private const int Boyce = 1202, Unknown = 999999, Named = 1001;

    // Answers like GameTextService for skills: real game name → English name → English design name → game name →
    // "Skill <id>". OldFramework = fw ≤ 2.42, whose placeholder list lacked the skill filler (so it was a "real" name).
    private sealed class FakeGameText : IGameText
    {
        public readonly Dictionary<int, (string? Name, string? Design, string? Desc)> Rows = new();
        public bool OldFramework;
        public bool IsReady => true;
        public event Action Ready { add { } remove { } }
        public string? GetName(GameTextKind kind, int id) => Rows.TryGetValue(id, out var r) ? r.Name : null;
        public string? GetDesignName(GameTextKind kind, int id) => Rows.TryGetValue(id, out var r) ? r.Design : null;
        public string? GetDescription(GameTextKind kind, int id) => Rows.TryGetValue(id, out var r) ? r.Desc : null;
        public EffectCategory GetEffectCategory(int buffId) => default;
        public bool IsPlaceholderName(string? name)
            => string.IsNullOrWhiteSpace(name) || (!OldFramework && name == SkillFiller);
        public string ResolveDisplayName(GameTextKind kind, int id, string? gameName, out bool isDesignFallback)
        {
            isDesignFallback = false;
            bool has = Rows.TryGetValue(id, out var row);
            bool named = !IsPlaceholderName(gameName);
            if (named && (!has || row.Name != null)) return gameName!;
            if (has && row.Name != null) return row.Name;
            if (has && row.Design != null) { isDesignFallback = true; return row.Design; }
            if (named || (OldFramework && !string.IsNullOrWhiteSpace(gameName))) return gameName!;   // old fw: filler leaks
            return "Skill " + id;
        }
    }

    private static FakeGameText Table(bool oldFramework = false)
    {
        var gt = new FakeGameText { OldFramework = oldFramework };
        gt.Rows[Boyce] = (null, "Boyce ATK 02", "Design note");
        gt.Rows[Named] = ("Thunder Strike", null, null);
        return gt;
    }

    private static void WithGameText(IGameText? gt, Action body)
    {
        var old = EffectText.GameText;
        EffectText.GameText = gt;
        try { body(); } finally { EffectText.GameText = old; }
    }

    [Fact]
    public void A_real_game_name_passes_through()
        => WithGameText(Table(), () => Assert.Equal("Thunder Strike", EffectText.ResolveSkillLabel(Named, "Thunder Strike")));

    [Fact]
    public void An_empty_name_shows_the_english_design_name()
        => WithGameText(Table(), () =>
        {
            Assert.Equal("Boyce ATK 02", EffectText.ResolveSkillLabel(Boyce, ""));
            Assert.Equal("Boyce ATK 02", EffectText.ResolveSkillLabel(Boyce, null));
        });

    [Fact]
    public void The_placeholder_filler_shows_the_design_name_even_on_an_old_framework()
    {
        foreach (bool old in new[] { false, true })
            WithGameText(Table(old), () => Assert.Equal("Boyce ATK 02", EffectText.ResolveSkillLabel(Boyce, SkillFiller)));
    }

    [Fact]
    public void Nothing_to_show_becomes_skill_id_and_never_the_filler()
    {
        foreach (bool old in new[] { false, true })
            WithGameText(Table(old), () =>
            {
                Assert.Equal("Skill 999999", EffectText.ResolveSkillLabel(Unknown, ""));
                Assert.Equal("Skill 999999", EffectText.ResolveSkillLabel(Unknown, SkillFiller));
            });
        // Not wired yet (tests / before the ctor): the game name, else "Skill <id>".
        WithGameText(null, () =>
        {
            Assert.Equal("Thunder Strike", EffectText.ResolveSkillLabel(Named, "Thunder Strike"));
            Assert.Equal("Skill 1202", EffectText.ResolveSkillLabel(Boyce, ""));
            Assert.Equal("Skill 1202", EffectText.ResolveSkillLabel(Boyce, SkillFiller));
        });
    }

    [Fact]
    public void Description_prefers_the_game_text_then_the_framework()
        => WithGameText(Table(), () =>
        {
            Assert.Equal("Hits hard", EffectText.ResolveSkillDesc(Boyce, "Hits hard"));
            Assert.Equal("Design note", EffectText.ResolveSkillDesc(Boyce, ""));
            Assert.Equal("Design note", EffectText.ResolveSkillDesc(Boyce, SkillFiller));
            Assert.Equal("", EffectText.ResolveSkillDesc(Unknown, null));
        });
}
