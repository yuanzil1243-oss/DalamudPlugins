using System.Text.Json;

namespace DeepDungeon.Fsd.Core;

public enum FeatureTriggerKind { AntiDisplacement, ForcedMovement, GcdProtection }
public sealed record FeatureTriggerCountData(int SchemaVersion = 1, long AntiDisplacement = 0,
    long ForcedMovement = 0, long GcdProtection = 0);

/// <summary>Monotonic totals. Native callbacks only change memory; the host flushes on its update thread.</summary>
public sealed class FeatureTriggerCounters : IDisposable
{
    private readonly object sync = new(), saveSync = new();
    private readonly string? path;
    private FeatureTriggerCountData data = new();
    private long revision, savedRevision;
    private bool readOnly, invalidPrimary;
    public string? SaveError { get; private set; }

    public FeatureTriggerCounters(string? filePath = null, Version? loadingVersion = null)
    {
        path = filePath == null ? null : Path.GetFullPath(filePath);
        if (path == null) return;
        int existing = 0, valid = 0;
        FeatureTriggerCountData? primary = null;
        foreach (string name in new[] { path, path + ".bak" })
        {
            if (!File.Exists(name)) continue;
            existing++;
            try
            {
                if (ReadCounts(name) is not { } loaded)
                {
                    readOnly = true;
                    continue;
                }
                if (name == path) primary = loaded;
                Merge(loaded);
                valid++;
            }
            catch (Exception ex) when (IsReadFailure(ex)) { }
        }
        invalidPrimary = primary == null && File.Exists(path);

        if (loadingVersion != null)
        {
            // This directory belongs to this plugin identity. A public build must never merge U-lab totals.
            string directory = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, "LocalCompatibilityBackups");
            try
            {
                if (Directory.Exists(directory))
                    foreach (var archive in Directory.EnumerateFiles(directory, "trigger-counts-before-*.json"))
                    {
                        try
                        {
                            if (ReadCounts(archive) is not { } saved) continue;
                            Merge(saved);
                            valid++;
                        }
                        catch (Exception ex) when (IsReadFailure(ex)) { }
                    }
                if (valid > 0 && !readOnly) PreserveUpgradeSnapshot(directory, loadingVersion);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { SaveError = "無法備份升級前的觸發次數。"; }
        }
        if (existing > 0 && valid == 0) readOnly = true;
        if (readOnly) SaveError = "计数文件损坏或版本较新，暂不覆盖原记录。";
        else if (valid > 0 && data != primary) revision = 1;
    }

    private static FeatureTriggerCountData? ReadCounts(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = json.RootElement;
        if (root.GetProperty(nameof(FeatureTriggerCountData.SchemaVersion)).GetInt32() != 1) return null;
        long a = root.GetProperty(nameof(FeatureTriggerCountData.AntiDisplacement)).GetInt64();
        long f = root.GetProperty(nameof(FeatureTriggerCountData.ForcedMovement)).GetInt64();
        long g = root.GetProperty(nameof(FeatureTriggerCountData.GcdProtection)).GetInt64();
        if (a < 0 || f < 0 || g < 0) throw new InvalidDataException("Negative counter.");
        return new(1, a, f, g);
    }

    private static bool IsReadFailure(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or
        JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException;

    private void Merge(FeatureTriggerCountData saved) => data = new(1,
        Math.Max(data.AntiDisplacement, saved.AntiDisplacement), Math.Max(data.ForcedMovement, saved.ForcedMovement),
        Math.Max(data.GcdProtection, saved.GcdProtection));

    private void PreserveUpgradeSnapshot(string directory, Version version)
    {
        string archive = Path.Combine(directory, $"trigger-counts-before-{version}.json");
        if (File.Exists(archive)) return;
        Directory.CreateDirectory(directory);
        string temporary = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(data));
            if (ReadCounts(temporary) != data) throw new IOException("Counter snapshot did not verify.");
            try { File.Move(temporary, archive); }
            catch (IOException) when (File.Exists(archive)) { }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public FeatureTriggerCountData Snapshot() { lock (sync) return data; }
    public long Count(FeatureTriggerKind kind)
    {
        lock (sync) return kind switch
        {
            FeatureTriggerKind.AntiDisplacement => data.AntiDisplacement,
            FeatureTriggerKind.ForcedMovement => data.ForcedMovement,
            FeatureTriggerKind.GcdProtection => data.GcdProtection,
            _ => 0
        };
    }
    public void Record(FeatureTriggerKind kind)
    {
        lock (sync)
        {
            long value = Count(kind);
            if (value == long.MaxValue || !Enum.IsDefined(kind)) return;
            data = kind switch
            {
                FeatureTriggerKind.AntiDisplacement => data with { AntiDisplacement = value + 1 },
                FeatureTriggerKind.ForcedMovement => data with { ForcedMovement = value + 1 },
                _ => data with { GcdProtection = value + 1 }
            };
            revision++;
        }
    }

    public bool Flush()
    {
        lock (saveSync)
        {
            FeatureTriggerCountData snapshot;
            long captured;
            lock (sync)
            {
                if (path == null || revision == savedRevision) return true;
                if (readOnly) return false;
                snapshot = data; captured = revision;
            }
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, new JsonSerializerOptions { WriteIndented = true });
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, FileOptions.WriteThrough)) { stream.Write(bytes); stream.Flush(true); }
                if (invalidPrimary && File.Exists(path))
                    File.Move(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
                invalidPrimary = false;
                if (File.Exists(path)) File.Replace(temporary, path, path + ".bak", ignoreMetadataErrors: true);
                else File.Move(temporary, path);
                lock (sync) savedRevision = captured;
                SaveError = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { SaveError = "计数暂未保存，将自动重试：" + ex.GetType().Name; return false; }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
    public void Dispose() => Flush();
}
