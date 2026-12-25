using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// SHOW AUTOMATICALLY panel (approved 2026-12-25), caption right "on the Bar":
///   Show all skill cooldowns   [On/Off]
///       Show hidden items      [On/Off]   ← indented 18 px, muted label, NO connector line (owner choice)
///   Show all buffs             [On/Off]
///       Show hidden items      [On/Off]
///   Show all debuffs           [On/Off]
///       Show hidden items      [On/Off]
/// While a parent is Off its sub chip is drawn RECESSED (house rule 22: recessed = disabled) and ignores clicks; its value
/// is kept. Every row is 28 px (SettingRow), so a toggle never moves anything.
/// </summary>
public sealed partial class Plugin
{
    private const float SubRowIndent = 18f;

    // Type index: 0 = skills, 1 = debuffs, 2 = buffs. The panel lists buffs before debuffs (the prototype's order).
    private HudElement BuildAutoSection() => SectionPanel(() => _loc.T("cd.sec.auto"), () => _loc.T("cd.sec.autoHint"),
        new HudElement[]
        {
            AutoRow(0, "cd.auto.skills"), HiddenSubRow(0),
            AutoRow(2, "cd.auto.buffs"),  HiddenSubRow(2),
            AutoRow(1, "cd.auto.debuffs"), HiddenSubRow(1),
        });

    private HudElement AutoRow(int kind, string labelKey) => SettingRow(
        new CellElement(new TextElement(() => _loc.T(labelKey), Color: () => TextColor(), NoWrap: true)
            { Ellipsize = true }, Weight: 1f),
        OnOffChip(() => _prof.ShowAll[kind], on => SetShowAll(kind, on)));

    private HudElement HiddenSubRow(int kind) => SettingRow(
        new CellElement(new SpacerElement(SubRowIndent, 1f), Width: SubRowIndent),
        new CellElement(new TextElement(() => _loc.T("cd.auto.hidden"), Color: () => MutedText(), NoWrap: true)
            { Ellipsize = true }, Weight: 1f),
        OnOffChip(() => _prof.ShowHidden[kind], on => SetShowHiddenOf(kind, on), enabled: () => _prof.ShowAll[kind]));
}
