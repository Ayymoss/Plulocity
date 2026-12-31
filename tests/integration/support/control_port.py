"""Sends commands to the control port of a proxy on this machine, whose files are in `config` in the current folder unless said otherwise."""
import os, socket, subprocess


def token(config="config"):
    """What has to be said first, with the end of its line. On a stack the proxy may run as another user."""
    path = os.path.join(config, "state", "control-token")
    try:
        with open(path) as f: return f.read()
    except PermissionError:
        if os.name == "nt": raise
        return subprocess.run(["sudo", "cat", path], capture_output=True, text=True, check=True).stdout


def say(port, text, seconds=20):
    """The whole answer to just this."""
    with socket.create_connection(("127.0.0.1", port), 5) as s:
        s.settimeout(seconds); s.sendall(text.encode()); s.shutdown(socket.SHUT_WR); return b"".join(iter(lambda: s.recv(65536), b"")).decode()


def send(port, command, seconds=20, config="config"): return say(port, f"{token(config)}{command}\n", seconds).strip()
