"""Shared by the admin tests."""
import os, re, socket

# IW4MAdmin's own pattern for a line of T4 "status" output
LINE = re.compile(r"^ *([0-9]+) +-?([0-9]+) +((?:[A-Z]+|[0-9]+)) +((?:[a-z]|[0-9]){8,32}|bot[0-9]+|(?:[0-9]+)) *(.{0,32}) +([0-9]+) +(\d+\.\d+\.\d+.\d+\:-*\d{1,5}|0+.0+:-*\d{1,5}|loopback|unknown) +(-*[0-9]+) +([0-9]+) *$")

def rcon(to, command, password=None):
    to = ("127.0.0.1", to) if isinstance(to, int) else to
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.settimeout(1.2); s.sendto(b"\xff" * 4 + f"rcon {password or os.environ['RCON_PASSWORD']} {command}".encode(), to)
        out = b""
        try:
            while True: out += s.recv(65535).split(b"print\n", 1)[-1]
        except TimeoutError: return out.decode("latin-1")
