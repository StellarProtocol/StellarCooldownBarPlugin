using System.Collections.Generic;

namespace Stellar.CooldownBar;

/// <summary>One row of the PROFILE picker list: the name to show (Default's empty stored name → the localized
/// "Default"), whether the logged-in character uses it, and how many OTHER characters use it.</summary>
internal readonly record struct ProfileRowInfo(int Id, string Name, bool Mine, int Others);

/// <summary>
/// The PROFILE picker's row model, split from the ComboRow mapping (Plugin.Settings.Profile.cs) so it is Unity-free and
/// tested. Every row carries the profile's name — in-game 2026-12-25 a non-Default row seemed to lose its name, but that
/// was the list being as narrow as the 116 px trigger (the rigid right text took the whole row and the flexible name
/// ellipsized to nothing), not the model; the tests pin that the model itself is right.
/// </summary>
internal static class ProfileRowModel
{
    /// <param name="charId">The logged-in character (0 = none: no row is "mine").</param>
    /// <param name="defaultName">The localized name shown for a profile whose stored name is empty (Default).</param>
    public static List<ProfileRowInfo> Build(ProfileStore store, long charId, string defaultName)
    {
        int mine = charId != 0 ? store.ProfileFor(charId) : -1;
        var rows = new List<ProfileRowInfo>(store.Count);
        foreach (int id in store.Ids)
        {
            var n = store.NameOf(id);
            // CharCount counts only REMEMBERED characters: subtract ours only when it is one of them (a character on Default
            // by fallback, or remembered for a deleted profile, isn't).
            int others = store.CharCount(id) - (store.Remembers(charId, id) ? 1 : 0);
            rows.Add(new ProfileRowInfo(id, n.Length > 0 ? n : defaultName, id == mine, others < 0 ? 0 : others));
        }
        return rows;
    }
}
