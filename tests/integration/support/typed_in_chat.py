"""Does an agent take commands from the chat? Straight to a running server, without a proxy, which would take them first.

Run it in a stack's folder with its .env loaded, and support and the folder of the game's player.py on PYTHONPATH.
"""
import random,sys,time
from fake_player import ask
from player import *
q=random.randrange(1000,30000); A=ALPHA; host=HOSTS.get(A[0],("127.0.0.1",0))[0] if "HOSTS" in globals() else "127.0.0.1"
a=lambda *x,**k: ask(A[1],*x,**k)
print("register",a("register","server")[:2])
print("import",a("import",payload=blob(q,7,"Chatty"))[:2]); p=Player(q,A[0],7); p.run(12,lambda:p.states>0); p.server_id=ident(A); p.run(1); p.server_id^=8; p.run(.5); p.server_id^=8; p.run(2); print("state",me(A,q)); a("events")
for i,t in enumerate(("say hello","say /server list","say \x15/server two","say /other","say_team /server three","server four"),1):
    (p.type(t,3) if not hasattr(p,"sent") else p.sent.__setitem__(max(p.sent)+1,t.encode())); p.run(1); got=a("events")[2]; taken=got.startswith(f"{q} ".encode()); print("PASS" if taken==("server" in t) else "FAIL",repr(t),"->",got)
a("release",str(q))
