# What `engine.h` defines

All in `namespace engine`, for one exact game binary. T4 passes some arguments in registers, T5 does not; that and everything else game-specific stays in `engine.h`.

| | |
|---|---|
| `game_name`, `game`, `is_supported()` | Which game, and whether this is the binary the addresses are for |
| `cs_free`, `cs_zombie`, `cs_connected`, `cs_loading`, `cs_active` | Client states, ascending |
| `client(n)`, `slot_of(c)`, `field<T>(c, offset)`, `chan(c)` | A player's structure and its connection: `qport`, `remote`, `unsent_fragments`, the sequences |
| `cl::` | Offsets the shared code reads: `state`, `name`, `ping`, `server_id`, the `reliable_`, `_acknowledge`, `gamestate_message` and `_time` ones. `userinfo` is 0 if the game has none |
| `connection_id(c)`, `connection_id(carried)` | What their packets name them by, and the adapter too |
| `max_clients()`, `running()`, `maps_played()`, `is_bot(c)`, `is_person(c)`, `player_id(c)`, `time()`, `server_id()`, `map_name()`, `gametype()`, `score(n)`, `in_intermission(n)` | The server |
| `drop_client`, `userinfo_changed`, `send_map_state`, `execute_client_message`, `print` | Engine functions |
| `carried`, `carried_magic`, `save(c, p)`, `restore(slot, p, progress)` | What moves with a player. `restore` follows the engine's own connect path from where the login has been accepted. Change the magic with the layout |
| `copied_from`, `last_text`, `command_count`, `command_size`, `counts_their_messages`, `check_rest(carried)`, `player_id(carried)` | For [copied.h](copied.h), which looks at such a copy before the game gets it, as the server it comes from may be in somebody else's hands. `check_rest` has to refuse, or mend, whatever else in it this game uses as an index, a length or a pointer. Look for those with a disassembler: some are far from the rest, such as how much of the statistics has been sent |
| `connect(slot, script_id)`, `hook_login`, `login_id` | Plutonium's games: what a login calls in the end, which `restore` calls too, and how to step in before it |
| `hook_messages`, `hook_status_addresses`, `netadr`, `address_text` | Where to step in |

Two builds of one engine, such as multiplayer and zombies, can share most of this: `t4mp/family.h` and `t5mp/family.h` have everything but the addresses, offsets and a few steps.

Then an `agent.cpp` derived from `agent_base` calls `start` and adds what the game has: `offer_console` (needs `hook_chat`, `argc`, `argv`, `dvar_text`; to mute players, `hook_chat` also uses `chat_hook.h`), `offer_log` (needs `hook_log`, `log_time`, `log_has_real_time`), `offer_scripts` (needs `script_argument`, `script_return`), `offer_quiet_quit` (takes where `quit` shuts the server down, and where that tells everyone: `EXE_SERVERQUIT` leads to both).

Some games run their server, with its scripts, on a thread of its own: see on which one `on_client_message` is called. Then the agent has to set `runs_commands_elsewhere` before `start`, so that it works there as well and only runs console commands on the main thread. From another thread, letting go of a player crashes the server now and then.

An agent can set `not_now` to say why a player cannot be handed over at the moment, if the game has reasons of its own.

## Finding things

`tools/reverse/disasm.py` finds functions by the text they mention. Start with `Going from CS_FREE to CS_CONNECTED`: the login function touches most of the player structure.

If a close relative of the binary is already done, `match.py` pairs up their functions and says where each address and offset went. It found nearly all of zombies from multiplayer; check anything few places agree on.
