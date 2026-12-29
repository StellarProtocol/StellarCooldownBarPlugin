using System;
using System.Collections.Generic;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// PROFILE panel, the top of Settings (approved 2026-12-25, option B "remember per character"), caption right "per character":
///   [profile picker ▾ — takes the free width] [New] [Rename] [Delete]
///   New / Rename: the row becomes [name field] [Save] (primary) [Cancel]; New adds a "Start from" row:
///   [Copy of &lt;current&gt;] (default) / [Fresh] (= new-install defaults). The field takes focus by itself; Enter = Save,
///   Esc = Cancel.
///   Delete: the window's modal confirm (ConfirmHostElement) — "Delete “name”?" / "Its picked items and settings are
///   removed. Characters using it go back to Default." [Cancel] [Delete] (danger). Default can't be deleted (recessed).
/// The picker is the framework ComboBox in Pick mode (fw 2.36; closed it is the house Pill dropdown): each row = the
/// profile name + muted right text "this character" (with the framework-drawn green dot — never a glyph) for the profile
/// the logged-in character uses, or "N characters" when others use it. Picking switches at once and is remembered for
/// this character (Plugin.Profile.cs). The rows are built when the list opens (allocation there only).
/// </summary>
public sealed partial class Plugin
{
    // Pill label boxes = the longest translation of each label (bold 13, measured offline with the OS fonts — Segoe UI /
    // Yu Gothic UI / Malgun Gothic / Leelawadee UI — × 1.06 for the game's slightly wider menu font, + a few px spare).
    // One shared 48 px box cut en "Rename" to "Rena…" (in-game 2026-12-25).
    //   New    : fil "Bago" 31                → 38      Rename: id "Ganti nama" 70 (ko 57, th 54) → 78
    //   Delete : fil "Burahin" 48             → 54      Save  : id "Simpan" 46                    → 52
    //   Cancel : fil "Kanselahin" 66 (ja 51)  → 74
    // The picker takes what is left: 420 − (38 + 78 + 54 + 3 × 24 pill padding) − 3 × 6 gaps = 160 (116 at the 396 px column).
    private const float ProfNewLabelW    = 38f;
    private const float ProfRenameLabelW = 78f;
    private const float ProfDeleteLabelW = 54f;
    private const float ProfSaveLabelW   = 52f;
    private const float ProfCancelLabelW = 74f;
    // The name field = the row minus Save + Cancel and the two 6 px gaps (234).
    private const float ProfFieldW = PanelInnerW - (ProfSaveLabelW + 2f * PillPadX) - (ProfCancelLabelW + 2f * PillPadX) - 2f * 6f;
    private const float StartCopyW     = 190f;
    private const float StartFreshW    = 90f;
    // The list is wider than the 116 px trigger: at the trigger's width a row (dot slot + padding + gaps) left the name
    // ~0–12 px beside the rigid right text — "TestA · 1 character" showed only "1 character" and Default's "this character"
    // overran the name (in-game 2026-12-25). 240 leaves the name ≥ ~100 px next to the longest right text (fil
    // "character na ito"); a longer name ellipsizes. The card is clamped to the screen by the framework.
    private const float ProfListW      = 240f;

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
            ListWidth = ProfListW,
        }, Weight: 1f),
        NeutralButton(() => _loc.T("cd.prof.new"), BeginNewProfile, ProfNewLabelW),
        NeutralButton(() => _loc.T("cd.prof.rename"), BeginRenameProfile, ProfRenameLabelW),
        PillButton(() => _loc.T("cd.prof.delete"), NeutralFill, NeutralText, AskDeleteProfile, ProfDeleteLabelW,
            () => _profId != ProfileStore.DefaultId));

    // The name field is built exactly like the ALWAYS SHOW search field (which takes typing): straight in the row at its
    // fixed width — no CellElement wrapper — with cached delegates. It also takes keyboard focus by itself when New /
    // Rename opens (FocusRequest, see TickProfileEdit), so the user can type at once; Enter = Save, Esc = Cancel.
    private HudElement ProfileEditRow() => SettingRow(
        new InputElement(_profNameGet ??= () => _profName, SubmitProfileName, ProfFieldW,
            OnChange: _profNameSet ??= s => _profName = s ?? string.Empty)
        {
            SingleLine   = true,   // one fixed 28 px line; Enter submits (→ Save) and ends the edit
            Placeholder  = () => _loc.T("cd.prof.namePh"),
            FocusRequest = () => _profFocusSeq,
        },
        PrimaryButton(() => _loc.T("cd.prof.save"), SaveProfileEdit, ProfSaveLabelW, ProfileNameOk),
        NeutralButton(() => _loc.T("cd.prof.cancel"), CancelProfileEdit, ProfCancelLabelW));

    private Func<string>? _profNameGet;
    private Action<string>? _profNameSet;

    // Enter in the name field = Save (a name that is empty or taken just stays in the form, like a recessed Save click).
    private void SubmitProfileName(string s)
    {
        if (_profEdit == ProfEdit.None) return;   // a late submit after Cancel / close
        _profName = s ?? string.Empty;
        SaveProfileEdit();
    }

    // ── focus + Esc while New / Rename is open (TickSettingsUi → here; one compare while closed) ──────────────────
    // Focus: InputElement.FocusRequest fires on a CHANGE of _profFocusSeq, but the edit row is a lazily built Conditional
    // branch whose binding takes the value it sees at build time as its baseline — a bump in BeginNew/Rename would be
    // swallowed on the first open (the branch builds on the next 10 Hz apply, after the bump). So the bump waits a few
    // plugin ticks (≈ 0.2 s at ~30 Hz, ≥ 2 window applies) until the row exists.
    // Esc: the framework's own Esc only DEFOCUSES a focused field (no callback to the plugin), so the key is read here.
    // Framework.Update is throttled (not per frame), so this is a held-state edge — a tap shorter than one tick can be
    // missed (KB WindowBuilder-Patterns "hotkey on the SAME key"); the Cancel pill always works.
    private const int ProfFocusDelayTicks = 6;
    private int _profFocusSeq, _profFocusDelay;
    private bool _profEscHeld;

    private void ArmProfileEdit() { _profFocusDelay = ProfFocusDelayTicks; _profEscHeld = true; }   // a held Esc must lift first

    private void TickProfileEdit()
    {
        if (_profEdit == ProfEdit.None) return;
        if (_profFocusDelay > 0 && --_profFocusDelay == 0) _profFocusSeq++;
        bool esc = UnityEngine.Input.GetKey(UnityEngine.KeyCode.Escape);
        if (esc && !_profEscHeld) CancelProfileEdit();
        _profEscHeld = esc;
    }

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

    // Read when the list opens. The model (name / mine / others) is ProfileRowModel — Unity-free and tested.
    private IReadOnlyList<ComboRow> ProfileRows()
    {
        var model = ProfileRowModel.Build(_store, _profCharId, _loc.T("cd.prof.default"));
        var rows = new List<ComboRow>(model.Count);
        foreach (var r in model)
        {
            rows.Add(new ComboRow("<noparse>" + r.Name + "</noparse>")
            {
                SearchKey = r.Name,
                RightText = r.Mine ? _loc.T("cd.prof.thisChar")
                          : r.Others > 0 ? _loc.TFormat(r.Others == 1 ? "cd.prof.chars.one" : "cd.prof.chars", r.Others)
                          : null,
                Dot = r.Mine ? SuccessColor() : null,
            });
        }
        return rows;
    }

    // ── New / Rename / Delete ─────────────────────────────────────────────────────────────────────────────────────
    private void BeginNewProfile() { _profEdit = ProfEdit.New; _profName = string.Empty; _profFresh = false; ArmProfileEdit(); }

    private void BeginRenameProfile() { _profEdit = ProfEdit.Rename; _profName = ProfileDisplayName(_profId); ArmProfileEdit(); }

    private void CancelProfileEdit() { _profEdit = ProfEdit.None; _profName = string.Empty; _profFocusDelay = 0; }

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
