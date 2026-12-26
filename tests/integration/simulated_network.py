"""Runs a network with simulated servers and players until stopped, to try admin tools against: simulated_network.py [FOLDER_OF_THE_PROXY]

Three World at War servers with five people, one of whom changes servers now and then. The second server goes down for
20 seconds every two minutes. Nothing leaves this machine.
"""
import os, random, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *

P = 47800; proxy = Proxy(sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy", P + 2); proxy.environment = {"PLULOCITY_ADMIN_PASSWORD_DEMO": "demo"}
servers = {"hub": Server(P + 10, 1, 18, map="mp_castle", mode="dm"), "nuke": Server(P + 12, 2, 18, map="mp_makin", mode="war"), "free": Server(P + 14, 3, 32, map="mp_airfield", mode="dm")}
proxy.network("demo", P + 1, servers, default="hub", adminView=f"127.0.0.1:{P + 3}", name="Demo Network"); proxy.write("shared/plugins/ServerCommand.json", "{}")
players = [Player(name, 100 + i, list(servers.values())[i % 3], P + 1) for i, name in enumerate(("Ann", "Bob", "Cat", "Dan", "Eve"))]
try:
    proxy.start(); print(f"admin view 127.0.0.1:{P + 3}, password demo, log {proxy.path('networks/demo/admin/games_mp.log')}\nplayers connect to 127.0.0.1:{P + 1}. Ctrl+C stops it", flush=True); began = time.time()
    while True:
        time.sleep(20); where = next((s for s in servers.values() if 100 in s.players), None)
        if where and where.up: where.typed.append(f"100 server {random.choice([n for n, s in servers.items() if s is not where])}")
        if int(time.time() - began) // 20 % 6 == 4: servers["nuke"].stop(); print("nuke is down", flush=True); time.sleep(20); servers["nuke"].start(); print("nuke is back", flush=True)
except KeyboardInterrupt: pass
finally: proxy.close()
