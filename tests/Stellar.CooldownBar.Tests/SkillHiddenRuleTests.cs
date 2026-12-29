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

    // The mapping's "listed" set keeps the pre-exemption rule (owner 2026-12-29): a transformation skill is NOT in it,
    // so the hidden row 270101 (filler name, no icon) is never pulled onto 2701 through the id / 100 step.
    [Fact]
    public void Transformation_skills_stay_out_of_the_mapping_set()
    {
        const string rimuruAtk = "ui/textures/skill_ip008x01/ip008x01_skill_atk";
        Assert.False(EffectText.IsSkillRowNamed("", rimuruAtk));   // 2701: shown, but not "named"
        Assert.False(EffectText.IsSkillRowHidden("", rimuruAtk));
        Assert.True(EffectText.IsSkillRowNamed("Thunder Strike", "ui/textures/skill/skill_1001"));

        var listed = new HashSet<int>();   // Named: neither 2701 nor 270101
        var all = new HashSet<int> { 2701, 270101 };
        Assert.Equal(270101, SelectionNormalizer.MapSkill(270101, listed, all));   // stays itself, separate from 2701
        Assert.Equal(2701, SelectionNormalizer.MapSkill(2701, listed, all));
        Assert.Equal(2701, SelectionNormalizer.MapSkill(270199, listed, all));     // a non-row sub-id still lands on its base
    }
}
