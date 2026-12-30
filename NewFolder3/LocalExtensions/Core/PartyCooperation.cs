using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public static class PartyCooperation
{
    // Slot numbers are local. A fresh order or in-duty attach may have no prior binding.
    public static bool TryPartySlot(IReadOnlyList<SaveSlotSnapshot> slots, bool prepared, int group,
        int? bound, int maxFloor, out SaveSlotSnapshot source, out string error)
    {
        source = default;
        error = "無法核對本機存檔列表或組隊起始層。";
        if (group <= 0 || group % 10 != 1 || group > maxFloor - 9 ||
            slots.Count != 2 || slots[0].Index is < 0 or > 1 || slots[1].Index is < 0 or > 1 ||
            slots[0].Index == slots[1].Index || bound is < 0 or > 1) return false;

        int? match = null;
        foreach (var slot in slots)
        {
            if (bound.HasValue && slot.Index != bound.Value || !slot.Enterable || slot.FailedRun || slot.CompletedRun)
                continue;
            if (!prepared)
            {
                if (!slot.Empty) continue;
                source = slot;
                error = string.Empty;
                return true;
            }
            if (slot.Empty || slot.StartFloor != group) continue;
            if (match.HasValue)
            {
                error = $"兩個存檔均可從第 {group} 層入場。請在組隊頁指定本機續打槽位，再由隊長重新開始。";
                return false;
            }
            match = slot.Index;
        }
        if (!match.HasValue)
        {
            error = !prepared ? "本機沒有可用的空槽位，無法新建組隊存檔。"
                : bound.HasValue ? $"本機存檔 {bound.Value + 1} 無法從第 {group} 層入場，未改選其他槽位。"
                : $"本機沒有可從第 {group} 層入場的存檔，請核對起始層和入場條件。";
            return false;
        }
        return PreparedSavePolicy.TryResolve(slots, null, false, group, out source, out error, match, maxFloor);
    }

    // A client that cannot see or reach the casualty yields its turn without
    // declaring the player revived. The turn order is independent of HUD order.
    // Phoenix Down can be used within 15 m. Ground navigation cannot
    // remove a vertical offset: approach in XZ, then ask the game for readiness.
    public static NavigationRange PhoenixApproach(float heightDelta)
    {
        float radius = MathF.Sqrt(MathF.Max(0, 14.7f * 14.7f - heightDelta * heightDelta));
        return new NavigationRange(Math.Clamp(radius, 1f, 12f), NavigationDistanceMetric.Horizontal);
    }

    public static bool PhoenixStalled(long started, long now, bool failed) =>
        failed || now - started >= 12000;

    public static bool CanRaise(uint job, int level, uint mp) => job == 27 && level >= 12 && mp >= 2400;

    // A bounded turn per summoner, in roster order. Do not start another round
    // until the casualty set changes. An unusable spell must not starve the altar.
    public static int RaiseSeat(int candidates, long elapsed)
    {
        if (elapsed < 2400) return -1;
        long turn = (elapsed - 2400) / 4000;
        while (candidates != 0 && turn-- > 0) candidates &= candidates - 1;
        return First(candidates);
    }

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
