Plulocity agents
================

Plulocity is a proxy that connects several Call of Duty servers, so that players move between them without
reconnecting. Each server behind it needs the agent of its game, which is the file here in the folder of that name.

  Source   https://github.com/Ayymoss/Plulocity, in src/agents
  Licence  AGPL 3.0 or later, see LICENSE

IW4x's is called powrprof.dll. That is the name of a Windows library which the game loads, and how the agent gets in,
as IW4x has no plugins. It passes on the one thing the game wants from the real one.

The proxy has all of these too, and gives them to servers run with Plutainer. Only others need the files.

An agent does nothing unless PLULOCITY_SECRET and PLULOCITY_AGENT_PORT are set in the server's environment.

To check that a file was made from the source, build it yourself and compare it with SHA256SUMS:

  docker build --target agents --output out --build-arg AGENT_VERSION=<what the file VERSION says> .
