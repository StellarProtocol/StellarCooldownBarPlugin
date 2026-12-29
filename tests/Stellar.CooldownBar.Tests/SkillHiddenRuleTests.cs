using System.Collections.Generic;
using Xunit;

namespace Stellar.CooldownBar.Tests;

// The SkillTable "hidden" rule (EffectText.IsSkillRowHidden): no name or no icon = hidden, EXCEPT a transformation-Imagine
// skill (icon under ui/textures/skill_ip…), which is normal despite its unnamed filler (owner 2026-12-29). Icon paths are
// the real 4.7 SkillTable values.
public class SkillHiddenRuleTests
{
    [Theory]
    [InlineData("ui/textures/skill_ip004x02/ip004x02_skill_atk")]       // 2501 Lucy ATK_01
    [InlineData("ui/textures/skill_ip004x01/ip004x01_skill_03")]        // 2606 Natsu UTR_SKILL
    [InlineData("ui/textures/skill_ip008x01/ip008x01_skill_exskill01")] // 2707 Rimuru EX_SKILL_01
    public void Transformation_skills_are_not_hidden(string icon)
    {
        Assert.False(EffectText.IsSkillRowHidden("", icon));      // runtime: the unnamed filler reads as ""
        Assert.False(EffectText.IsSkillRowHidden(null, icon));
    }

    [Fact]
    public void Other_unnamed_or_iconless_rows_stay_hidden()
    {
        Assert.True(EffectText.IsSkillRowHidden("", "ui/textures/skill/skill_dungeon_chongsu"));
        Assert.True(EffectText.IsSkillRowHidden("Marker 1", ""));
        Assert.True(EffectText.IsSkillRowHidden("", null));       // 270101: filler name, no icon
        Assert.True(EffectText.IsSkillRowHidden("", "ui/textures/skill/skill_ip"));   // the plain skill folder, not skill_ip…
    }

    [Fact]
    public void Named_rows_with_an_icon_are_normal()
        => Assert.False(EffectText.IsSkillRowHidden("Thunder Strike", "ui/textures/skill/skill_1001"));

    // Side effect on the shared mapping: 2701 now joins the "listed" set, so the hidden row 270101 (in the table, no icon)
    // maps to 2701 via id/100 instead of to itself. 2501-2712 themselves map to themselves either way.
    [Fact]
    public void Listing_2701_pulls_270101_onto_it()
    {
        var all = new HashSet<int> { 2701, 270101 };
        Assert.Equal(270101, SelectionNormalizer.MapSkill(270101, new HashSet<int>(), all));
        Assert.Equal(2701, SelectionNormalizer.MapSkill(270101, new HashSet<int> { 2701 }, all));
        Assert.Equal(2701, SelectionNormalizer.MapSkill(2701, new HashSet<int> { 2701 }, all));
    }
}
