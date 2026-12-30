"""How Call of Duty and United Offensive pack what follows "connect": Quake III's Huffman codes, which follow from what has come so far."""
class Node:
    def __init__(self, weight=0, symbol=None): self.weight, self.symbol, self.parent, self.kids = weight, symbol, None, None

class Codes:
    def __init__(self): self.unseen = self.root = Node(); self.order = [self.unseen]; self.known = {}
    def path(self, node):
        bits = []
        while node.parent: bits.append(node.parent.kids[1] is node); node = node.parent
        return bits[::-1]
    def put(self, old, by, parent):
        if parent is None: self.root = by
        else: parent.kids[parent.kids.index(old)] = by
    def add(self, symbol):
        if symbol in self.known: return self.increment(self.known[symbol])
        leaf, inner = Node(1, symbol), Node(1); parent = self.unseen.parent; self.put(self.unseen, inner, parent); inner.parent, inner.kids = parent, [self.unseen, leaf]; self.unseen.parent = leaf.parent = inner
        self.known[symbol] = leaf; self.order[1:1] = [leaf, inner]; self.increment(parent)
    def increment(self, node):
        if node is None: return
        o = self.order; place = last = o.index(node)
        while last + 1 < len(o) and o[last + 1].weight == node.weight: last += 1
        if last != place:
            other = o[last]
            if other is not node.parent:
                a, b = node.parent, other.parent; i, j = a and a.kids.index(node), b and b.kids.index(other)
                if a: a.kids[i] = other
                else: self.root = other
                if b: b.kids[j] = node
                else: self.root = node
                node.parent, other.parent = b, a
            o[place], o[last] = other, node
        node.weight += 1
        if node.parent:
            self.increment(node.parent); place = o.index(node)
            if place and o[place - 1] is node.parent: o[place - 1], o[place] = o[place], o[place - 1]

def pack(data):
    codes, bits = Codes(), []
    for c in data:
        if c in codes.known: bits += codes.path(codes.known[c])
        else: bits += codes.path(codes.unseen) + [c >> i & 1 for i in range(7, -1, -1)]
        codes.add(c)
    out = bytearray(len(bits) // 8 + 1)
    for i, b in enumerate(bits): out[i >> 3] |= b << (i & 7)
    return len(data).to_bytes(2, "big") + out

def unpack(data):
    codes, out, at = Codes(), bytearray(), 16; bit = lambda i: data[i >> 3] >> (i & 7) & 1
    while len(out) < int.from_bytes(data[:2], "big"):
        node = codes.root
        while node.kids: node = node.kids[bit(at)]; at += 1
        c = node.symbol
        if node is codes.unseen:
            c = 0
            for _ in range(8): c = c << 1 | bit(at); at += 1
        out.append(c); codes.add(c)
    return bytes(out)
