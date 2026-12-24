// The game's half of tests/integration/test_scripts.py. For the test stack only.
init()
{
	level thread on_connect();
	for (;;)
	{
		text = plulocity_receive("probe");
		if (isDefined(text)) plulocity_send("echo", text);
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
	for (;;)
	{
		text = self plulocity_receive("probe");
		if (isDefined(text)) self plulocity_send("echo", text);

		if (isDefined(self plulocity_receive("points_add"))) self.probe_points += 5;
		if (isDefined(self plulocity_receive("points_get"))) self plulocity_send("points", self.probe_points);
		text = self plulocity_receive("points_set");
		if (isDefined(text)) self.probe_points = int(text);
		wait 0.05;
	}
}

// Ends this thread with a script error, and nothing else.
misuse()
{
	plulocity_send("only_one_argument");
}
