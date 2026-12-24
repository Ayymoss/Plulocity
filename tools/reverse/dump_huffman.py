"""Read-only: dump the engine's fixed compression table from a running server: dump_huffman.py PID [ROOT] > huffman_t4.json

ROOT is where the pointer to the tree is: 22E8B98 in t4mp.exe, 3690758 in t4sp.exe. Both have the same table."""
import json, struct, sys
with open(f"/proc/{sys.argv[1]}/mem", "rb") as f:
    def word(a, n=1): f.seek(a); return struct.unpack(f"<{n}I", f.read(4 * n))
    codes, todo = {}, [(word(int(sys.argv[2], 16) if len(sys.argv) > 2 else 0x22E8B98)[0], "")]
    while todo:
        node, bits = todo.pop()
        if not node: continue
        left, right, _, _, symbol = word(node, 5)
        if symbol == 0x101: todo += [(left, bits + "0"), (right, bits + "1")]
        else: codes[symbol] = bits
    print(json.dumps(codes, sort_keys=True))
    print(len(codes), "symbols", file=sys.stderr)
