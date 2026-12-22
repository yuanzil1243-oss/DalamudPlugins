using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public static class PartyCooperation
{
    public static bool TryFollowerSlot(IReadOnlyList<SaveSlotSnapshot> slots, bool prepared, int group,
        int? bound, int maxFloor, out SaveSlotSnapshot source)
    {
        source = default;
        if (group <= 0 || group % 10 != 1 || group > maxFloor - 9) return false;
        if (prepared)
            return PreparedSavePolicy.TryResolve(slots, null, false, group, out source, out _, bound, maxFloor)
                && !source.FailedRun && !source.CompletedRun;
        foreach (var slot in slots)
        {
            if (!slot.Empty || !slot.Enterable || slot.Index < 0 || bound.HasValue && bound.Value != slot.Index) continue;
            source = slot;
            return true;
        }
        return false;
    }

    // A client that cannot see or reach the casualty yields its turn without
    // declaring the player revived. The turn order is independent of HUD order.
    public static int RescueSeat(int helpers, long elapsed, bool altar)
    {
        if (helpers == 0 || elapsed < 2400) return -1;
        if (altar) return First(helpers);
        int turns = (int)((elapsed - 2400) / 12000 % BitOperations.PopCount((uint)helpers));
        while (turns-- > 0) helpers &= helpers - 1;
        return First(helpers);
    }

    public static int First(int mask) => mask == 0 ? -1 : BitOperations.TrailingZeroCount((uint)mask);
    public static int Caller(PartyPolicy policy, int live)
        => (live & (1 << policy.Caller)) != 0 ? policy.Caller : First(live & policy.Participants);
    public static uint Altar(uint dungeon) => dungeon switch
    {
        1 => 0x1EA093, 2 => 0x1EA9A2, 3 => 0x1EB866, 4 => 0x1EBE23, _ => 0
    };
    public static int Candidates(PartyPolicy policy, uint slot, int live) =>
        live & policy.Participants & (slot switch
        {
            FloorInitPlanner.StrengthPomanderSlotIndex => policy.Strength,
            FloorInitPlanner.SteelPomanderSlotIndex => policy.Steel,
            _ => 0
        });

    // Unknown remote effects rank behind known ones. Ties use stable roster order.
    public static int Recipient(int candidates, ReadOnlySpan<float> remaining)
    {
        int best = -1;
        for (int i = 0; i < remaining.Length; i++)
            if ((candidates & 1 << i) != 0 && (best < 0 || remaining[i] < remaining[best])) best = i;
        return best;
    }
}

public sealed class PartyFloorGate(int participants)
{
    private int ready;
    public int Floor { get; private set; }
    public bool Open => participants != 0 && (ready & participants) == participants;
    private bool submitted;
    private long retryAt;
    private int sends;
    private bool requested;
    public bool Released => submitted && Open;
    public void Reset(int floor)
    {
        Floor = floor;
        ready = sends = 0;
        retryAt = 0;
        submitted = requested = false;
    }

    public void RequestReply(long now)
    {
        if (ready == 0) return;
        sends = 0;
        requested = true;
        retryAt = now;
    }

    public bool Announce(int self, long now, Func<int, bool> send)
    {
        if ((ready & 1 << self) == 0)
        {
            if (!Mark(Floor, self)) return false;
            retryAt = now + 370 * self;
        }
        if (now >= retryAt && (!Released || retryAt != long.MaxValue) && sends < 9)
        {
            bool accepted = send(Missing);
            submitted |= accepted;
            if (accepted) requested = false;
            sends++;
            retryAt = Released && !requested ? long.MaxValue : now + (sends < 4 ? 8500 : 20000);
        }
        return Released;
    }

    public void Receive(int floor, int sender, int missing, int self, long now)
    {
        if ((missing & ~participants) != 0 || (missing & 1 << sender) != 0 ||
            !Mark(floor, sender)) return;
        if (Released && !requested) retryAt = long.MaxValue;
        // A late loader can miss the first wave entirely. Only the named
        // missing peers answer the retry, even after their own gate opened.
        if (submitted && (missing & 1 << self) != 0)
        {
            requested = true;
            retryAt = Math.Min(retryAt, now + 480 + 320 * self);
        }
    }
    public bool Mark(int floor, int seat)
    {
        if (floor <= 0 || floor != Floor || (uint)seat >= 4 || (participants & (1 << seat)) == 0) return false;
        ready |= 1 << seat;
        return true;
    }
    public int Missing => participants & ~ready;
}

// Never accept an old request just because a second chest has filled the same slot.
public sealed class PartyRelief
{
    private readonly int[] serial = new int[4];
    private readonly long[] blockedUntil = new long[2];
    public bool Accept(PartyPolicy policy, int sender, int sequence, int recipient, uint slot, int live, long now)
    {
        if ((uint)sender >= 4 || (uint)recipient >= 4 || (policy.Participants & live & 1 << sender) == 0 ||
            (PartyCooperation.Candidates(policy, slot, live) & 1 << recipient) == 0 ||
            sequence <= serial[sender]) return false;
        serial[sender] = sequence;
        int index = slot == FloorInitPlanner.StrengthPomanderSlotIndex ? 0 : 1;
        if (now < blockedUntil[index]) return false;
        blockedUntil[index] = now + 8000;
        return true;
    }
}
