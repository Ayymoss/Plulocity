"""Static analysis helper: disasm.py EXE xref TEXT... | func ADDR [MAX] | callers ADDR | refs ADDR"""
import bisect, struct, sys
import pefile
from capstone import Cs, CS_ARCH_X86, CS_MODE_32

exe = sys.argv[1]
pe = pefile.PE(exe, fast_load=True)
base = pe.OPTIONAL_HEADER.ImageBase
image = pe.get_memory_mapped_image()
text = next(s for s in pe.sections if s.Name.startswith(b".text"))
lo, hi = base + text.VirtualAddress, base + text.VirtualAddress + text.Misc_VirtualSize
md = Cs(CS_ARCH_X86, CS_MODE_32)
code = image[lo - base:hi - base]

calls = {}
for i in range(len(code) - 5):
    if code[i] in (0xE8, 0xE9):
        t = lo + i + 5 + struct.unpack_from("<i", code, i + 1)[0]
        if lo <= t < hi: calls.setdefault(t, []).append((lo + i, code[i]))
starts = sorted(t for t, c in calls.items() if any(o == 0xE8 for _, o in c))

def cstr(a):
    o = a - base
    if not 0 <= o < len(image) or lo <= a < hi: return None
    e = image.find(b"\0", o, o + 160)
    s = image[o:e] if e > o else b""
    return s.decode() if len(s) > 2 and all(c in (9, 10, 13) or 32 <= c < 127 for c in s) else None

def start(a):
    # Nearest call target, else nearest int3-padded boundary, whichever is closer.
    i = bisect.bisect_right(starts, a) - 1
    s = starts[i] if i >= 0 else lo
    p = code.rfind(b"\xcc\xcc", 0, a - lo)
    return max(s, lo + p + 2) if p >= 0 else s

def refs(v):
    b, o, out = struct.pack("<I", v), -1, []
    while (o := code.find(b, o + 1)) >= 0: out.append(lo + o)
    return out

def dump(a, limit):
    n = 0
    for ins in md.disasm(code[a - lo:a - lo + limit * 8], a):
        note = ""
        for op in ins.op_str.replace("[", " ").replace("]", " ").replace(",", " ").split():
            if op.startswith("0x"):
                s = cstr(int(op, 16))
                if s: note = " ; " + repr(s[:90])
        print(f"{ins.address:x} {ins.mnemonic} {ins.op_str}{note}")
        n += 1
        if n >= limit or ins.mnemonic == "int3": break

cmd, args = sys.argv[2], sys.argv[3:]
if cmd == "xref":
    for t in args:
        o = -1
        while (o := image.find(t.encode(), o + 1)) >= 0:
            s = image.rfind(b"\0", 0, o) + 1 + base
            r = refs(s)
            if r: print(hex(s), repr(cstr(s)), [f"{x:x} in {start(x):x}" for x in r])
elif cmd == "func": dump(int(args[0], 16), int(args[1]) if len(args) > 1 else 200)
elif cmd == "callers":
    for a in args:
        t = int(a, 16); print(a, [f"{x:x} in {start(x):x}" for x, _ in calls.get(t, [])], "data", [f"{x:x} in {start(x):x}" for x in refs(t)])
elif cmd == "refs":
    for a in args: print(a, [f"{x:x} in {start(x):x}" for x in refs(int(a, 16))][:60])
