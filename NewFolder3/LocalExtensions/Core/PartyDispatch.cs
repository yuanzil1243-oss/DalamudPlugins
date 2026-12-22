namespace DeepDungeon.Fsd.Core;

public readonly record struct PartyOrder(long Id, uint Dungeon, int First, int Last, int Mode, PartyPolicy Policy)
{
    // 0 new, 1 continue, 2 attach
    public string Encode(string key) => FormattableString.Invariant(
        $"NF3P3 {Id} {Dungeon} {First} {Last} {Mode} {Policy.Encode(key)}");

    public static bool Read(string text, string key, int count, long now, out PartyOrder order)
    {
        order = default;
        var words = text.Split(' ', 7);
        if (words.Length != 7 || !long.TryParse(words[1], out long id) || id < now - 90000 || id > now + 15000 ||
            !uint.TryParse(words[2], out uint dungeon) || dungeon is < 1 or > 4 ||
            !int.TryParse(words[3], out int first) || first < 1 || first % 10 != 1 ||
            !int.TryParse(words[4], out int last) || last < first || last % 10 != 0 || last > (dungeon == 1 ? 200 : 100) ||
            !int.TryParse(words[5], out int mode) || mode is < 0 or > 2 ||
            !PartyPolicy.TryRead(words[6], key, count, out var policy)) return false;
        order = new(id, dungeon, first, last, mode, policy);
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
