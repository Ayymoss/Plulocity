"""Carries addresses and offsets from one build of an engine to another: match.py KNOWN.exe OTHER.exe VALUE...

Pairs up functions that look alike in both, lines up their instructions, and prints what stands
in the other build where VALUE (hex: a function, a variable, a call site or a structure offset)
stands in the known one, with how many places agree. More than one answer, or few places, means
look for yourself. The slow part is kept in KNOWN.exe-OTHER.exe.pairs.
"""
import bisect, collections, difflib, os, pickle, re, struct, sys
import pefile
from capstone import Cs, CS_ARCH_X86, CS_MODE_32

NUMBER = re.compile(r"0x[0-9a-f]+")

class Build:
    def __init__(self, path):
        pe = pefile.PE(path, fast_load=True)
        self.base, self.image = pe.OPTIONAL_HEADER.ImageBase, pe.get_memory_mapped_image()
        text = next(s for s in pe.sections if s.Name.startswith(b".text"))
        self.lo = self.base + text.VirtualAddress; self.hi = self.lo + text.Misc_VirtualSize
        code = self.image[self.lo - self.base:self.hi - self.base]
        starts = set()
        for i in range(len(code) - 5):
            if code[i] == 0xE8:
                t = self.lo + i + 5 + struct.unpack_from("<i", code, i + 1)[0]
                if self.lo <= t < self.hi and (t & 15 == 0 or code[t - self.lo - 1] in (0xCC, 0xC3, 0x90)): starts.add(t)
        for m in re.finditer(rb"\xcc+", code):
            if (self.lo + m.end()) & 15 == 0: starts.add(self.lo + m.end())
        self.starts = sorted(starts)
        md = Cs(CS_ARCH_X86, CS_MODE_32)
        self.functions = {}
        for a, end in zip(self.starts, self.starts[1:] + [self.hi]):
            out = []
            for ins in md.disasm_lite(code[a - self.lo:min(end, a + 0x6000) - self.lo], a):
                if ins[2] == "int3": break
                out.append((ins[0], ins[2], ins[3]))
            if out: self.functions[a] = out
        self.shapes = {a: [self.shape(i) for i in f] for a, f in self.functions.items()}

    def text(self, a):
        o = a - self.base
        if not 0 <= o < len(self.image) or self.lo <= a < self.hi: return None
        s = self.image[o:self.image.find(b"\0", o, o + 200)]
        return s.decode() if len(s) > 3 and all(c in (9, 10, 13) or 32 <= c < 127 for c in s) else None

    def shape(self, ins):
        def number(m):
            v = int(m[0], 16)
            if ins[1][0] == "j" or v >= 0x200: return repr(self.text(v)) if self.text(v) else "N"
            return m[0]
        return ins[1] + " " + NUMBER.sub(number, ins[2])

    def owner(self, a): return self.starts[bisect.bisect_right(self.starts, a) - 1]
    def callees(self, a): return [(i, int(o, 16)) for i, (_, m, o) in enumerate(self.functions[a]) if m in ("call", "jmp") and o.startswith("0x")]

def pair(a, b):
    pairs, back = {}, {}
    def add(x, y):
        if x in pairs or y in back or x not in a.functions or y not in b.functions: return False
        pairs[x] = y; back[y] = x; return True
    def unique(key):
        for build in (a, b):
            seen = collections.defaultdict(list)
            for f in build.functions:
                k = key(build, f)
                if k: seen[k].append(f)
            yield {k: v[0] for k, v in seen.items() if len(v) == 1}
    def words(build, f): return tuple(sorted({s for i in build.shapes[f] for s in re.findall(r"'.{6,}?'(?![\w])", i)}))
    whole, other = unique(lambda b, f: tuple(b.shapes[f]) if len(b.shapes[f]) > 12 else None)
    for k in whole.keys() & other.keys(): add(whole[k], other[k])
    named, other = unique(words)
    for k in named.keys() & other.keys(): add(named[k], other[k])
    todo = list(pairs)
    while todo:
        x = todo.pop(); y = pairs[x]
        sa, sb = a.shapes[x], b.shapes[y]
        for m in difflib.SequenceMatcher(None, sa, sb, False).get_matching_blocks():
            for i in range(m.size):
                p, q = a.functions[x][m.a + i], b.functions[y][m.b + i]
                if p[1] in ("call", "jmp") and p[2].startswith("0x") and q[2].startswith("0x"):
                    u, v = int(p[2], 16), int(q[2], 16)
                    if u in a.shapes and v in b.shapes and u not in pairs and v not in back:
                        r = difflib.SequenceMatcher(None, a.shapes[u][:400], b.shapes[v][:400], False).ratio()
                        if r > .6 and add(u, v): todo.append(u)
    return pairs

def main():
    known, other, *values = sys.argv[1:]
    cache = f"{known}-{os.path.basename(other)}.pairs"
    if os.path.exists(cache): a, b, pairs, votes = pickle.load(open(cache, "rb"))
    else:
        sys.setrecursionlimit(10000)
        a, b = Build(known), Build(other)
        pairs = pair(a, b)
        votes = collections.defaultdict(collections.Counter)
        for x, y in pairs.items():
            votes[x][y] += 1000
            for m in difflib.SequenceMatcher(None, a.shapes[x], b.shapes[y], False).get_matching_blocks():
                for i in range(m.size):
                    p, q = a.functions[x][m.a + i], b.functions[y][m.b + i]
                    votes[p[0]][q[0]] += 1  # call sites
                    for u, v in zip(NUMBER.findall(p[2]), NUMBER.findall(q[2])): votes[int(u, 16)][int(v, 16)] += 1
        pickle.dump((a, b, pairs, votes), open(cache, "wb"))
        print(f"{len(pairs)} of {len(a.functions)} functions paired", file=sys.stderr)
    for v in values:
        n = int(v, 16)
        print(v, "->", ", ".join(f"{k:x} ({c})" for k, c in votes[n].most_common(4)) or "?", f"  in {a.owner(n):x} -> {pairs.get(a.owner(n), 0):x}" if a.lo <= n < a.hi else "")

if __name__ == "__main__": main()
