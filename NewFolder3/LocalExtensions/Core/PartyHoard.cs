using System.Globalization;

namespace DeepDungeon.Fsd.Core;

public sealed partial record FarmingPlan
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PartyHoard { get; init; }
}

public enum DigStage { Searching, Ready, Marker, Visible, FoundHere, Collected, Blocked }

public readonly record struct DigReport(int Done, DigStage Stage, int Room = -1, int Rejected = 0)
{
    public bool Found => Stage is DigStage.Marker or DigStage.Visible or DigStage.FoundHere;
}

public readonly record struct DigMessage(int Floor, int Sequence, uint Layout, DigReport Report, int Missing)
{
    public string Encode(long task) => FormattableString.Invariant(
        $"{PartyOrder.Prefix} {task} DIG {Floor} {Sequence} {Layout} {Report.Done} {(int)Report.Stage} {Report.Room} {Report.Rejected} {Missing}");

    public static bool Read(string[] fields, long task, int participants, out DigMessage value)
    {
        value = default;
        if (fields.Length != 11 || fields[0] != PartyOrder.Prefix || fields[1] != task.ToString(CultureInfo.InvariantCulture) ||
            fields[2] != "DIG" || !int.TryParse(fields[3], out int floor) || !int.TryParse(fields[4], out int seq) ||
            !uint.TryParse(fields[5], out uint layout) || !int.TryParse(fields[6], out int done) ||
            !int.TryParse(fields[7], out int stage) || !int.TryParse(fields[8], out int room) ||
            !int.TryParse(fields[9], out int rejected) || !int.TryParse(fields[10], out int missing) ||
            (missing & ~participants) != 0 || seq <= 0 || floor is < 1 or > 200 || !Enum.IsDefined((DigStage)stage)) return false;
        value = new(floor, seq, layout, new(done, (DigStage)stage, room, rejected), missing);
        return value.Encode(task) == string.Join(' ', fields);
    }
}

// Each client uses the same native graph, independent of party HUD order,
// object visibility, candidate probability and remaining travel distance.
public sealed class PartyHoardBoard
{
    private readonly int[] owners = Enumerable.Repeat(-1, 25).ToArray();
    private readonly int[] original;
    private readonly int[] sequence = new int[4];
    private readonly DigReport[] reports = new DigReport[4];
    private readonly int[] refused = new int[25];
    private readonly int participants;
    private readonly int home;
    private int live;
    private int completed;
    private int reported;
    private int knownRoom = -1;
    private DigStage strongest;
    public int Floor { get; }
    public int Rooms { get; }
    public uint Layout { get; }
    public bool Collected { get; private set; }
    public int Target => Collected ? -1 : knownRoom;
    public int Completed => completed;
    public int Missing
    {
        get
        {
            int missing = participants;
            for (int i = 0; i < 4; i++)
                if ((reported & 1 << i) != 0 && reports[i].Stage == DigStage.Ready &&
                    (Assigned(i) & ~completed) == 0) missing &= ~(1 << i);
            return missing;
        }
    }
    public bool Resolved => Collected || Target < 0 && Missing == 0 && (Rooms & ~completed) == 0;

    public PartyHoardBoard(int floor, int mask, int spawn, IEnumerable<int> roomIds, Func<int,int,int> distance)
    {
        int[] all = roomIds.Distinct().Order().ToArray();
        if (mask is <= 0 or > 15 || !all.Contains(spawn) || all.Any(r => r is < 0 or >= 25))
            throw new ArgumentException("Incomplete party floor graph");
        Floor = floor;
        participants = live = mask;
        home = spawn;
        int[] seats = Enumerable.Range(0, 4).Where(i => (mask & 1 << i) != 0).ToArray();
        owners[spawn] = seats[floor % seats.Length];
        var free = all.Where(r => r != spawn).ToList();
        Rooms = free.Aggregate(0, (m,r) => m | 1 << r);
        // Spread seeds over different branches, then grow the smallest
        // region by an adjacent room whenever one is available.
        var claimed = new List<int>();
        for (int i = 0; i < seats.Length && free.Count > 0; i++)
        {
            int seed = free.OrderByDescending(r => claimed.Count == 0 ? distance(spawn,r) :
                claimed.Min(q => distance(q,r))).ThenBy(r => r).First();
            owners[seed] = seats[(floor + i) % seats.Length];
            claimed.Add(seed);
            free.Remove(seed);
        }
        while (free.Count != 0)
        {
            var next = (from r in free from seat in seats
                        let region = claimed.Where(q => owners[q] == seat).ToArray()
                        let steps = region.Min(q => distance(q,r))
                        orderby steps, region.Length, r, seat
                        select (r, seat)).First();
            owners[next.r] = next.seat;
            claimed.Add(next.r);
            free.Remove(next.r);
        }
        uint signature = (uint)(spawn + 1);
        foreach (int r in all) signature = unchecked(signature * 131 + (uint)(r * 4 + owners[r] + 1));
        Layout = signature;
        original = (int[])owners.Clone();
    }

    public int Owner(int room) => (uint)room < 25 ? owners[room] : -1;
    public int Assigned(int seat)
    {
        int result = 0;
        for (int r = 0; r < 25; r++)
            if (r != home && owners[r] == seat) result |= 1 << r;
        return result;
    }

    public bool UpdateLive(int mask)
    {
        int available = mask & participants;
        if (available == 0 || available == live) return false;
        live = available;
        for (int room = 0; room < 25; room++)
            if (owners[room] >= 0 && (live & 1 << owners[room]) == 0 &&
                ((completed & 1 << room) == 0 || room == Target))
                Transfer(room);
        return true;
    }

    private void Transfer(int room)
    {
        int eligible = live & ~refused[room];
        if (eligible == 0) return;
        // Use a fixed fallback order. Local travel progress can differ.
        for (int step = 0; step < 4; step++)
        {
            int seat = (original[room] + step) % 4;
            if ((eligible & 1 << seat) != 0) { owners[room] = seat; return; }
        }
    }

    public int Finder
    {
        get
        {
            if (Target < 0) return -1;
            if (strongest == DigStage.Marker && refused[Target] == 0) return Owner(Target);
            int best = -1;
            for (int i = 0; i < 4; i++)
            {
                var report = reports[i];
                if ((live & ~refused[Target] & 1 << i) == 0 || !report.Found || report.Room != Target) continue;
                if (best < 0 || report.Stage > reports[best].Stage ||
                    report.Stage == reports[best].Stage && i == Owner(Target)) best = i;
            }
            return best >= 0 ? best : Owner(Target);
        }
    }

    public bool Observe(int sender, int floor, uint layout, int seq, DigReport report)
    {
        if (floor != Floor || layout != Layout || (uint)sender >= 4 || (participants & 1 << sender) == 0 ||
            seq <= sequence[sender] || ((report.Done | report.Rejected) & ~Rooms) != 0 ||
            (report.Done & report.Rejected) != 0 || !Enum.IsDefined(report.Stage) ||
            (report.Found || report.Stage == DigStage.Blocked
                ? (uint)report.Room >= 25 || (Rooms & 1 << report.Room) == 0
                : report.Room != -1)) return false;
        sequence[sender] = seq;
        reported |= 1 << sender;
        reports[sender] = report;
        completed |= report.Done & Assigned(sender);
        if (report.Stage == DigStage.Collected) Collected = true;
        if (report.Found && (report.Stage > strongest ||
            report.Stage == strongest && report.Room < knownRoom))
        {
            knownRoom = report.Room;
            strongest = report.Stage;
        }
        int rejected = report.Rejected | (report.Stage == DigStage.Blocked ? 1 << report.Room : 0);
        for (int room = 0; room < 25; room++)
        {
            if ((rejected & 1 << room) == 0 || (refused[room] & 1 << sender) != 0) continue;
            refused[room] |= 1 << sender;
            if (Owner(room) == sender) Transfer(room);
        }
        return true;
    }
}
