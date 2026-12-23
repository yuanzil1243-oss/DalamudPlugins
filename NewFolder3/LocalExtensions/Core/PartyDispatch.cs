namespace DeepDungeon.Fsd.Core;

public enum PartyHeightMode { Automatic, Fixed, Off }

public readonly record struct PartyHeight(PartyHeightMode Mode, int Tenths = 0)
{
    public bool Valid => Mode switch
    {
        PartyHeightMode.Automatic or PartyHeightMode.Off => Tenths == 0,
        PartyHeightMode.Fixed => Tenths is >= -150 and <= 150,
        _ => false
    };
    public string Label => Mode switch
    {
        PartyHeightMode.Automatic => "自動（按地宮和本機階段）",
        PartyHeightMode.Fixed => $"固定 {Tenths / 10f:+0.0;-0.0;0.0} 米",
        _ => "關閉"
    };
}

public readonly record struct PartyOrder(long Id, uint Dungeon, int First, int Last, int Mode, PartyPolicy Policy, PartyHeight Height = default)
{
    public const string Prefix = "NF3P4";
    // 0 new, 1 continue, 2 attach
    public string Encode(string key) => FormattableString.Invariant(
        $"{Prefix} {Id} {Dungeon} {First} {Last} {Mode} {(int)Height.Mode} {Height.Tenths} {Policy.Encode(key)}");

    public static bool Read(string text, string key, int count, long now, out PartyOrder order)
    {
        order = default;
        if (text.Length > 180) return false;
        var words = text.Split(' ', 9);
        if (words.Length != 9 || words[0] != Prefix || !long.TryParse(words[1], out long id) || id < now - 90000 || id > now + 15000 ||
            !uint.TryParse(words[2], out uint dungeon) || dungeon is < 1 or > 4 ||
            !int.TryParse(words[3], out int first) || first < 1 || first % 10 != 1 ||
            !int.TryParse(words[4], out int last) || last < first || last % 10 != 0 || last > (dungeon == 1 ? 200 : 100) ||
            !int.TryParse(words[5], out int mode) || mode is < 0 or > 2 ||
            !int.TryParse(words[6], out int heightMode) || !int.TryParse(words[7], out int tenths) ||
            !PartyPolicy.TryRead(words[8], key, count, out var policy)) return false;
        var height = new PartyHeight((PartyHeightMode)heightMode, tenths);
        if (!height.Valid) return false;
        order = new(id, dungeon, first, last, mode, policy, height);
        return text == order.Encode(key);
    }
}

// Each participant owns one bit. A ready packet carries its owner's current
// pause state too, so a missed request cannot silently authorize the next entry.
public sealed class PartyBarrier(int participants)
{
    private readonly int[] serial = new int[4];
    private readonly int[] readyFor = new int[4];
    public int Paused { get; private set; }
    public bool Observe(int seat, int sequence, int ready, bool paused)
    {
        if ((uint)seat >= 4 || (participants & 1 << seat) == 0 || sequence <= serial[seat] ||
            ready < 0 || ready > 191 || ready != 0 && ready % 10 != 1) return false;
        serial[seat] = sequence;
        readyFor[seat] = ready;
        Paused = paused ? Paused | 1 << seat : Paused & ~(1 << seat);
        return true;
    }
    public bool Ready(int seat, int floor) => readyFor[seat] == floor;
    public bool CanStart(int floor)
    {
        if (Paused != 0 || floor <= 0) return false;
        for (int i = 0; i < 4; i++)
            if ((participants & 1 << i) != 0 && !Ready(i, floor)) return false;
        return true;
    }
}

// Loading may briefly report zero even after the territory transition ends.
// A known different identity is never eligible for the missing-data grace period.
public sealed class PartyObservationGrace
{
    private long? missingSince;
    public bool Expired(bool missing, long now)
    {
        if (!missing) { missingSince = null; return false; }
        missingSince ??= now;
        return now - missingSince.Value >= 5000;
    }
}
