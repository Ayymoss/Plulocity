"""Passes a port of this machine on, UDP and TCP, as Docker does for a published one: mapped.py LISTEN_HOST GAME_PORT AGENT_PORT TO_HOST TO_GAME_PORT TO_AGENT_PORT"""
import socket, sys, threading

host, game, agent, to, to_game, to_agent = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), sys.argv[4], int(sys.argv[5]), int(sys.argv[6])
door = socket.create_server((host, agent)); udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); udp.bind((host, game)); known = {}
def copy(a, b):
    try:
        while data := a.recv(65536): b.sendall(data)
    except OSError: pass
    for s in (a, b):
        try: s.shutdown(socket.SHUT_RDWR)
        except OSError: pass
def back(s, who):
    while True: udp.sendto(s.recv(65536), who)
def take():
    while True:
        a, _ = door.accept(); b = socket.create_connection((to, to_agent)); [threading.Thread(target=copy, args=p, daemon=True).start() for p in ((a, b), (b, a))]
threading.Thread(target=take, daemon=True).start()
while True:
    data, who = udp.recvfrom(65536)
    if who not in known: s = known[who] = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.connect((to, to_game)); threading.Thread(target=back, args=(s, who), daemon=True).start()
    known[who].send(data)
