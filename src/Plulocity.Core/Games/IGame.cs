namespace Plulocity.Core.Games;

/// <summary>
/// One game the proxy can carry. This is everything about it that the rest of the proxy
/// depends on, and the only place where games differ: the other half of supporting a game is
/// an agent inside its servers, which speaks the same language for every game.
/// </summary>
/// <remarks>Shared by all players and called from several threads, so keep no state in it.</remarks>
public interface IGame
{
    /// <summary>What the host writes in the configuration, such as <c>t4mp</c>.</summary>
    string Id { get; }

    /// <summary>For people, such as "World at War multiplayer".</summary>
    string Name { get; }

    /// <summary>The most slots its server list takes for one entry.</summary>
    int ListedSlots { get; }

    /// <summary>How to get a network onto its server list, if the proxy can do that. Null if not.</summary>
    IAnnouncement? Announcement => null;

    /// <summary>What a network of this game needs a listed server for.</summary>
    ListedServerUse ListedServer => Announcement is null ? ListedServerUse.Reports : ListedServerUse.None;

    /// <summary>
    /// True for a question from clients that the proxy answers itself, or ignores if the answer is empty, because a
    /// server's own answer would not do for a network. Must not be much longer than the question, whose sender may be forged.
    /// </summary>
    bool TryAnswer(ReadOnlySpan<byte> packet, out ReadOnlyMemory<byte> answer)
    {
        answer = default;
        return false;
    }

    /// <summary>What a packet from a client is. Must refuse whatever a server could read differently.</summary>
    ClientPacket ReadClient(ReadOnlySpan<byte> packet);

    /// <summary>What a packet from a server is.</summary>
    ServerPacket ReadServer(ReadOnlySpan<byte> packet);

    /// <summary>Starts following one client's traffic, to be able to rescue them.</summary>
    IProgress FollowProgress();

    /// <summary>Has a client load the map of the server they were just moved to, as if their own had changed maps.</summary>
    /// <param name="level">What that server's agent answered when it took them in.</param>
    byte[] ChangeMap(string level);

    /// <summary>Tells a client that the server no longer knows them.</summary>
    byte[] Disconnect();

    /// <summary>A new client's connection to the listed server, or null if this game's clients need none.</summary>
    IEnvelope? NewEnvelope() => null;

    /// <summary>One from before the proxy restarted. Null if the state makes no sense.</summary>
    IEnvelope? RestoreEnvelope(ReadOnlySpan<byte> state) => null;

    /// <summary>Server queries, as in server browsers.</summary>
    IStatusProtocol Status { get; }

    /// <summary>How admin tools expect this game's servers to talk.</summary>
    IAdminProtocol Admin { get; }
}

/// <summary>What the server is for that carries a network's entry in the server list.</summary>
public enum ListedServerUse
{
    /// <summary>Nothing, or nothing the proxy has a part in.</summary>
    None,

    /// <summary>It reports the network in place of itself. A network can do without, and is then not listed.</summary>
    Reports,

    /// <summary>The same, and clients also greet it before they play, so there has to be one: see <see cref="IGame.NewEnvelope"/>.</summary>
    Greets,
}

/// <summary>What a client's packet is for.</summary>
public enum ClientPacketKind
{
    /// <summary>Malformed, or made to look like something it is not. Never passed on.</summary>
    Refused,

    /// <summary>A question or a step of logging in, which belongs to no player yet.</summary>
    Query,

    /// <summary>The first step of logging in.</summary>
    LoginStart,

    /// <summary>A command for the server's administrator.</summary>
    RemoteControl,

    /// <summary>Something else a player sends besides playing. Has their connection id.</summary>
    PlayerData,

    /// <summary>Playing. Has their connection id.</summary>
    Play,
}

/// <param name="Kind">What it is for.</param>
/// <param name="ConnectionId">Whose it claims to be: the number their server knows them by.</param>
/// <param name="Command">Its name for the log, if it has one.</param>
public readonly record struct ClientPacket(ClientPacketKind Kind, long? ConnectionId = null, string? Command = null);

/// <summary>What a server's packet is for.</summary>
public enum ServerPacketKind
{
    /// <summary>Anything the proxy only passes on.</summary>
    Other,

    /// <summary>The server let the client in.</summary>
    LoginAccepted,

    /// <summary>The client is to load a map.</summary>
    MapChange,

    /// <summary>Playing.</summary>
    Play,
}

/// <param name="Kind">What it is for.</param>
/// <param name="Command">Its name for the log, if it has one.</param>
public readonly record struct ServerPacket(ServerPacketKind Kind, string? Command = null);

/// <summary>
/// Remembers how far a client and server had got. When a server dies, the copy of a player it
/// leaves behind is a few seconds old, and their next server has to continue from here.
/// </summary>
/// <remarks>Client and server packets come from different threads.</remarks>
public interface IProgress
{
    /// <summary>Takes a <see cref="ClientPacketKind.Play"/> packet that was passed on.</summary>
    void FromClient(ReadOnlySpan<byte> packet);

    /// <summary>Takes a <see cref="ServerPacketKind.Play"/> packet that was passed on.</summary>
    void FromServer(ReadOnlySpan<byte> packet);

    /// <summary>In the form the game's agent takes. No spaces.</summary>
    string Describe();
}
