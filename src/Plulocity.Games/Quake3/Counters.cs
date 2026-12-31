namespace Plulocity.Games.Quake3;

/// <summary>
/// The three numbers in every packet of a client that plays: its own, that of the last message it has got, and that of the last
/// server command. They only go up, and only those two know them. So whoever goes on with them elsewhere has been there before.
/// </summary>
/// <remarks>Client and server packets come from different threads.</remarks>
internal sealed class Counters
{
    // Someone whose line was cut goes on counting meanwhile, at most once for each picture. A server gives up on somebody
    // who does not confirm its commands long before there are this many.
    private const int PacketsAtOnce = 250, PacketsPerSecond = 250, Commands = 1024;

    private uint _packet, _message, _command, _sent;
    private int _seen, _odd;

    /// <summary>
    /// Whether this client counts as expected so far. If a game does something else after all, nobody is to be shut out for it.
    /// A few may be odd, as packets can overtake each other.
    /// </summary>
    public bool AreSteady => Volatile.Read(ref _seen) is var seen && (seen < 50 || Volatile.Read(ref _odd) * 50L <= seen);

    public void FromClient(uint packet, uint message, uint command)
    {
        // Not before the server has been heard: somebody who goes on elsewhere is let through after a second, and has numbers of messages
        // that came the old way.
        if (Volatile.Read(ref _sent) != 0)
        {
            if (_seen > 0 && !GoOn(packet, message, command, TimeSpan.FromSeconds(60))) Volatile.Write(ref _odd, _odd + 1);
            Volatile.Write(ref _seen, _seen + 1);
        }
        Volatile.Write(ref _packet, packet);
        Volatile.Write(ref _message, message);
        Volatile.Write(ref _command, command);
    }

    /// <summary>Not what is sent once more.</summary>
    public void FromServer(uint message)
    {
        if ((int)(message - Volatile.Read(ref _sent)) > 0) Volatile.Write(ref _sent, message);
    }

    /// <param name="packet">The client's own number.</param>
    /// <param name="message">The last message it has got.</param>
    /// <param name="command">The last command it has got.</param>
    /// <param name="silence">For how long nothing has come from it.</param>
    public bool GoOn(uint packet, uint message, uint command, TimeSpan silence) =>
        packet - Volatile.Read(ref _packet) is > 0 and var more && more <= PacketsAtOnce + PacketsPerSecond * silence.TotalSeconds
        && (int)(message - Volatile.Read(ref _message)) >= 0 && (int)(Volatile.Read(ref _sent) - message) >= 0
        && command - Volatile.Read(ref _command) <= Commands;
}
