// Test only: bots that kill each other, so that the log has everything a match has.
init() { level thread add(); level thread fight(); }

add()
{
	wait 5;
	for (i = 0; i < 10; i++)
	{
		bot = addTestClient();
		if (isDefined(bot)) bot thread play(i);
		wait 0.2;
	}
}

play(n)
{
	self endon("disconnect");
	while (!isDefined(self.pers) || !isDefined(self.pers["team"])) wait 0.05;
	team = "axis"; if (n % 2) team = "allies";
	self notify("menuresponse", game["menu_team"], team);
	wait 0.5;
	for (;;)
	{
		if (self.sessionstate != "playing")
		{
			self.pers["class"] = "CLASS_ASSAULT"; self.class = "CLASS_ASSAULT"; self.pers["primary"] = 0; self.pers["weapon"] = undefined;
			self notify("end_respawn"); self.waitingToSpawn = false;
			self thread [[level.spawnPlayer]]();
		}
		wait 1;
	}
}

// From just below what the game can take to far above it.
long(n)
{
	text = "LONG;" + n + ";";
	size = 960 + n % 200;
	for (i = text.size; i < size; i++) text += "x";
	return text + "\n";
}

fight()
{
	wait 10;
	for (n = 0;; n++)
	{
		wait 0.15;
		logPrint("TEST;" + n + ";a line from a script; 100%s\n");
		if (n % 40 == 5) logPrint(long(n));
		if (n % 40 == 9) logPrint("in ");
		if (n % 40 == 9) logPrint("two parts\n");
		players = getEntArray("player", "classname");
		if (players.size < 2) continue;
		a = players[randomInt(players.size)]; b = players[randomInt(players.size)];
		if (a == b || !isAlive(b) || !isDefined(b.pers["class"])) continue;
		b thread [[level.callbackPlayerDamage]](a, a, 40 + randomInt(80), 0, "MOD_RIFLE_BULLET", "kar98k_mp", b.origin, (0, 0, 1), "head", 0);
	}
}
