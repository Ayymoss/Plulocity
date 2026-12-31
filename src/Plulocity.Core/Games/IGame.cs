using System.Text.RegularExpressions;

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

    /// <summary>Whether players' ids are certain, in games without <see cref="Logins"/>.</summary>
    IdsAre Ids => IdsAre.Checked;

    /// <summary>True if its servers believe whoever comes from 127.0.0.1 who they are, so that the proxy may not come from there.</summary>
    bool TrustsLoopback => false;

    /// <summary>The same, for a list that asks for a key. A new one for each network. Null if there is none.</summary>
    IRegistration? NewRegistration() => null;

    /// <summary>How to find out who someone is, if the game has a service that says so and the proxy can ask it. Null if servers do that themselves.</summary>
    ILogins? Logins => null;

    /// <summary>
    /// Whether players' games first greet a server that is logged in to the game's online service, and wrap what they send
    /// as they agreed: see <see cref="NewEnvelope"/>. The default server is that one then. It has the key and puts the
    /// network into the list, and people play on it as on any other.
    /// </summary>
    bool ClientsGreet => false;

    /// <summary>
    /// Whether a client that is moved to a map it does not have can get it: it leaves, asks what map is on, downloads that,
    /// and joins again. The proxy then answers with the map of the server they were moved to.
    /// </summary>
    bool ClientsFetchMaps => false;

    /// <summary>
    /// Whether a client that is moved to a mod it does not have gets it from the server: it leaves, asks the server for its
    /// files, downloads them and logs in again, without asking what map is on. The proxy then takes it to the same server.
    /// </summary>
    bool ClientsFetchMods => false;

    /// <summary>
    /// The paths of the files that clients get from the server they join, by HTTP at the same port number. The proxy passes on
    /// requests for these and no others. Null if they get none that way.
    /// </summary>
    Regex? Downloads => null;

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

    /// <summary>
    /// What to pass on instead of the first step of logging in, for games whose servers have to know then where a player
    /// really connects from. Only the server's agent knows to look for it.
    /// </summary>
    /// <param name="login">A <see cref="ClientPacketKind.LoginStart"/> packet.</param>
    /// <param name="from">Where the player is.</param>
    ReadOnlyMemory<byte> Introduce(ReadOnlyMemory<byte> login, System.Net.IPEndPoint from) => login;

    /// <summary>For what one client sends to log in.</summary>
    ILoginReader NewLoginReader();

    /// <summary>What a packet from a server is.</summary>
    ServerPacket ReadServer(ReadOnlySpan<byte> packet);

    /// <summary>Starts following one client's traffic, to be able to rescue them.</summary>
    IProgress FollowProgress();

    /// <summary>Has a client load the map of the server they were just moved to, as if their own had changed maps.</summary>
    /// <param name="level">What that server's agent answered when it took them in.</param>
    /// <param name="modFolder">The folder of that server's mod, for games that say so. Empty if it has none.</param>
    byte[] ChangeMap(string level, string modFolder);

    /// <summary>
    /// Has a client leave and join again by itself, for a server with another mod than theirs. For games whose clients load and
    /// unload a mod only when they join. They are not handed over then, as they log in as anyone does. Null for other games.
    /// </summary>
    /// <param name="level">That server's map and mode.</param>
    /// <param name="modFolder">The folder of its mod. Empty if it has none.</param>
    byte[]? Rejoin(string level, string modFolder) => null;

    /// <summary>
    /// The mod that players have to have, by the folder a server names. Empty if there is none, or if it only has scripts for
    /// the server, and players' games do not mind.
    /// </summary>
    string PlayersMod(string modFolder) => modFolder;

    /// <summary>
    /// Whether a client cannot go from one server to another while it stays connected, and only the server it is on can have it
    /// leave and join again. The proxy then asks the agent there to, with "rejoin", and sends the login that follows to the other.
    /// </summary>
    bool HasToRejoin(ServerFiles current, ServerFiles target) => false;

    /// <summary>Tells a client that the server no longer knows them.</summary>
    byte[] Disconnect();

    /// <summary>A new client's connection to the online server, or null if this game's clients need none.</summary>
    IEnvelope? NewEnvelope() => null;

    /// <summary>One from before the proxy restarted. Null if the state makes no sense.</summary>
    IEnvelope? RestoreEnvelope(ReadOnlySpan<byte> state) => null;

    /// <summary>Server queries, as in server browsers.</summary>
    IStatusProtocol Status { get; }
}

/// <summary>What a server has its players use.</summary>
/// <param name="Mod">The folder of its mod. Empty if it has none.</param>
/// <param name="Allowed">The same on servers whose players may use the same files. Empty if the agent does not say, as in most games or if it is an older one.</param>
public readonly record struct ServerFiles(string Mod, string Allowed);

/// <summary>What a client's packet is for.</summary>
public enum ClientPacketKind
{
    /// <summary>Malformed, or made to look like something it is not. Never passed on.</summary>
    Refused,

    /// <summary>A question or a step of logging in, which belongs to no player yet.</summary>
    Query,

    /// <summary>
    /// Asks for the server's map or mod in order to join it, before logging in. A game that plays never asks this. What it
    /// hears decides which mod it loads, so it has to come from the server it then logs in to.
    /// </summary>
    BeforeLogin,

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

    /// <summary>Whether <see cref="GoesOn"/> can be relied on for this client, by what it has sent so far.</summary>
    bool IsSteady { get; }

    /// <summary>
    /// Whether a <see cref="ClientPacketKind.Play"/> packet from another address can be the next one of this client, by what
    /// only that client and its server know. Null if this packet cannot tell, such as a piece of one.
    /// </summary>
    /// <param name="packet">What has come from there.</param>
    /// <param name="silence">For how long nothing has come from the first.</param>
    bool? GoesOn(ReadOnlySpan<byte> packet, TimeSpan silence);

    /// <summary>In the form the game's agent takes. No spaces.</summary>
    string Describe();
}
