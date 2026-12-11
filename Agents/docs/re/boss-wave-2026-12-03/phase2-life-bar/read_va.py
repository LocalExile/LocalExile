#!/usr/bin/env python
# Phase 2: read a qword (or a byte string) out of the client PE at a given VA.
#   python -I read_va.py 0x143060968 qword
#   python -I read_va.py 0x143060968 qword 4
import os, sys, struct

sys.path.insert(0, r"F:\LocalExile-RE-Database\scripts\re\static")
import pe as P  # noqa: E402

EXE = r"F:\LocalExile-RE-Database\Client\Game.patched.exe"


def main():
    va = int(sys.argv[1], 16)
    kind = sys.argv[2] if len(sys.argv) > 2 else "qword"
    count = int(sys.argv[3]) if len(sys.argv) > 3 else 1
    exe = EXE
    if not os.path.exists(exe):
        exe = r"F:\LxClient\Game.patched.exe"
    pe = P.load(exe)
    data = pe.read(va, 64)
    if not data:
        print("read 0 bytes at", hex(va))
        return
    if kind == "qword":
        for i in range(count):
            v = struct.unpack_from("<Q", data, i * 8)[0]
            print(f"{va + i * 8:#x}  ->  {v:#018x}")
    elif kind == "dword":
        for i in range(count):
            v = struct.unpack_from("<I", data, i * 4)[0]
            print(f"{va + i * 4:#x}  ->  {v:#010x}")
    elif kind == "bytes":
        print(" ".join(f"{b:02x}" for b in data[: count or 64]))
    elif kind == "utf16":
        print(data.decode("utf-16-le", "replace").split("\x00")[0])
    elif kind == "ascii":
        print(data.decode("ascii", "replace"))


if __name__ == "__main__":
    main()
