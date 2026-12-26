using Plulocity.Core.Games;
using Plulocity.Games.Plutonium;

namespace Plulocity.Games.T5;

/// <summary>Black Ops zombies, on Plutonium. Its agent is in <c>src/agents/t5sp</c>.</summary>
public sealed class T5Zombies : T5Game
{
    public override string Id => "t5sp";
    public override string Name => "Black Ops zombies";

    // Far more than one server can have, but Plutonium lists a whole network at up to this many.
    public override int ListedSlots => 64;
    public override bool ClientsGreet => false;
    public override IRegistration NewRegistration() => new PlutoniumRegistration(_ => @"\rounds\1\aimassist\1");

    // Only multiplayer servers open a session with the online service for clients to greet.
    public override IEnvelope? NewEnvelope() => null;
    public override IEnvelope? RestoreEnvelope(ReadOnlySpan<byte> state) => null;

    public override IAdminProtocol Admin { get; } = new T5Admin("Plutonium T5 Co-Op (Plulocity)", "PT5SP");
}
