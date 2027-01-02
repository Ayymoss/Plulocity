# Writing a plugin

A plugin is a C# file, or a .NET 11 class library that references `Plulocity.Api`. It runs inside the proxy with the proxy's full rights, so only install ones you trust.

Your plugin is yours: give it any licence, and publish it or not. That holds as long as it only uses `Plulocity.Api`. See [Licensing](../LICENSING.md).

```csharp
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Api.Plugins;

namespace Welcome;

public sealed class WelcomePlugin : Plugin
{
    public sealed record Config(string Text);

    public override string Name => "Welcome";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        var config = context.LoadConfig(new Config("Type /server list to look around"));
        var network = context.Network;

        network.Subscribe<PlayerMoved>(moved => context.Logger.LogInformation("{Player} went to {Server}", moved.Player.Name, moved.To.Name));

        network.AddCommand("hello", "say hello", async (call, ct) => await call.ReplyAsync(config.Text, ct));

        network.Listing.Map = "Lobby";
        return ValueTask.CompletedTask;
    }
}
```

Put it in `plugins`, next to `proxy.json`, in any of these ways:

| | |
|---|---|
| `plugins/Welcome.cs` | One file |
| `plugins/Welcome/*.cs` | Several files, and any `.dll` they use. Folders inside are not looked at |
| `plugins/Welcome/Welcome.dll` | A built library. The folder and the DLL share a name |

Then **turn it on with a settings file** of the same name: `networks/<name>/plugins/Welcome.json` for one network, or `shared/plugins/Welcome.json` for all of them. An empty `{}` will do.

- Whatever the file leaves out is as in the defaults your plugin gives `LoadConfig`. The log points out settings your plugin does not have. The name `enabled` is taken: `"enabled": false` turns a plugin off.
- Each network runs its own copy, which knows only that network. Nothing is shared between them, not even `static` fields.
- If it is only for some games, say which: `public override IReadOnlyCollection<string> Games => ["t6zm"];`. Networks of other games then go without it.
- **Say what it is** by overriding `Version`, `Description`, `Authors` and `Website`, if you like. `/version Welcome` shows them in the game.
- A plugin has one public class that derives from `Plugin`, and its `Name` is that of the file or folder.

## Plugins in source

The proxy compiles `.cs` files, which takes a second or two. If there are mistakes in them the log says where, and the network goes on without that plugin.

**Change one while the proxy runs, and the new version takes over** within about a second. The same goes for its settings, and for adding or removing it. Players notice nothing.

- If the new version does not compile or start, the one before goes on, with what it had saved.
- The old one stops first: its `StopAsync` runs, then its subscriptions, commands and permission sources end by themselves. Timers and connections of your own are up to you. Use the `stopping` token for those.
- The new one starts afresh, with players already on: go through `Network.Players` instead of waiting for `PlayerJoined`. Keep what must not be lost with [`SaveState`](#files).
- A built plugin is not watched. For that, restart the network: `docker compose exec proxy control <network> restart`.

And:

- The usual `using` lines are there, as in a new class library: `System`, `System.Linq` and so on.
- `#:` lines at the top, as for `dotnet run`, are for your editor. The proxy downloads nothing: put a package's `.dll` in the folder.
- .NET's code generators run, such as those for `[GeneratedRegex]`, `[LoggerMessage]` and `JsonSerializerContext`. Those of packages do not. Build a `.dll` for them.

## What you can do

| | |
|---|---|
| `Network.Servers`, `Network.Players` | See every server and player |
| `player.MoveToAsync(server, options)` | Move someone. If it fails they stay put, and `NotMoved` has a `Kind` for the plugin and a `Reason` to show. A server that is just starting a map is tried again for up to 10 seconds, and `options.WhenWaiting` is called then. With another mod there they may have to [join again](#moves-that-take-a-new-login) |
| `Network.MoveGroupAsync(players, server)` | Move several people together, or nobody |
| `server.Bots` | How many bots it has. They take slots but are not players |
| `server.Round` | The round of a zombies game, and `RoundStarted` when the next one begins |
| `server.FreeSlots`, `server.Reserve(slots, time)` | See how much room there is, and keep some for up to an hour |
| `player.SendMessageAsync(text)`, `player.DisconnectAsync(reason)` | Talk to or remove someone. Whoever is still loading sees it as soon as they are in |
| `player.SetMutedAsync(true)`, `server.CanMute` | Have nobody see what they write, on any server, until they leave or you take it back: [see below](#muting) |
| `Network.AddServerAsync(name, game, agent, permanent)`, `Network.RemoveServerAsync(server, permanent)` | Add and remove servers while the network runs, for good or not: [see below](#adding-and-removing-servers). Removing moves the players first |
| `server.IsOpen` | Set to false to stop new players going there, such as before an update |
| `player.AskScriptsAsync(channel, text, patience)`, `player.SendToScriptsAsync(channel, text)` | [Talk to game scripts](#talking-to-game-scripts). `server` has the same |
| `server.RunCommandAsync(command)`, `server.GetDvarAsync(name)`, `server.SetDvarAsync(name, value)` | Use [the server's console](#the-servers-console) |
| `server.Address`, `server.AgentAddress`, `server.Mod`, `server.IsWithoutAgent` | Know more about a server |
| `Network.AddCommand(name, description, usage, handler, permission)` | Add a command on every server, for the chat (`/hello`) and the console. `/help` lists those a player may use, and `/help hello` shows its usage, which you can leave out. If two plugins have one of the same name, the first has it, and `/welcome:hello` always works |
| `Network.AddScript(name, source)` | Have [a game script of yours](#scripts-of-your-own) run on every server |
| `Network.AddServerChooser(choose)` | Have a say in where someone new starts: [see below](#events) |
| `player.HasPermission(name)`, `Network.AddPermissionSource(...)` | Ask what a player may do, or help decide it |
| `Network.AddFunction(name, handler)`, `Network.CallAsync(name, sent)` | [Work with other plugins](#working-with-other-plugins-and-admin-tools), and admin tools |
| `Network.Listing.Map`, `.Mode`, `.Round`, `.Description` | Set the text of the server list entry. [Not every game shows it](networks.md#a-map-and-mode-of-your-own). Counts are always real |
| `Network.Subscribe<T>(handler, order)` | React to [events](#events) |

### Moves that take a new login

In some games players have to leave and [join again](networks.md#custom-maps-and-mods) if the server has another mod, or other files in Call of Duty 2 with `sv_pure 1`. `Moved.HasToJoinAgain` is true then. Instead of `PlayerMoved`, you get `PlayerLeft` with `JoiningAgain`, and then `PlayerJoined` with a new `IPlayer` that has the same id.

## Events

| Something waits for the answer | |
|---|---|
| `LoggingIn` | Set `RefusedBecause` to turn someone away before any server hears of them, which is the place for bans and whitelists. Only in Plutonium's games |
| `PlayerMoving` | Set `RefusedBecause` to refuse a move |
| `ChoosingRescue` | Set `To` to say where someone goes whose server has died |

| Nothing waits | |
|---|---|
| `PlayerJoined`, `PlayerRestored`, `PlayerLeft`, `PlayerRenamed` | Who is on. `PlayerRestored` is for those who were on already when the proxy started. `PlayerLeft` says why: `Quit`, `LostConnection`, `Kicked`, or `JoiningAgain` for who is expected back |
| `PlayerMoved` | Someone is on another server |
| `PlayerChat` | What was said, after the game has shown it. If `WasMuted`, it was not shown, so do not pass it on either |
| `MatchStarted`, `MatchEnded`, `RoundStarted` | How a server's game goes |
| `ServerAdded`, `ServerRemoved`, `ServerDown`, `ServerUp` | Which servers there are |
| `ScriptMessage` | What a [game script](#talking-to-game-scripts) said |
| `GameLogged` | A line of a server's log: [see below](#the-servers-console) |

- **A handler is `e => ...`, or `async (e, ct) => ...` if it waits for something.** To wait for an event just once, there is `await network.WaitForAsync<MatchStarted>(...)`: [an example](#the-servers-console).
- **Handlers run one after the other, and each has 5 seconds.** Then its token is cancelled, and the others go on. If one fails or takes too long at `LoggingIn` or `PlayerMoving`, the answer is no, as it may be the one that would have refused.
- What happens to one player comes in order, and so does what happens on one server.
- **Which plugin comes first** goes by the plugins' names, unless you say: `Subscribe<T>(handler, HandlerOrder.Late)`. `First`, `Early`, `Normal`, `Late` and `Last` are there. The last one to change an event has its way.
- For whatever takes longer, start it on its own: `_ = DoItAsync()`.
- Do not give a command the name of one that the game has itself, such as `kill`. It hides that one on every server until the server starts anew, even once you dispose yours.
- Commands, choosers, permission sources and subscriptions end with the plugin. To end one sooner, dispose what you got when you added it.

**Where someone new starts** is asked before they have logged in, so all there is to go by is their address. The first plugin's answer counts, so here `Early` is for the one that knows best. The bundled `QuickJoin` is `Late`:

```csharp
network.AddServerChooser(newcomer => network.FindServer("lobby"));
network.AddServerChooser(async (newcomer, ct) => network.FindServer(await RegionOfAsync(newcomer.Address, ct)), HandlerOrder.Early);
```

- All choosers together have one second. After that, whoever is new starts on the default server.
- Anyone can have them asked, also somebody who only looks at the server list. So remember answers that cost something. Each chooser is only asked 32 times at once.

`MatchEnded` comes when the final scoreboard appears, some seconds before the next map. It is the best time to move people, because they are about to see a loading screen anyway:

```csharp
network.Subscribe<MatchEnded>(ended =>
{
    foreach (var player in PlayersToMove(ended.Server)) _ = player.MoveToAsync(target);
});
```

## Adding and removing servers

```csharp
var extra = await network.AddServerAsync("extra", game, agent);                     // for tonight
var hub2 = await network.AddServerAsync("hub2", game, agent, permanent: true);      // from now on
await network.RemoveServerAsync(extra);
```

| | Not permanent, as when you say nothing | `permanent: true` |
|---|---|---|
| **Add** | The network remembers it by itself, not in `network.json`, until it is removed | Written to `network.json`, as if the owner had |
| **Remove** | One from `network.json` is back when the network restarts. Any other stays gone | Also taken out of `network.json`, and of `rescue` there |

- **Either way, players stay on when the proxy restarts.** So a server that comes and goes has to be removed by whoever added it. Until then it is there, up or not.
- A permanent change writes `network.json` anew: every setting stays, but not its layout or comments. If it cannot be made, you get an `InvalidOperationException` that says why, and nothing changes.
- The default server cannot be removed.
- This does not start or stop the servers themselves, and they need the agent like any other. [IW4MAdmin](iw4madmin.md) follows by itself.

## Permissions

The proxy only asks plugins, and has no list of its own. `player.IsConfirmed` tells whether their id is certain: in offline mode and in [some games](networks.md#who-players-are) it is only what their game says. The bundled `Permissions` plugin reads a list from its settings, by id:

```json
{
  "groups": { "everyone": ["party.*"], "moderator": ["kick"], "admin": ["*"] },
  "players": { "123456": ["admin"] }
}
```

Groups by id only count for players whose id is certain. `"alsoUnconfirmed": true` has them count for everyone, such as in a LAN.

To use something else, such as IW4MAdmin's levels, write a plugin that calls `AddPermissionSource` and turn this one off. Without an answer from any plugin, the answer is no.

## Hubs

A hub is a server like any other, and the proxy does not know the word:

1. `AddServerChooser` sends new players to it.
2. A script on its map lets them choose, and says so with `plulocity_send`.
3. The plugin gets `ScriptMessage` and calls `MoveToAsync` or `MoveGroupAsync`.
4. `MatchEnded` or a command brings them back.

What a hub leads to is in the same network, and shares its listing and plugins.

## Parties and matchmaking

```csharp
using var places = server.Reserve(party.Count, TimeSpan.FromMinutes(1));
if (places is null) return; // not enough room

// ... ask the players, wait for a map to load, and so on ...

switch (await network.MoveGroupAsync(party, places))
{
    case Moved: break;
    case NotMoved no: logger.LogInformation("nobody went: {Reason}", no.Reason); break;
    case PartlyMoved partly: /* partly.NotMoved says who and why */ break;
}
```

- Without a reservation, `MoveGroupAsync(party, server)` checks for room itself.
- It waits up to 10 seconds for members who are loading, and moves nobody if one is still not ready.
- `PartlyMoved` is rare: someone's connection or the server failed after the first ones had gone.
- Reserved slots are closed to everyone else, including new players. Only players rescued from a server that died may take them.
- What a party is, and who leads it, is up to the plugin.

## Working with other plugins, and admin tools

Plugins cannot use each other's types, as each is loaded for itself. They offer functions instead, by name, and send bytes such as JSON:

```csharp
network.AddFunction("points.top", (sent, ct) => ValueTask.FromResult(JsonSerializer.SerializeToUtf8Bytes(points.Top(10))));   // in one plugin

var answer = await network.CallAsync("points.top", default, ct);                                                              // in another
if (answer is null) return; // that plugin is not in use here
```

- Plugins start in the order of their names, so call others when you need them, and not in `StartAsync`.
- If the other plugin fails, you get an `InvalidOperationException` with what it said. If you cancel, you no longer wait, but the other may go on.

**For admin tools as well**, add `forTools: true`. IW4MAdmin, or a tool of your own, is connected to the network at its [`tools` address](networks.md#iw4madmin). It sends the command `x.points.top` as [the link](iw4madmin.md#for-other-tools) describes, without naming a server. Only tools that may run commands can.

## The server's console

```csharp
switch (await server.RunCommandAsync("map mp_makin"))
{
    case CommandRan ran: break;               // ran.Output, if you asked for it with wantsOutput: true
    case CommandNotRun no: break;             // no.Reason. You can try it again
    case CommandUnknown unknown: break;       // the server did not say in time. It may have run, so do not repeat it
}
await server.SetDvarAsync("scr_dm_timelimit", "10");
var limit = await server.GetDvarAsync("scr_dm_timelimit");   // null if there is none, or no answer
```

- That a command ran does not mean that it did what you wanted. After a map change, wait for the match. `ran.IsBrokenOff` is usual for one:

  ```csharp
  var started = network.WaitForAsync<MatchStarted>(m => m.Server == server, TimeSpan.FromMinutes(1), ct); // before the command, so as not to miss it
  if (await server.RunCommandAsync("map mp_makin", cancellationToken: ct) is CommandNotRun || await started is null) return;
  ```
- How a map is named depends on the game, and some never come back from one that they do not have.
- Commands from plugins run one at a time on each server, and the proxy's log has them with the plugin's name. Of what is `set` it only has the name, and of what looks like a password or key, only the first word.
- Call of Duty, United Offensive and Call of Duty 4 do not tell a setting that they do not have from an empty one, so `GetDvarAsync` returns an empty text for both there.
- Never put in what a player wrote: a semicolon in it begins another command.

`GameLogged` brings you each line that a server writes to its log, such as kills. Subscribe to just that, as `Subscribe<NetworkEvent>` leaves it out. The lines have names, ids and all that was said in them, so do not make them public.

## Files

| | |
|---|---|
| `context.SaveState(state)`, `context.LoadState<T>()` | One JSON file, written as a whole |
| `context.DataDirectory` | A folder for everything else, such as a database. Each network has its own |
| `context.Directory` | Where the plugin itself is, for files that come with it. The same for all networks |

If you change what is saved in a new version, the old file has to fit still, or `LoadState` throws an `InvalidDataException`. If you let it through, the file stays as it is, and the version before goes on.

- **Something new** needs a default value: `record State(List<string> Banned, int Warnings = 0)`.
- **Something you rename or take out** is still in the file. Keep it, or read the old form with a type of its own and save the new one.
- If a plugin saves although the file does not fit, a copy of the file is kept beside it, and the log says where.
- `StopAsync` is the last chance to save. After that, `SaveState` throws an `InvalidOperationException`.

## Muting

```csharp
if (await player.SetMutedAsync(true) is MuteNotSet no) logger.LogWarning("{Player}: {Reason}", player.Name, no.Reason);

network.Subscribe<PlayerJoined>(async (joined, ct) =>       // to have it last for longer than they stay
{
    if (IsMuted(joined.Player.Id)) await joined.Player.SetMutedAsync(true, ct);
});
```

- **It goes with them** to other servers, and stays when the proxy restarts. It ends when they leave, also if that is only to [join again](#moves-that-take-a-new-login).
- The server's log keeps what they write, so IW4MAdmin still gets it, and their commands work. Voice is not muted.
- `MuteNotSet` with `Later` needs nothing more: their server is told again until it does it.
- `server.CanMute` is false while a server is down, or if an update of the game has changed what the agent needs for it. Everyone sees what they write there, although `player.IsMuted` stays true.

## Talking to game scripts

The agent adds three script functions. Call them on a player, or on nothing for the whole server:

```c
[player] plulocity_send(channel, text)      // 1, or 0 if it could not be sent
[player] plulocity_receive(channel)         // the next text, or undefined
[player] plulocity_answer(channel, text)    // 1, or 0 if nobody waits for that any more
```

A script on each server, in Plutainer's `scripts` folder (`scripts/mp` for Black Ops and Black Ops II multiplayer. For zombies, see [Zombies and co-op](co-op.md#for-scripts-and-admin-tools)):

```c
run() // threaded on each player
{
    self endon("disconnect");
    for (;;)
    {
        if (isDefined(self plulocity_receive("points_get"))) self plulocity_answer("points_get", self.points);
        text = self plulocity_receive("points_set");
        if (isDefined(text)) self.points = int(text);
        wait 0.05;
    }
}
```

The plugin's side:

```csharp
var points = await player.AskScriptsAsync("points_get", "", TimeSpan.FromSeconds(2), ct);   // null if there is no answer in time
await player.SendToScriptsAsync("points_set", "10", ct);
network.Subscribe<ScriptMessage>(message => { /* message.Player, .Channel, .Text: what a script sends by itself */ });
```

- `server.AskScriptsAsync` and `server.SendToScriptsAsync` do the same for the whole server.
- **Answer each question**, if only with an empty text, and best before the script waits for something else. The next one on that channel, for that player, is held back until then, or until 10 seconds after nobody waits for the last one any more. An answer that comes even later counts for the next question.
- Messages wait until a script asks, so you can send to a player who is still loading. Up to 64 wait per channel.
- To carry something between servers, ask for it on `PlayerMoving` and set it on `PlayerMoved`. `tests/ApiProbe` does this.
- Text is one line of at most 1000 characters. JSON is fine.
- Only one script should read a channel. Give each plugin its own channel names.
- A script that uses these functions does not load on a server without the agent.

### Scripts of your own

A plugin can bring its game script along, so that nobody has to copy it to the servers:

```csharp
network.AddScript("points", """
    init()
    {
        level thread onPlayerConnect();
    }
    ...
    """);
```

- **It runs with each map from the next one on**, as a file that the game loads by itself, and calls its `init()`. If nobody is on a server, its map starts again at once.
- **It is taken out** when the plugin is turned off, and replaced when the plugin changes.
- **Scripts that keep a server from running** are taken out again, and the log says so.
- Which functions there are depends on the game. Ask `Network.Game`, and give each its own.
- **Call of Duty, United Offensive, Call of Duty 2 and CoD4x** have no folder of scripts that always run. There, the agent loads the script along with each map and calls its `init()`, so no mod is needed.
- Black Ops III only takes compiled scripts. There, `AddScript` throws a `NotSupportedException`.

## Good to know

- Games only have the characters of Western European languages. In messages, other letters lose their accents or become `?`. Texts for scripts are refused with them, so send JSON, which escapes them.
- Command arguments are written by players. Do not trust them. `call.Text` has them as they were typed, such as for a message.
- `player.Address` is personal data.
- `player.Id` is text, because games number their players differently. Do not assume it is a number.
- Moving a player does not carry over score, weapons or money by itself. A plugin can, with a script on each server.

The [bundled plugins](networks.md#plugins) are in `plugins` in this repository. `ServerCommand`, `QuickJoin` and `Permissions` are short ones to begin with, `Duel` works together with others. All are complete examples, built with nothing but this API.
