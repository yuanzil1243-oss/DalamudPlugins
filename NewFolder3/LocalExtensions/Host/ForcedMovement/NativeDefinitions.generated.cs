// SPDX-License-Identifier: AGPL-3.0-or-later
// From ForcedMovementLab 0.2.0.1; only the normal permission entry is installed.
// CN 2026.11.25.0000.0000, reviewed 2026-12-03: same permission ABI and branch/field layout.
// Fingerprint includes the bounded 372-byte entry region and its relocated switch table.
namespace ForcedMovementLab;
internal static class NativeDefinitions
{
    internal static readonly NativeDefinition Permission = new("Permission", "E8 ?? ?? ?? ?? 84 C0 75 ?? 8B FB", 372,
        "271dd41f440f5615562a1c66daf01379bf590234b29498ff782a29704fcc20db");
}
