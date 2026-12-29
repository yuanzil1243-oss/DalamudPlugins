using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace DeepDungeon.Fsd.Core;

public readonly record struct AtlasScope(uint Dungeon, uint Territory, int Floor, int Layout);
public readonly record struct AtlasPoint(AtlasScope Scope, int Room, string Kind, float X, float Y, float Z, int Count)
{
    public Vector3 Position() => new(X,Y,Z);
    public bool Valid() => Scope.Dungeon is >= 1 and <= 4 && Scope.Territory is > 0 and < 65536 &&
        Scope.Floor > 0 && Scope.Floor < (Scope.Dungeon == 1 ? 200 : 100) && Scope.Layout is >= 0 and < 256 &&
        Room is >= 0 and < 25 && Kind is "Hoard" or "Trap" && Count is > 0 and <= 1000000 &&
        float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z) &&
        Math.Abs(X) <= 1024 && Math.Abs(Y) <= 1024 && Math.Abs(Z) <= 1024;
}

public sealed class HoardAtlas(string root)
{
    private sealed record MapFile(int Version, AtlasPoint[] Points);
    private string Local => Path.Combine(root, "Local", "observed.json");
    public string Root => root;
    private static readonly object Gate = new();
    private static AtlasPoint[] Read(string path)
    {
        if (!File.Exists(path)) return [];
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 16 * 1024 * 1024) throw new InvalidDataException("地圖檔案過大");
        var map = JsonSerializer.Deserialize<MapFile>(stream);
        if (map is not { Version: 1, Points.Length: <= 100000 } || map.Points.Any(p => !p.Valid()))
            throw new InvalidDataException("無效地圖資料或版本");
        return map.Points;
    }

    public static bool Same(AtlasPoint a, AtlasPoint b) => a.Scope == b.Scope && a.Room == b.Room &&
        a.Kind == b.Kind && Vector3.DistanceSquared(a.Position(), b.Position()) <= .25f;
    public void Record(IReadOnlyList<AtlasPoint> observations)
    {
        if (observations.Count == 0) return;
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Local)!);
            using var mutex = new System.Threading.Mutex(false, @"Local\NF3HoardAtlasWriteV1");
            try { if (!mutex.WaitOne(5000)) throw new IOException("地圖寫入忙碌"); }
            catch (System.Threading.AbandonedMutexException) { }
            try
            {
                var points = Read(Local).ToList();
                foreach (var p in observations)
                {
                    if (!p.Valid()) continue;
                    int ix = points.FindIndex(v => Same(p,v));
                    if (ix < 0) points.Add(p with { Count = 1 });
                    else points[ix] = points[ix] with { Count = Math.Min(1000000, points[ix].Count + 1) };
                }
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new MapFile(1,points.ToArray()));
                if (points.Count > 100000 || bytes.Length > 16 * 1024 * 1024) throw new IOException("本地地圖容量已滿");
                File.WriteAllBytes(Local + ".tmp", bytes);
                File.Move(Local + ".tmp", Local, true);
            }
            finally { mutex.ReleaseMutex(); }
        }
    }

    public AtlasPoint[] Candidates(AtlasScope scope, Action<string> warn)
    {
        Directory.CreateDirectory(root);
        var found = new List<AtlasPoint>();
        foreach (var file in Directory.EnumerateFiles(root,"NF3-Map-*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(64).Prepend(Local))
        {
            try
            {
                foreach (var p in Read(file))
                {
                    if (p.Scope != scope || p.Kind != "Hoard") continue;
                    if (found.Count >= 512) break;
                    if (!found.Any(v => Same(v,p))) found.Add(p);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            { warn(Path.GetFileName(file)); }
        }
        return found.ToArray();
    }

    public (int Hoards,int Traps) Counts()
    {
        var points = Read(Local);
        int h = points.Count(p => p.Kind == "Hoard");
        return (h,points.Length-h);
    }

    public string Export()
    {
        var points = Read(Local);
        if (points.Length == 0) throw new InvalidOperationException("尚未採集到寶藏或陷阱點位");
        var dir = Path.Combine(root,"Export");
        Directory.CreateDirectory(dir);
        string name = $"NF3-Map-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        string path = Path.Combine(dir,name + ".zip");
        using var zip = ZipFile.Open(path,ZipArchiveMode.Create);
        using (var stream = zip.CreateEntry(name + ".json").Open())
            JsonSerializer.Serialize(stream,new MapFile(1,points));
        using (var writer = new StreamWriter(zip.CreateEntry(name + "-说明.txt").Open()))
            writer.WriteLine(@"使用支持地图分享的 NF3。右键点击「導出挖寶地圖」，解压 ZIP 后将其中的 NF3-Map-*.json 放入 文档\NewFolder3\挖宝地图\ 根目录，不要再套一层文件夹。下一层自动读取。仅导入可信来源的文件。移除对应文件即可停用。陷阱只记录，不用于盲踩。");
        return path;
    }
}
