"""Read-only: dump the engine's fixed compression table from a running server: dump_huffman.py PID > huffman_t4.json"""
import json, struct, sys
with open(f"/proc/{sys.argv[1]}/mem", "rb") as f:
    def word(a, n=1): f.seek(a); return struct.unpack(f"<{n}I", f.read(4 * n))
    codes, todo = {}, [(word(0x22E8B98)[0], "")]
    while todo:
        node, bits = todo.pop()
        if not node: continue
        left, right, _, _, symbol = word(node, 5)
        if symbol == 0x101: todo += [(left, bits + "0"), (right, bits + "1")]
        else: codes[symbol] = bits
    print(json.dumps(codes, sort_keys=True))
    print("bitmask[1] =", word(0x8CE524)[0], "symbols", len(codes), "feed", hex(word(0x2357980)[0]), file=sys.stderr)
