// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MoveSpeedLab;

/// <summary>
/// Verified against CN 2026.11.25.0000.0000 on 2026-12-03, executable SHA256
/// 15a24e8e26491b0cd0cb210897b8cc3540b786cf9d982e4102f6681fefdb3fb4.
/// Updater control flow, ABI, field offsets and getter call sites are unchanged; relocated operands were reviewed.
/// No runtime RVA is stored. Both relative CALLs must resolve to the separately scanned target getter.
/// The entire bounded updater body must match before either hook is installed. A registered host
/// entry prefix can be reconstructed only in a managed copy; unknown patches still fail closed.
/// </summary>
internal static class NativeSpeedContract
{
    internal const string UpdateSignature = "40 53 48 83 EC 50 80 79 3C 00 48 8B D9 0F 84 ?? ?? ?? ?? 48 89 7C 24 68 48 8B 79 20 48 8B CF E8";
    internal const int UpdateLength = 567;
    internal const string UpdateSha256 = "e17359b6b969474df6f57adc2d3d3e2b17a257cf1117eab5d79514ba046c5328";

    internal static bool Matches(ReadOnlySpan<byte> body, long updater, long target) =>
        body.Length == UpdateLength && updater != 0 && target != 0 &&
        CallsTarget(body, 0x84, updater, target) && CallsTarget(body, 0xfc, updater, target) &&
        Convert.ToHexString(SHA256.HashData(body)).Equals(UpdateSha256, StringComparison.OrdinalIgnoreCase);

    internal static bool MatchesRegisteredHook(ReadOnlySpan<byte> liveBody, long updater, long target,
        ReadOnlySpan<byte> registeredOriginalPrefix)
    {
        if (liveBody.Length != UpdateLength || registeredOriginalPrefix.Length is < 5 or > 0x32 ||
            !HasSupportedEntryJump(liveBody, registeredOriginalPrefix.Length)) return false;
        byte[] reconstructed = liveBody.ToArray();
        registeredOriginalPrefix.CopyTo(reconstructed);
        return Matches(reconstructed, updater, target);
    }

    internal static bool HasSupportedEntryJump(ReadOnlySpan<byte> body, int prefixLength)
    {
        if (prefixLength is < 5 or > 0x32 || body.Length < prefixLength) return false;
        int instructionLength = body[0] == 0xe9 ? 5 :
            body.Length >= 6 && body[0] == 0xff && body[1] == 0x25 ? 6 :
            body.Length >= 7 && body[0] == 0xff && body[1] == 0x24 && body[2] == 0x25 ? 7 : 0;
        if (instructionLength == 0 || instructionLength > prefixLength) return false;
        for (int i = instructionLength; i < prefixLength; i++) if (body[i] != 0x90) return false;
        return true;
    }

    internal static bool CallsTarget(ReadOnlySpan<byte> body, int offset, long updater, long target) =>
        offset >= 0 && offset <= body.Length - 5 && body[offset] == 0xe8 &&
        updater + offset + 5 + BinaryPrimitives.ReadInt32LittleEndian(body.Slice(offset + 1, 4)) == target;
}
