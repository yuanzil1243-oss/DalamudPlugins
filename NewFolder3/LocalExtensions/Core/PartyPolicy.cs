using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace DeepDungeon.Fsd.Core;

// Slot numbers always refer to sorted party identities, never the local HUD order.
public readonly record struct PartyPolicy(int Participants, int Caller, int Strength, int Steel,
    int FocusFrom, int Chests, bool Divide)
{
    public const string Prefix = "NF3P1";
    public static string Fingerprint(IEnumerable<ulong> roster)
    {
        var ids = roster.Order().ToArray();
        if (ids.Length is < 2 or > 4 || ids[0] == 0 || ids.Distinct().Count() != ids.Length)
            return string.Empty;
        var canonical = string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..16];
    }

    public bool Valid(int count) => count is >= 2 and <= 4 && Participants > 0 && Participants < (1 << count)
        && Caller >= 0 && Caller < count && (Participants & (1 << Caller)) != 0
        && ((Strength | Steel) & ~Participants) == 0 && FocusFrom is >= 0 and <= 200 && Chests is >= 0 and <= 7;
    public bool Focus(int floor) => FocusFrom > 0 && floor >= FocusFrom;
    public bool CanUse(int slot, uint item) =>
        ((item switch { FloorInitPlanner.StrengthPomanderSlotIndex => Strength,
            FloorInitPlanner.SteelPomanderSlotIndex => Steel, _ => 1 << Caller }) & (1 << slot)) != 0;

    // Choose by room (including adjacent chests in the same room). Every member derives
    // the same answer even when a distant party member's position isn't replicated.
    public int Owner(int floor, int room, int liveMask)
    {
        var mask = (uint)(Participants & liveMask);
        if (mask == 0) return -1;
        int offset = (int)(unchecked((uint)(room + floor)) % BitOperations.PopCount(mask));
        while (offset-- > 0) mask &= mask - 1;
        return BitOperations.TrailingZeroCount(mask);
    }

    // Data only. A proposal cannot start anything or dispatch a command.
    public string Encode(string key) => FormattableString.Invariant(
        $"{Prefix} {key} {Participants} {Caller} {Strength} {Steel} {FocusFrom} {Chests} {(Divide ? 1 : 0)}");

    public static bool TryRead(string text, string key, int count, out PartyPolicy policy)
    {
        policy = default;
        if (text.Length > 80 || key.Length != 16) return false;
        var words = text.Split(' ');
        if (words.Length != 9 || words[0] != Prefix || words[1] != key) return false;
        Span<int> values = stackalloc int[7];
        for (int i = 0; i < values.Length; i++)
            if (!int.TryParse(words[i+2], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return false;
        var parsed = new PartyPolicy(values[0], values[1], values[2], values[3], values[4], values[5], values[6] == 1);
        if (!parsed.Valid(count) || text != parsed.Encode(key)) return false;
        policy = parsed;
        return true;
    }
}

public sealed class PartyPause
{
    private int pausedOn;
    public void Pause(int floor) { if (floor > 0) pausedOn = floor; }
    public void Resume() => pausedOn = 0;
    public bool Hold(int floor, bool stable)
    {
        if (pausedOn > 0 && stable && floor > pausedOn) Resume();
        return pausedOn > 0;
    }
}
