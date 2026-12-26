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

public readonly record struct PartyOrder(long Id, uint Dungeon, int First, int Last, int Mode, PartyPolicy Policy, PartyHeight Height = default, bool Dig = false)
{
    public const string Prefix = "NF3P5";

    // Orthos validates a progression origin, not the group being entered.
    // PartyScenario checks the save and the actual duty against group separately.
    public FarmingPlan BindRoundPlan(FarmingPlan template, int group, ulong character, uint job) =>
        template with
        {
            PartyHoard = Dig, ExternalSave = true, ExternalSaveCharacter = character, ExternalSaveJob = job,
            StartFloor = Dungeon == 3 ? template.StartFloor : group,
            OpenGold = (Policy.Chests & 1) != 0, OpenSilver = (Policy.Chests & 2) != 0,
            OpenBronze = (Policy.Chests & 4) != 0
        };

    // 0 new, 1 continue, 2 attach
    public string Encode(string key) => FormattableString.Invariant(
        $"{Prefix} {Id} {Dungeon} {First} {Last} {Mode} {(int)Height.Mode} {Height.Tenths} {(Dig ? 1 : 0)} {Policy.Encode(key)}");

    public static bool Read(string text, string key, int count, long now, out PartyOrder order) =>
        Read(text, key, count, now, out order, out _);

    public static bool Read(string text, string key, int count, long now, out PartyOrder order, out long? clockDelta)
    {
        clockDelta = null;
        order = default;
        if (text.Length > 180) return false;
        var words = text.Split(' ', 10);
        if (words.Length != 10 || words[0] != Prefix || !long.TryParse(words[1], out long id) || id <= 0 ||
            !uint.TryParse(words[2], out uint dungeon) || dungeon is < 1 or > 4 ||
            !int.TryParse(words[3], out int first) || first < 1 || first % 10 != 1 ||
            !int.TryParse(words[4], out int last) || last < first || last % 10 != 0 || last > (dungeon == 1 ? 200 : 100) ||
            !int.TryParse(words[5], out int mode) || mode is < 0 or > 2 ||
            !int.TryParse(words[6], out int heightMode) || !int.TryParse(words[7], out int tenths) ||
            words[8] is not ("0" or "1") || !PartyPolicy.TryRead(words[9], key, count, out var policy)) return false;
        var height = new PartyHeight((PartyHeightMode)heightMode, tenths);
        if (!height.Valid) return false;
        var candidate = new PartyOrder(id, dungeon, first, last, mode, policy, height, words[8] == "1");
        if (text != candidate.Encode(key)) return false;
        if (id < now - 90000 || id > now + 15000)
        {
            clockDelta = now - id;
            return false;
        }
        order = candidate;
        return true;
    }
}

// Each participant owns one bit. A ready packet carries its owner's current
// pause state too, so a missed request cannot silently authorize the next entry.
public sealed class PartyBarrier(int participants)
{
    private readonly int[] serial = new int[4];
    private readonly int[] readyFor = new int[4];
    private int group;
    public int Paused { get; private set; }
    public bool CollectingReturns { get; private set; }
    public bool ConfirmingReturns { get; private set; }

    // Retain the sequence high-water marks and pause ownership, but never
    // carry readiness across an instance boundary or an incomplete roster.
    public void BeginRound(int floor, bool regroup)
    {
        group = floor;
        Array.Clear(readyFor);
        CollectingReturns = regroup;
        ConfirmingReturns = false;
    }

    public bool AllReported(int floor)
    {
        if (floor <= 0 || group != 0 && group != floor) return false;
        for (int i = 0; i < 4; i++)
            if ((participants & 1 << i) != 0 && !Ready(i, floor)) return false;
        return true;
    }

    public bool ConfirmReturns(int leader)
    {
        if (!CollectingReturns || (uint)leader >= 4 || (participants & 1 << leader) == 0 ||
            !AllReported(group)) return false;
        CollectingReturns = false;
        ConfirmingReturns = true;
        Array.Clear(readyFor);
        readyFor[leader] = group;
        return true;
    }

    public bool Observe(int seat, int sequence, int ready, bool paused)
    {
        if ((uint)seat >= 4 || (participants & 1 << seat) == 0 || sequence <= serial[seat] ||
            ready < 0 || ready > 191 || ready != 0 && (ready % 10 != 1 || group != 0 && ready != group)) return false;
        serial[seat] = sequence;
        readyFor[seat] = ready;
        Paused = paused ? Paused | 1 << seat : Paused & ~(1 << seat);
        return true;
    }
    public bool Withdraw(int seat, int sequence, int floor)
    {
        if (floor != group || (uint)seat >= 4 || (participants & 1 << seat) == 0 ||
            sequence <= serial[seat]) return false;
        serial[seat] = sequence;
        readyFor[seat] = 0;
        return true; // A failed start must not clear a pause.
    }
    public bool Ready(int seat, int floor) => readyFor[seat] == floor;
    public bool CanStart(int floor) => !CollectingReturns && Paused == 0 && AllReported(floor);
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

// A confirmed clear is local to the attempt. A teammate leaving first may
// remove HP observations while our own result dialog is still open.
public static class PartyReturnPolicy
{
    public static bool CanExit(bool cleared, bool rewardsPending, bool terminalReview,
        bool alive, bool knownCasualty, long waitedMs) =>
        cleared && !rewardsPending && !terminalReview &&
        ((alive && !knownCasualty) || waitedMs >= 20000);

    public static bool NeedsPoll(bool captain, bool waiting, bool localPause,
        bool allReady, long now, long nextPoll) =>
        captain && waiting && !localPause && !allReady && now >= nextPoll;
}
