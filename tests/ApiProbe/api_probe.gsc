// The game's half of tests/integration/test_scripts.py. For the test stack only.
init()
{
	level thread on_connect();
	early = plulocity_receive("ask_early"); // while the map still loads
	if (isDefined(early)) level thread answer_early(early);
	for (;;)
	{
		text = plulocity_receive("probe");
		if (isDefined(text)) plulocity_send("echo", text);
		question = plulocity_receive("ask");
		if (isDefined(question)) plulocity_answer("ask", question);
		question = plulocity_receive("ask_open"); // which it leaves open, unless it is told not to
		if (isDefined(question) && question == "answer") plulocity_answer("ask_open", question);
		line = plulocity_receive("probe_log");
		if (isDefined(line)) logPrint(line + "\n");
		if (isDefined(plulocity_receive("misuse"))) level thread misuse();
		if (isDefined(plulocity_receive("bot_add"))) level.probe_bot = addTestClient();
		if (isDefined(plulocity_receive("bot_kick"))) kick(level.probe_bot getEntityNumber());
		wait 0.05;
	}
}

answer_early(question)
{
	wait 1;
	plulocity_answer("ask_early", question);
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
		question = self plulocity_receive("ask");
		if (isDefined(question)) self plulocity_answer("ask", question);
		question = self plulocity_receive("ask_slow");
		if (isDefined(question)) self thread answer_late(question);
		if (isDefined(self plulocity_receive("points_get"))) self plulocity_answer("points_get", self.probe_points);
		text = self plulocity_receive("points_set");
		if (isDefined(text)) self.probe_points = int(text);
		wait 0.05;
	}
}

// For what comes too late, twice, or from somebody who was not asked.
answer_late(question)
{
	self endon("disconnect");
	wait 1;
	nobody = plulocity_answer("ask_slow", "from the server");
	first = self plulocity_answer("ask_slow", question);
	second = self plulocity_answer("ask_slow", "twice");
	self plulocity_send("slow", question + " " + nobody + " " + first + " " + second);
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
