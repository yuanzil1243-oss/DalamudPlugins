"""Read-only native compatibility gate. Standard library only; never accesses the game process.

Run after a manual disassembly/ABI review, not to automatically approve a new binary.
Runtime addresses remain signature-derived. RVAs in the report are evidence for disk tests only.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import struct

ROOT = Path(__file__).resolve().parents[1]
REVIEWED_EXE_SHA256 = "15a24e8e26491b0cd0cb210897b8cc3540b786cf9d982e4102f6681fefdb3fb4"


def require(value, message):
    if not value:
        raise ValueError(message)


def source(name):
    return (ROOT / name).read_text(encoding="utf-8-sig")


def constant(text, name, quoted=True):
    pattern = r'\b' + re.escape(name) + (r'\s*=\s*"([^"\r\n]+)"' if quoted else r'\s*=\s*(\d+)')
    match = re.search(pattern, text)
    require(match is not None, "Missing production constant: " + name)
    return match[1] if quoted else int(match[1])


def audit(executable, output):
    data = executable.read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    require(digest == REVIEWED_EXE_SHA256, "Unreviewed executable; review ABI/disassembly before updating contracts")
    require(data[:2] == b"MZ", "Not a PE executable")
    header = struct.unpack_from("<I", data, 0x3c)[0]
    require(data[header:header + 4] == b"PE\0\0", "Invalid PE header")
    machine, count = struct.unpack_from("<HH", data, header + 4)
    optional_size = struct.unpack_from("<H", data, header + 20)[0]
    optional = header + 24
    require(machine == 0x8664 and struct.unpack_from("<H", data, optional)[0] == 0x20b, "Expected AMD64 PE32+")
    sections = []
    for index in range(count):
        offset = optional + optional_size + index * 40
        name, virtual_size, rva, size, raw = struct.unpack_from("<8sIIII", data, offset)
        flags = struct.unpack_from("<I", data, offset + 36)[0]
        require(raw + size <= len(data), "Truncated section")
        sections.append(dict(name=name.rstrip(b"\0").decode("ascii"), rva=rva,
                             virtual=virtual_size, size=size, raw=raw, flags=flags))

    def read(rva, size):
        matches = [s for s in sections if s["rva"] <= rva and rva + size <= s["rva"] + s["size"]]
        require(len(matches) == 1, "RVA read outside one backed PE section")
        offset = matches[0]["raw"] + rva - matches[0]["rva"]
        return data[offset:offset + size]

    text = next(s for s in sections if s["name"] == ".text")
    code = read(text["rva"], text["size"])
    exception_rva, exception_size = struct.unpack_from("<II", data, optional + 112 + 3 * 8)
    exception = read(exception_rva, exception_size)
    require(exception_size % 12 == 0, "Invalid unwind table size")
    regions = [struct.unpack_from("<III", exception, i)[:2] for i in range(0, len(exception), 12)]

    def scan(signature):
        pattern = b"".join(b"." if token == "??" else re.escape(bytes.fromhex(token)) for token in signature.split())
        hits = [text["rva"] + m.start() for m in re.finditer(pattern, code, re.DOTALL)]
        require(len(hits) == 1, "Native signature missing/ambiguous: " + signature)
        return hits[0]

    def call(site):
        require(read(site, 1) == b"\xe8", "Expected relative CALL")
        return site + 5 + struct.unpack("<i", read(site + 1, 4))[0]

    backend = source("LocalExtensions/Host/Movement/NativeSpeedBackend.cs")
    speed = source("LocalExtensions/Host/Movement/NativeSpeedContract.cs")
    anti = source("LocalExtensions/Core/AntiDisplacement/NativeContract.cs")
    permission = re.search(r'new\("Permission",\s*"([^"]+)",\s*(\d+),\s*"([0-9a-f]{64})"\)',
                          source("LocalExtensions/Host/ForcedMovement/NativeDefinitions.generated.cs"))
    require(permission is not None, "Missing production permission contract")
    target_site = scan(constant(backend, "TargetSpeedSignature"))
    target = call(target_site)
    updater = scan(constant(speed, "UpdateSignature"))
    displacement = scan(constant(anti, "BodySignature")) - constant(anti, "BodyOffset", False)
    permission_site = scan(permission[1])
    permission_entry = call(permission_site)
    walk_site = scan(constant(backend, "WalkInstanceSignature"))
    walk = walk_site + 7 + struct.unpack("<i", read(walk_site + 3, 4))[0]
    require(any(s["rva"] <= walk and walk + 320 <= s["rva"] + s["virtual"] and
                s["flags"] & 0x80000000 for s in sections), "Walk controller outside writable section")
    definitions = {
        "speedGetter": (target, 404, "9d954aed37668de4cc9d4f267984194bdf5f1fff33090ca707089b519e973a48"),
        "speedUpdater": (updater, constant(speed, "UpdateLength", False), constant(speed, "UpdateSha256")),
        "displacement": (displacement, constant(anti, "Length", False), constant(anti, "Sha256")),
        "permission": (permission_entry, int(permission[2]), permission[3]),
    }
    functions = {}
    for name, (entry, length, expected) in definitions.items():
        require(text["rva"] <= entry and entry + length <= text["rva"] + text["virtual"], name + " outside .text")
        require(sum(begin == entry for begin, end in regions) == 1, name + " not a unique unwind entry")
        body = read(entry, length)
        actual = hashlib.sha256(body).hexdigest()
        require(actual == expected, name + " production contract mismatch")
        functions[name] = dict(entryRvaEvidenceOnly=hex(entry), length=length, sha256=actual,
                               matchingProductionContract=True, uniqueUnwindEntry=True)
    for offset in (0x84, 0xfc):
        require(call(updater + offset) == target, "Updater getter CALL target mismatch")
    table = struct.unpack("<8I", read(permission_entry + 0x154, 32))
    relative_table = [rva - permission_entry for rva in table]
    require(all(offset in (0x74, 0x83, 0x92, 0xa1, 0xb0, 0xbf) for offset in relative_table), "Permission switch table target mismatch")
    functions["permission"]["relativeSwitchTargets"] = [hex(x) for x in relative_table]
    report = dict(kind="offline-disk-audit-no-process-access", executable=str(executable),
                  gameVersion=executable.with_name("ffxivgame.ver").read_text().strip(),
                  gameSha256=digest, functions=functions, updaterRva=hex(updater), getterRva=hex(target),
                  walkInstanceRvaEvidenceOnly=hex(walk), allFiveSignaturesUnique=True,
                  runtimeFixedRvas=False, gameRuntimeVerified=False)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"result": "passed", "gameVersion": report["gameVersion"],
                      "contracts": list(functions), "output": str(output)}, ensure_ascii=False))
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    audit(args.exe.resolve(), args.output.resolve())
