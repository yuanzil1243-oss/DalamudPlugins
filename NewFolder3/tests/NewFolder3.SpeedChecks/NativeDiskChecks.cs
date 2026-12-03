using System.Reflection.PortableExecutable;
using System.Text.Json;
using AntiContract = AntiDisplacementV2.NativeContract;
using PermissionContracts = ForcedMovementLab.NativeDefinitions;

// Uses the actual production contracts and the user's executable, never executable test stubs.
internal static class NativeDiskChecks
{
    internal static void Run(Action<string, Action> check)
    {
        string? executable = Environment.GetEnvironmentVariable("SPEED_START_AUDIT_EXE");
        string? auditPath = Environment.GetEnvironmentVariable("SPEED_START_AUDIT_JSON");
        if (executable == null || auditPath == null) return;
        using var json = JsonDocument.Parse(File.ReadAllText(auditPath));
        using var file = File.OpenRead(executable);
        using var pe = new PEReader(file);
        byte[] Body(string name, int length)
        {
            int rva = Convert.ToInt32(json.RootElement.GetProperty("functions").GetProperty(name)
                .GetProperty("entryRvaEvidenceOnly").GetString(), 16);
            return pe.GetSectionData(rva).GetContent(0, length).ToArray();
        }
        static void Require(bool value) { if (!value) throw new Exception("Production native disk contract regression"); }
        byte[] displacement = Body("displacement", AntiContract.Length);
        var permission = PermissionContracts.Permission;
        byte[] permissions = Body("permission", permission.Length);
        check("client-update-displacement-production-disk-and-original-live", () =>
        {
            Require(AntiContract.DiskMatches(displacement));
            Require(AntiContract.Validate(displacement, displacement) == "原始入口");
            Require(!AntiContract.DiskMatches(displacement.AsSpan(1)));
            byte[] drift = (byte[])displacement.Clone();
            for (int i = 0; i < drift.Length; i++)
            {
                drift[i] ^= 1; Require(!AntiContract.DiskMatches(drift)); drift[i] ^= 1;
            }
        });
        check("client-update-displacement-known-entry-and-tail-rejection", () =>
        {
            byte[] live = (byte[])displacement.Clone();
            new byte[] { 0xff, 0x24, 0x25, 0, 0, 0, 0, 0x90, 0x90, 0x90, 0x90 }.CopyTo(live, 0);
            Require(AntiContract.Validate(displacement, live).Contains("已识别"));
            static bool Rejected(byte[] disk, byte[] code)
            {
                try { AntiContract.Validate(disk, code); return false; }
                catch (InvalidOperationException) { return true; }
            }
            live[^1] ^= 1; Require(Rejected(displacement, live)); live[^1] ^= 1;
            live[0] = 0xcc; Require(Rejected(displacement, live));
            Require(Rejected(displacement, live[..^1]));
        });
        check("client-update-permission-production-region-and-all-byte-drift", () =>
        {
            Require(permission.Matches(permissions));
            Require(!permission.Matches(permissions.AsSpan(1)));
            byte[] drift = (byte[])permissions.Clone();
            for (int i = 0; i < drift.Length; i++)
            {
                drift[i] ^= 1; Require(!permission.Matches(drift)); drift[i] ^= 1;
            }
        });
    }
}
