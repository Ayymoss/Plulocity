using Plulocity.Core.Games;

namespace Plulocity.Games.T5;

/// <summary>Black Ops zombies, on Plutonium. Its agent is in <c>src/agents/t5sp</c>.</summary>
public sealed class T5Zombies : T5Game
{
    public override string Id => "t5sp";
    public override string Name => "Black Ops zombies";

    // More than the 4 one server can have, as for World at War. The server browser has shown 8.
    public override int ListedSlots => 16;

    // Only multiplayer servers open a session with the online service for clients to greet.
    public override IEnvelope? NewEnvelope() => null;
    public override IEnvelope? RestoreEnvelope(ReadOnlySpan<byte> state) => null;

    public override IAdminProtocol Admin { get; } = new T5Admin("Plutonium T5 Co-Op (Plulocity)", "PT5SP");
}
