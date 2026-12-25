using System;
using System.Collections.Generic;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// PROFILE panel, the top of Settings (approved 2026-12-25, option B "remember per character"), caption right "per character":
///   [profile picker ▾ — takes the free width] [New] [Rename] [Delete]
///   New / Rename: the row becomes [name field] [Save] (primary) [Cancel]; New adds a "Start from" row:
///   [Copy of &lt;current&gt;] (default) / [Fresh] (= new-install defaults).
///   Delete: the window's modal confirm (ConfirmHostElement) — "Delete “name”?" / "Its picked items and settings are
///   removed. Characters using it go back to Default." [Cancel] [Delete] (danger). Default can't be deleted (recessed).
/// The picker is the framework ComboBox in Pick mode (fw 2.36; closed it is the house Pill dropdown): each row = the
/// profile name + muted right text "this character" (with the framework-drawn green dot — never a glyph) for the profile
/// the logged-in character uses, or "N characters" when others use it. Picking switches at once and is remembered for
/// this character (Plugin.Profile.cs). The rows are built when the list opens (allocation there only).
/// </summary>
public sealed partial class Plugin
{
    private const float ProfPillLabelW = 48f;    // "Rename" bold 13 ≈ 52 → "…" only in long locales
    private const float ProfSaveLabelW = 60f;
    private const float ProfFieldW     = PanelInnerW - 2f * (ProfSaveLabelW + 2f * PillPadX) - 2f * 6f;
    private const float StartCopyW     = 190f;
    private const float StartFreshW    = 90f;

    private enum ProfEdit { None, New, Rename }
    private ProfEdit _profEdit;
    private string _profName = string.Empty;   // the name field
    private bool _profFresh;                   // New → Start from Fresh (else Copy of current)
    private readonly ConfirmController _confirm = new();

    private HudElement BuildProfileSection() => SectionPanel(() => _loc.T("cd.sec.profile"), () => _loc.T("cd.sec.profileHint"),
        new HudElement[]
        {
            new ConditionalElement(() => _profEdit == ProfEdit.None, ProfilePickRow(), ProfileEditRow()),
            new ConditionalElement(() => _profEdit == ProfEdit.New, ProfileStartRow()),
        });

    private HudElement ProfilePickRow() => SettingRow(
        new CellElement(new ComboBoxElement(ComboBoxMode.Pick, ProfileRows, Width: 0f)
        {
            Caption = ProfileCaption,
            Selected = () => IndexOfProfile(_profId),
            OnPick = i => { if (i >= 0 && i < _store.Count) SwitchProfile(_store.Ids[i], remember: true); },
        }, Weight: 1f),
        NeutralButton(() => _loc.T("cd.prof.new"), BeginNewProfile, ProfPillLabelW),
        NeutralButton(() => _loc.T("cd.prof.rename"), BeginRenameProfile, ProfPillLabelW),
        PillButton(() => _loc.T("cd.prof.delete"), NeutralFill, NeutralText, AskDeleteProfile, ProfPillLabelW,
            () => _profId != ProfileStore.DefaultId));

    private HudElement ProfileEditRow() => SettingRow(
        new CellElement(new InputElement(() => _profName, s => _profName = s ?? string.Empty, ProfFieldW,
            OnChange: s => _profName = s ?? string.Empty)
        {
            SingleLine = true,
            Placeholder = () => _loc.T("cd.prof.namePh"),
        }, Weight: 1f),
        PrimaryButton(() => _loc.T("cd.prof.save"), SaveProfileEdit, ProfSaveLabelW, ProfileNameOk),
        NeutralButton(() => _loc.T("cd.prof.cancel"), CancelProfileEdit, ProfSaveLabelW));

    private HudElement ProfileStartRow()
    {
        var copyLabel = (Func<string>)(() => _profCopyFmt.Get(_loc.T("cd.prof.copyOf"), ProfileDisplayName(_profId)));
        Func<string> fresh = () => _loc.T("cd.prof.fresh");
        return SettingRow(
            new CellElement(new TextElement(() => _loc.T("cd.prof.startFrom"), Color: () => MutedText(), NoWrap: true)
                { Ellipsize = true }, Weight: 1f),
            StateChip(copyLabel, copyLabel, () => !_profFresh, () => _profFresh = false, StartCopyW),
            StateChip(fresh, fresh, () => _profFresh, () => _profFresh = true, StartFreshW));
    }

    private readonly StrFmtCache _profCopyFmt = new();

    // ── names ─────────────────────────────────────────────────────────────────────────────────────────────────────
    private string ProfileDisplayName(int id)
    {
        var n = _store.NameOf(id);
        return n.Length > 0 ? n : _loc.T("cd.prof.default");
    }

    // The closed pill's caption (rich text → the user's name inside <noparse>), rebuilt only when the name changes.
    private string? _capSrc;
    private string _cap = string.Empty;

    private string ProfileCaption()
    {
        var n = ProfileDisplayName(_profId);
        if (!ReferenceEquals(n, _capSrc)) { _capSrc = n; _cap = "<noparse>" + n + "</noparse>"; }
        return _cap;
    }

    private int IndexOfProfile(int id)
    {
        var ids = _store.Ids;
        for (int i = 0; i < ids.Count; i++) if (ids[i] == id) return i;
        return -1;
    }

    // Read when the list opens.
    private IReadOnlyList<ComboRow> ProfileRows()
    {
        int mine = _profCharId != 0 ? _store.ProfileFor(_profCharId) : -1;
        var rows = new List<ComboRow>(_store.Count);
        foreach (int id in _store.Ids)
        {
            string name = ProfileDisplayName(id);
            int others = _store.CharCount(id) - (id == mine ? 1 : 0);
            rows.Add(new ComboRow("<noparse>" + name + "</noparse>")
            {
                SearchKey = name,
                RightText = id == mine ? _loc.T("cd.prof.thisChar")
                          : others > 0 ? _loc.TFormat(others == 1 ? "cd.prof.chars.one" : "cd.prof.chars", others)
                          : null,
                Dot = id == mine ? SuccessColor() : null,
            });
        }
        return rows;
    }

    // ── New / Rename / Delete ─────────────────────────────────────────────────────────────────────────────────────
    private void BeginNewProfile() { _profEdit = ProfEdit.New; _profName = string.Empty; _profFresh = false; }

    private void BeginRenameProfile() { _profEdit = ProfEdit.Rename; _profName = ProfileDisplayName(_profId); }

    private void CancelProfileEdit() { _profEdit = ProfEdit.None; _profName = string.Empty; }

    private bool ProfileNameOk()
    {
        var n = ProfileStore.CleanName(_profName);
        return n != null && !_store.NameTaken(n, _profEdit == ProfEdit.Rename ? _profId : int.MinValue, _loc.T("cd.prof.default"));
    }

    private void SaveProfileEdit()
    {
        if (!ProfileNameOk()) return;
        if (_profEdit == ProfEdit.Rename) _store.Rename(_profId, _profName);
        else
        {
            FlushBgSave();
            int id = _store.Create(_profName, _profFresh ? CooldownBarProfile.NewInstall() : _prof.Clone());
            SwitchProfile(id, remember: true);
        }
        CancelProfileEdit();
    }

    private void AskDeleteProfile()
    {
        if (_profId == ProfileStore.DefaultId) return;
        int id = _profId;
        _confirm.Show(new ConfirmRequest(
            _loc.TFormat("cd.prof.delQ", ProfileDisplayName(id)),
            _loc.T("cd.prof.delMsg"),
            () => DeleteProfile(id))
        {
            Severity = ConfirmSeverity.Danger,
            ConfirmLabel = _loc.T("cd.prof.delete"),
            CancelLabel = _loc.T("cd.prof.cancel"),
        });
    }

    private void DeleteProfile(int id)
    {
        if (!_store.Delete(id)) return;
        if (_profId == id) { _profId = -1; SwitchProfile(ProfileStore.DefaultId, remember: true); }
    }
}
