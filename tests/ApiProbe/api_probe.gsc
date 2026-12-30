// The game's half of tests/integration/test_scripts.py. For the test stack only.
init()
{
	level thread on_connect();
	for (;;)
	{
		text = plulocity_receive("probe");
		if (isDefined(text)) plulocity_send("echo", text);
		answer(plulocity_receive("ask"));
		line = plulocity_receive("probe_log");
		if (isDefined(line)) logPrint(line + "\n");
		if (isDefined(plulocity_receive("misuse"))) level thread misuse();
		if (isDefined(plulocity_receive("bot_add"))) level.probe_bot = addTestClient();
		if (isDefined(plulocity_receive("bot_kick"))) kick(level.probe_bot getEntityNumber());
		wait 0.05;
	}
}

on_connect()
{
	for (;;)
	{
		level waittill("connected", player);
		player thread run();
	}
}

run()
{
	self endon("disconnect");
	self.probe_points = 0;
	self plulocity_send("hello", self.name);
	if (getDvar("probe_teams") == "1") self thread pick_team();
	for (;;)
	{
		text = self plulocity_receive("probe");
		if (isDefined(text)) self plulocity_send("echo", text);

		if (isDefined(self plulocity_receive("points_add"))) self.probe_points += 5;
		self answer(self plulocity_receive("ask"));
		question = self plulocity_receive("points_get");
		if (isDefined(question)) self plulocity_send(getFirst(question), self.probe_points);
		text = self plulocity_receive("points_set");
		if (isDefined(text)) self.probe_points = int(text);
		wait 0.05;
	}
}

getFirst(question)
{
	words = strTok(question, " ");
	return words[0];
}

// Sends back what was asked. On a player, or on nothing for the whole server.
answer(question)
{
	if (!isDefined(question)) return;
	to = getFirst(question);
	if (isDefined(self) && isPlayer(self)) self plulocity_send(to, getSubStr(question, to.size + 1));
	else plulocity_send(to, getSubStr(question, to.size + 1));
}

// Emulated players do not see the menu.
pick_team()
{
	self endon("disconnect");
	while (!isDefined(self.pers["team"]) || (self.pers["team"] != "allies" && self.pers["team"] != "axis"))
	{
		wait 1;
		self notify("menuresponse", game["menu_team"], "autoassign");
	}
}

// Ends this thread with a script error, and nothing else.
misuse()
{
	plulocity_send("only_one_argument");
}
