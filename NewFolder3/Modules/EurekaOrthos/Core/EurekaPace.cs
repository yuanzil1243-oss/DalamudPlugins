namespace DeepDungeon.Fsd.Core.EurekaOrthos;

// Local sessions only. Missing samples use the original nearest-target order.
public sealed class EurekaPace
{
    private readonly Dictionary<(uint Job,uint Type), (int Count,float Seconds)> times = [];
    private readonly HashSet<uint> unsafeTypes = [];

    // On the next patrol prefer an adjacent room over immediately repeating the last probe.
    public static int RepeatPenalty(uint dungeon, int room, int previous) =>
        dungeon == 3 && room >= 0 && room == previous ? 2 : 0;

    public static int PotionRecheck(uint? status, bool readyCooldown) =>
        status == 580 && readyCooldown ? 100 : 500;
    public void Observe(uint job, uint type, float seconds)
    {
        if (job == 0 || type == 0 || !float.IsFinite(seconds) || seconds is < 4 or > 90) return;
        var previous = times.GetValueOrDefault((job,type));
        int n = Math.Min(5,previous.Count + 1);
        times[(job,type)] = (n,previous.Seconds + (seconds-previous.Seconds)/n);
    }
    public float Score(uint job,uint type,int floor,float distance,bool prepared)
    {
        var sample = times.GetValueOrDefault((job,type));
        float delta = sample.Count < 2 ? 0 : Math.Clamp(sample.Seconds - (floor >= 61 ? 32 : 19),-5,5);
        return distance + delta*3 - (prepared ? 1.5f : 0);
    }

    public void Retire(uint type) => unsafeTypes.Add(type);

    // Paired row IDs with repeated +14 combat observations and no recorded damage
    // or cast. Live damage or a new cast withdraws eligibility for this run.
    public bool Eligible(int floor,uint type,uint name) => !unsafeTypes.Contains(type) && (floor,type,name) switch
    {
        (>= 1 and <= 4,15819,12111) or (>= 1 and <= 3,15825,12117) or
        (>= 4 and <= 5,15821,12113) or (>= 4 and <= 6,15823,12115) or
        (>= 8 and <= 9,15814,12106) or (>= 8 and <= 9,15815,12107) or
        (>=11 and <=14,15836,12128) or (>=11 and <=12,15837,12129) or
        (>=11 and <=13,15838,12130) or (>=13 and <=15,15828,12121) or
        (>=14 and <=16,15831,12123) or (>=16 and <=19,15834,12126) or
        (>=18 and <=19,15830,12119) or (>=18 and <=19,15835,12127) or
        (>=21 and <=23,15843,12135) or (>=21 and <=24,15850,12142) or
        (>=24 and <=26,15846,12138) or (>=25 and <=27,15848,12140) or
        (>=26 and <=27,15845,12137) or (>=28 and <=29,15844,12136) or
        (>=31 and <=32,15853,12145) or (>=31 and <=34,15861,12153) or
        (>=36 and <=38,15855,12147) => true,
        _ => false
    };
    public static bool Storm(int floor,int stock,int nearby,bool open,bool aggro) =>
        floor is >=61 and <=98 && floor%10 != 0 && stock == 3 && nearby >= 2 && !open && aggro;
    public static bool CanAdd(int engaged,int nearby,float offset,bool danger,bool passageOpen) =>
        !danger && !passageOpen && engaged is >=1 and <4 && nearby > engaged && nearby <=4 &&
        Math.Abs(offset-14) <= .1f;
}
