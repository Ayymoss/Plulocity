// Test only: keeps three bots that do nothing, as games throw those out after a while. For test_bots.py, which says where this goes.
init() { level thread add_bots(); }

add_bots()
{
	wait 5;
	for (;;)
	{
		players = getEntArray("player", "classname");
		if (players.size < 3) addTestClient();
		wait 0.5;
	}
}
