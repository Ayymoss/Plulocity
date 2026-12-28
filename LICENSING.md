# Licensing

Copyright (C) 2026 Ayymoss and Plulocity contributors

| Part | Licence |
|---|---|
| `src/Plulocity.Api`, `src/contract`, `plugins`, `tests/ApiProbe` | MIT, see the `LICENSE` file in each |
| Everything else | GNU Affero General Public License, version 3 or (at your option) any later version, see [LICENSE](LICENSE), with the permissions below |

It comes without any warranty, as the licences say.

## Additional permissions

These are given under section 7 of the GNU Affero General Public License, version 3.

**Plugins.** A "Plugin" is a work that works with Plulocity only through the interfaces of `Plulocity.Api`, and contains no code from the parts of Plulocity under the GNU Affero General Public License. You may combine Plugins with Plulocity, and convey the result, under licence terms of your choice for the Plugins. The GNU Affero General Public License still applies to Plulocity itself, changed or not. It does not extend to a Plugin because the two are combined or conveyed together.

**Games and their platforms.** You may link or combine the agents in `src/agents` with the Call of Duty games they are for, with the clients and servers that run those games, such as Plutonium, and with the plugin interfaces and libraries of those, and convey the result. The GNU Affero General Public License still applies to the agents themselves, but not to those other works. This gives you no rights to those works. They have terms of their own.

If you change a part under the GNU Affero General Public License, you may leave these permissions out of your version.

## In short

This explains the above, and does not change it.

- **You write a plugin:** choose any licence. You need not publish it, and may sell it.
- **You run Plulocity as it is:** nothing to publish.
- **You run a proxy or agent you have changed:** offer your players its source, as section 13 says. A plugin is not a change.
- **You contribute:** your work comes under the licence of the part it is in, with these permissions.

## Works of others

None of their files are in this repository. The agents call the games' servers, and restate the names, layouts and addresses that takes. Mbed TLS and Protocol Buffers are built in.

| | Licence |
|---|---|
| [CoD4x server](https://github.com/callofduty4x/CoD4x_Server) | GNU Affero General Public License, version 3 or later. It also has [conditions for hosts](https://github.com/callofduty4x/CoD4x_Server#usage-conditions-for-server-hosters) |
| [IW4x](https://github.com/iw4x/iw4x-client) | GNU General Public License, version 3 |
| [Ezz BOIII](https://github.com/Ezz-lol/boiii-free) | GNU General Public License, version 3 |
| [Mbed TLS](https://github.com/Mbed-TLS/mbedtls), in the agents | Apache License 2.0 or GNU General Public License, version 2 or later. Used under the former |
| [Protocol Buffers for .NET](https://github.com/protocolbuffers/protobuf), in the proxy | BSD, 3 clauses |
| [Plutonium plugin SDK](https://github.com/plutoniummod/plutonium-sdk) | None stated. `src/agents/common/plutonium.h` describes the same interface in our own words |
