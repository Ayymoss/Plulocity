"""A game log as the proxy sends it, which is how IW4MAdmin gets it too. Comes back by itself, as that does."""
import base64, json, os, socket, threading, time, urllib.parse

class PushedLog:
    """Of one server, or without a name of the network as one server."""
    def __init__(self, view, name="", key="next", password=None):
        self.view, self.key, self.password = view, key, password or os.environ["RCON_PASSWORD"]
        self.path = base64.urlsafe_b64encode(b"/" + name.encode()).decode(); self.head, self.text = "", ""; self.lines, self.times = [], []; self.missed = self.quiet = 0; self.leaving = False
        self.connect(); threading.Thread(target=self.read, daemon=True).start()
        end = time.time() + 3
        while self.key == "next" and "200" in self.head and time.time() < end and name != "later": time.sleep(.02)

    def connect(self):
        self.s = socket.create_connection(self.view, 5); login = base64.b64encode(b":" + self.password.encode()).decode()
        self.s.sendall(f"GET /log/{self.path}/{urllib.parse.quote(self.key, safe='')} HTTP/1.1\r\nHost: x\r\nAuthorization: Basic {login}\r\n\r\n".encode())
        self.f = self.s.makefile("rb"); self.head = b"".join(iter(self.f.readline, b"\r\n")).decode(); self.s.settimeout(None)

    def read(self):
        while not self.leaving:
            try:
                for line in self.f:
                    if line == b"\n": self.quiet += 1; continue
                    m = json.loads(line); self.missed += m["missed"]; self.text += m["data"]; new = m["data"].splitlines(); self.times += [time.time()] * len(new); self.lines += new; self.key = m["next_key"]
            except (OSError, ValueError): pass
            if "200" not in self.head: return
            time.sleep(.3)
            try:
                if not self.leaving: self.connect()
            except OSError: pass

    def leave(self):
        self.leaving = True
        try: self.s.shutdown(socket.SHUT_RDWR)
        except OSError: pass
        self.s.close()
