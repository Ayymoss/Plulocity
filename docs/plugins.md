# Writing a plugin

A plugin is a .NET 11 class library that references `Plulocity.Api`. It runs inside the proxy with the proxy's full rights, so only install ones you trust.

```csharp
using Microsoft.Extensions.Logging;
using Plulocity.Api;

namespace Welcome;

public sealed class WelcomePlugin : Plugin
{
    public sealed record Config(string Text);

    public override string Name => "Welcome";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        var config = context.LoadConfig(new Config("Type /server list to look around"));
        var proxy = context.Proxy;

        proxy.Subscribe<PlayerMoved>((moved, ct) =>
        {
            context.Logger.LogInformation("{Player} went to {Server}", moved.Player.Name, moved.To.Name);
            return ValueTask.CompletedTask;
        });

        proxy.RegisterCommand("hello", "say hello", async (call, ct) => await call.ReplyAsync(config.Text, ct));

        proxy.Listing.Map = "Lobby";
        return ValueTask.CompletedTask;
    }
}
```

Install it as `plugins/Welcome/Welcome.dll` next to the proxy: the folder and the DLL share a name. Settings go in `plugins/Welcome.json` next to `proxy.json`, and are written with the defaults on first start. Plugins are loaded when the proxy starts.

## What you can do

| | |
|---|---|
| `Proxy.Servers`, `Proxy.Players` | See every server and player |
| `player.MoveToAsync(server)` | Move someone. If it fails they stay put, and you get the reason |
| `player.SendMessageAsync(text)`, `player.DisconnectAsync(reason)` | Talk to or remove someone |
| `Proxy.RegisterCommand(name, description, handler)` | Add a console command on every server. `/commands` lists them |
| `Proxy.Listing.Map`, `.Mode` | Set the text of the server list entry. Counts are always real |
| `Proxy.Subscribe<T>(handler)` | React to `ChoosingServer`, `PlayerJoined`, `PlayerMoving`, `PlayerMoved`, `PlayerLeft`, `ServerDown`, `ServerUp` |

`ChoosingServer` decides where someone new goes. `PlayerMoving` can refuse a move.

## Good to know

- The proxy waits for event handlers, up to 5 seconds each. Do not await slow work in them, least of all in `ChoosingServer`, which holds up all traffic.
- Command arguments are written by players. Do not trust them.
- `player.Address` is personal data.
- Moving a player does not carry over score, weapons or money yet.

`plugins/ServerCommand` and `plugins/QuickJoin` in this repository are complete examples, built with nothing but this API.
