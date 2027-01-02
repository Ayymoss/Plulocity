// Call of Duty 4 with the CoD4x server: where things are in its structures, and how to move a player.
// See common/engine-interface.md for what the shared code expects.
//
// CoD4x is open source (github.com/callofduty4x/CoD4x_Server), and its Linux program names all of its
// functions. So unlike for the other games there are no addresses here, only offsets, which are the
// same in the official builds 1154 (release 21.2) and 1231 (21.3).
//
// Two things differ from the games it is a relative of. The server says that a new map is coming
// with one of its numbered text commands, not a loose packet. And everything about the map, like
// statistics, goes over a second channel next to the usual one, with its own sequence numbers.
#pragma once
#include <dlfcn.h>
#include <link.h>

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <string>

#include "chat_hook.h"
#include "log_hook.h"
#include "patch.h"
#include "server.h"

namespace engine {

using ::netadr;

constexpr const char* game_name = "Call of Duty 4 (CoD4x)";

enum client_state { cs_free = 0, cs_zombie = 1, cs_connected = 2, cs_loading = 3, cs_active = 4 };

constexpr std::uint32_t client_size = 0xA53AC;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, delta_message = 0x8, netchan = 0x10;
constexpr std::uint32_t version = 0x218, transport = 0x230, received = 0x25C;  // version: also the protocol. received: a message still coming in over the second channel
constexpr std::uint32_t account = 0x284, account_end = 0x2B8, name = 0x2B8, name_end = 0x2EC;  // ids and mutes. Then name and clan
constexpr std::uint32_t settings_acknowledge = 0x36C;  // the last change to the settings that they have
constexpr std::uint32_t userinfo = 0x384;  // start of the block that moves with the player
constexpr std::uint32_t reliable_sequence = 0x20B84, reliable_acknowledge = 0x20B88, reliable_sent = 0x20B8C, message_acknowledge = 0x20B90, gamestate_message = 0x20B94;
constexpr std::uint32_t entity = 0x20FC0;  // end of that block
constexpr std::uint32_t last_packet_time = 0x2114C, last_connect_time = 0x21150, next_snapshot_time = 0x21154, ping = 0x801DC;
constexpr std::uint32_t unsent_buffer = 0x801F0, fragment_buffer = 0xA01F0;
constexpr std::uint32_t legacy_guid = 0xA09F0, script_id = 0xA0A12, server_id = 0xA0A18;
constexpr std::uint32_t mutes = 0xA3360;  // whom they do not want to hear, then the flags below
constexpr std::uint32_t send_voice = 0xA33A0, map_state_sent = 0xA33A2;
constexpr std::uint32_t stats = 0xA33A1, stats_end = 0xA53A8;  // whether they are in, flags, them, and the language
}  // namespace cl

struct netchan {
    std::int32_t outgoing_sequence;
    std::int32_t socket;
    std::int32_t dropped;
    std::int32_t incoming_sequence;
    netadr remote;
    std::int32_t qport;
    std::int32_t fragment_sequence, fragment_length;
    std::uint8_t* fragment_buffer;
    std::int32_t fragment_buffer_size;
    std::int32_t unsent_fragments, unsent_start, unsent_length;
    std::uint8_t* unsent_buffer;
    std::int32_t unsent_buffer_size;
};
static_assert(sizeof(netchan) == 0x58);

// The second channel: pieces of messages, each sent until confirmed.
struct piece { std::uint8_t data[1200]; std::int32_t length, confirmed, number, sent_at; };
struct message { std::int32_t overflowed, read_only; std::uint8_t *data, *more; std::int32_t capacity, size, more_size, position, bit, last_entity; };
struct window {
    std::int32_t next, capacity, confirmed, skip, turn, size;  // incoming: next is the first one not taken yet
    piece* pieces;
    std::int32_t packets;
    message rest;  // incoming: what is left of a piece that was taken in part
    std::uint8_t rest_data[1200];
    std::int32_t rates[8];
};
struct transport { window out, in; std::int32_t socket; netadr remote; std::int32_t time, next_confirmation, qport, ping; };
static_assert(sizeof(piece) == 0x4C0 && sizeof(message) == 0x28 && sizeof(window) == 0x518);

template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline std::uint8_t* client(int n) { return svs + 0x463810 + n * client_size; }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((c - client(0)) / static_cast<std::ptrdiff_t>(client_size)); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets.
inline std::int64_t connection_id(std::uint8_t* c) { return chan(c).qport; }
inline transport*& second_channel(std::uint8_t* c) { return field<transport*>(c, cl::transport); }
template <typename F> std::uint32_t address_of(F* function) { return reinterpret_cast<std::uint32_t>(function); }

inline int score(int n) { return Plugin_GetClientScoreboard(n).score; }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(static_cast<std::uint8_t*>(SV_GameClientNum(n)), 0x2F64) == 3; }

inline bool is_bot(std::uint8_t* c) { return chan(c).remote.type == 0; }
inline bool is_person(std::uint8_t* c) { return chan(c).remote.type == 4 || chan(c).remote.type == 5; }
// What scripts and the game's log know them by. Steam says who they are, shortly after they connect and
// always before they get the map. On servers without Steam it stays 0.
inline std::string player_id(std::uint8_t* c) {
    char buffer[40] = {};
    const char* id = SV_GetGuid(slot_of(c), buffer, sizeof buffer);
    const std::string known = id && *id ? id : "0";
    return known == "0" && field<int>(c, cl::state) < cs_active ? "-" : known;
}
// Whether that is the id that Steam has confirmed, which is the first of the account and 0 until then. The server can also know them by one
// that is made on the player's computer, or by an older kind.
inline bool is_confirmed_by_steam(std::uint8_t* c) {
    const auto confirmed = field<std::uint64_t>(c, cl::account);
    return confirmed && player_id(c) == std::to_string(confirmed);
}


inline int argc() { return SV_Cmd_Argc(); }
inline const char* argv(int n) { return n < argc() ? SV_Cmd_Argv(n) : ""; }
inline const char* dvar_text(const char* name) {  // good until the fourth call after it
    static char texts[4][1024];
    static int turn;
    char* const text = texts[turn++ & 3];
    *text = 0;
    Plugin_Cvar_VariableStringBuffer(name, text, sizeof texts[0]);
    return text;
}

// Script function arguments and results. A missing or unsuitable argument ends the calling
// script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const char* text = Plugin_Scr_GetString(n);
    return text ? text : "";
}
inline void script_return(const char* text) { Plugin_Scr_AddString(text); }
inline void script_return(int value) { Plugin_Scr_AddInt(value); }

inline int max_clients() { return Plugin_GetSlotCount(); }
inline bool running() { return Plugin_IsSvRunning() != 0; }
inline std::int32_t& time() { return field<std::int32_t>(svs, 0x463804); }
inline const char* map_name() { return dvar_text("mapname"); }
inline const char* gametype() { return dvar_text("g_gametype"); }

// The id of a map is when it started, in milliseconds and without the last byte, which counts restarts instead.
inline int server_id() { return Plugin_Cvar_VariableIntegerValue("sv_serverid"); }
inline int maps_played() { return server_id() >> 8; }

inline void drop_client(std::uint8_t* c, const char* reason) { SV_DropClient(c, reason); }
inline void userinfo_changed(std::uint8_t* c) { SV_UserinfoChanged(c); }
inline void print(std::uint8_t* c, const std::string& text) { if (!text.empty()) Plugin_ChatPrintf(slot_of(c), "%s", text.c_str()); }

// ---- Steam ----

// Every server has Steam confirm who someone is before it sends them the map, for which clients send a ticket.
// They keep sending the same one, and Steam takes each only once. This has them make a new one when asked.
// Servers without Steam do not ask, and then it does nothing.
inline void renew_ticket(std::uint8_t* c) {
    std::uint8_t data[64] = {};  // its length, which is filled in on the way, what it is, this server's Steam id, a text command
    constexpr std::int32_t steam = 8;
    constexpr char text[] = "reset";
    std::memcpy(data + 4, &steam, sizeof steam);
    std::memcpy(data + 20, text, sizeof text);
    message m{};
    m.data = data;
    m.capacity = sizeof data;
    m.size = 20 + sizeof text;
    SV_SendReliableServerCommand(c, &m);
}

// ---- the map ----

// What someone arriving has been told to load, and the number of the command that said so.
struct told { int map, command, at, settings, end; };  // the last: where the map ends in the second channel
inline told arrivals_told[64];

inline void tell_to_load(std::uint8_t* c) {
    SV_SendServerCommandNoLoss(c, "%c \"%s\" \"%s\"", 'l', map_name(), gametype());
    field<std::uint8_t>(c, cl::map_state_sent) = 0;
    arrivals_told[slot_of(c)] = {server_id(), field<int>(c, cl::reliable_sequence), time(), 0, 0};
    SV_SendClientSnapshot(c);  // without a view of the map, as they are not in it
}

// A client only takes a map after it has been told of it, as when a server changes maps.
// Messages can get lost, but the second channel sees to it that the map arrives: once is enough.
inline void send_map_state(std::uint8_t* c) {
    auto& t = arrivals_told[slot_of(c)];
    if (t.map != server_id()) return tell_to_load(c);
    if (field<int>(c, cl::reliable_acknowledge) < t.command) {
        if (time() - t.at < 300) return;
        t.at = time();
        return SV_SendClientSnapshot(c);
    }
    if (field<std::uint8_t>(c, cl::map_state_sent)) return;
    second_channel(c)->remote = chan(c).remote;  // the first has followed them to where they are to this server
    SV_SendClientGameState(c);
    if (field<std::uint8_t>(c, cl::map_state_sent)) t.end = second_channel(c)->out.next;
    t.settings = field<int>(c, cl::settings_acknowledge);
}

inline void set_client_setting(std::uint8_t* c, const char* name, const char* value) { SV_SendServerCommandNoLoss(c, "%c %s \"%s\"", 'v', name, value); }
// Someone who plays here is to get the map again.
inline void expect_map(std::uint8_t* c) { arrivals_told[slot_of(c)] = {}; }

// For when its id does not tell: whether they have confirmed all of it.
inline bool has_map(std::uint8_t* c) {
    const auto& t = arrivals_told[slot_of(c)];
    return t.map == server_id() && t.end && second_channel(c) && second_channel(c)->out.confirmed >= t.end;
}

// Until they have the map, clients keep confirming the last server's settings. This one may not have
// changed its own as often, and would throw them out for knowing more than it does.
inline void forget_old_settings(std::uint8_t* c) {
    const auto& t = arrivals_told[slot_of(c)];
    if (t.map == server_id() && (field<int>(c, cl::server_id) != t.map || !has_map(c))) field<int>(c, cl::settings_acknowledge) = t.settings;
}

inline void execute_client_message(void* message, std::uint8_t* c) { SV_ExecuteClientMessage(c, message); }

inline bool is_supported() {
    // Only builds these offsets are known to be right for: another one can have moved anything.
    const char* version = dvar_text("version");
    return !std::strncmp(version, "CoD4 X", 6) && (std::strstr(version, " build 1154 ") || std::strstr(version, " build 1231 "));
}

// ---- moving a player ----

constexpr std::uint32_t carried_magic = 0x31583443;  // "C4X1"
constexpr int max_pieces = 8;

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id;
    netadr remote;
    std::int32_t out_next, out_confirmed, in_next;  // of the second channel, and what it has not got across yet
    struct { std::int32_t length; std::uint8_t data[1200]; } pieces[max_pieces];
    std::uint8_t version[12];
    std::uint8_t account[cl::account_end - cl::account];
    std::uint8_t name[cl::name_end - cl::name];
    std::uint8_t connection[cl::entity - cl::userinfo];
    std::uint8_t legacy_guid[33];
    // Stats are asked for once a map, but nothing in them changes on the way.
    std::uint8_t stats[cl::stats_end - cl::stats];
};

// Why they cannot be moved just now, or null.
inline const char* busy(std::uint8_t* c) {
    const auto* t = second_channel(c);
    if (!t) return "not connected yet";
    if (t->out.next - t->out.confirmed > max_pieces || field<message>(c, cl::received).size > 0 || t->in.rest.position < t->in.rest.size) return "something is still being sent";
    return nullptr;
}

inline std::int64_t connection_id(const carried& p) { return p.qport; }
inline std::string player_id(const carried&) { return ""; }  // which one it goes by is a setting

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::userinfo, last_text = cl::entity - 0x400;
constexpr int command_count = 128, command_size = 0x408;
constexpr bool counts_their_messages = true;
// The next piece that they expect, and the next that the old server expected.
template <typename F> bool goes_on_with_rest(const carried& p, long long& out, long long& in, F goes_on) { return goes_on(out, p.out_confirmed, 1 << 16) && goes_on(in, p.in_next, 1 << 16); }
inline const char* check_rest(carried& p) {
    p.version[7] = p.name[35] = p.name[sizeof p.name - 1] = p.legacy_guid[sizeof p.legacy_guid - 1] = 0;
    if (p.remote.type != 4 || !is_qport(p.qport)) return "the copy's address is wrong";
    if (!is_count(p.out_confirmed) || !is_count(p.out_next) || !is_count(p.in_next) || p.out_next < p.out_confirmed || p.out_next - p.out_confirmed > max_pieces) return "the copy's second channel is wrong";
    for (const auto& piece : p.pieces) if (piece.length < 0 || piece.length > static_cast<int>(sizeof piece.data)) return "the copy's second channel is wrong";
    return nullptr;
}

inline void save(std::uint8_t* c, carried& p) {
    const auto& n = chan(c);
    p.outgoing_sequence = n.outgoing_sequence;
    p.incoming_sequence = n.incoming_sequence;
    p.dropped = n.dropped;
    p.qport = n.qport;
    p.server_id = field<int>(c, cl::server_id);
    p.remote = n.remote;
    if (const auto* t = second_channel(c)) {
        p.out_next = t->out.next;
        p.out_confirmed = t->out.confirmed;
        p.in_next = t->in.next;
        for (int i = p.out_confirmed; i < p.out_next && i - p.out_confirmed < max_pieces; ++i) {
            const auto& from = t->out.pieces[i % t->out.capacity];
            auto& to = p.pieces[i - p.out_confirmed];
            to.length = from.length;
            std::memcpy(to.data, from.data, sizeof to.data);
        }
    }
    std::memcpy(p.version, c + cl::version, sizeof p.version);
    std::memcpy(p.account, c + cl::account, sizeof p.account);
    std::memcpy(p.name, c + cl::name, sizeof p.name);
    std::memcpy(p.connection, c + cl::userinfo, sizeof p.connection);
    std::memcpy(p.legacy_guid, c + cl::legacy_guid, sizeof p.legacy_guid);
    std::memcpy(p.stats, c + cl::stats, sizeof p.stats);
}

// Mirrors SV_DirectConnect from the point where the login has been accepted.
// Returns why the game refused, or null. For a rescue, progress is "<next message number>,<last
// command received>,<next piece they expect>,<next piece the old server expected>".
inline const char* restore(int slot, const carried& p, const char* progress) {
    int next_message = 0, last_command = 0, out = 0, in = 0;
    const bool rescue = std::sscanf(progress, "%d,%d,%d,%d", &next_message, &last_command, &out, &in) == 4;
    // The second channel says nothing for minutes while people play. A proxy that has started since then has
    // not seen where it is, and gives zeros. These numbers only go up, so the copy of the player is right then.
    out = std::max(out, p.out_confirmed);
    in = std::max(in, p.in_next);
    auto* c = client(slot);
    if (second_channel(c)) SV_DisconnectReliableMessageProtocol(c);  // of someone who has left
    std::memset(c, 0, client_size);
    arrivals_told[slot] = {};
    std::memcpy(c + cl::version, p.version, sizeof p.version);
    std::memcpy(c + cl::account, p.account, sizeof p.account);
    std::memcpy(c + cl::name, p.name, sizeof p.name);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::legacy_guid, p.legacy_guid, sizeof p.legacy_guid);
    std::memcpy(c + cl::stats, p.stats, sizeof p.stats);
    field<std::uint8_t>(c, cl::map_state_sent) = 0;
    field<std::uint8_t>(c, cl::send_voice) = 1;
    field<void*>(c, cl::entity) = SV_GentityNum(slot);

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const auto script_id = static_cast<std::int16_t>(Scr_AllocArray());
    field<std::int16_t>(c, cl::script_id) = script_id;
    if (const char* refusal = ClientConnect(slot, script_id)) {
        SV_FreeClientScriptId(c);
        std::memset(c, 0, client_size);
        return refusal;
    }

    auto remote = p.remote;
    if (const auto* own = NET_GetDefaultCommunicationSocket(remote.type)) remote.sock = own->sock;  // this server's, to answer from
    Netchan_Setup(1, &chan(c), remote, p.qport, c + cl::unsent_buffer, 0x20000, c + cl::fragment_buffer, 0x800);
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<int>(c, cl::server_id) = p.server_id;

    if (!SV_SetupReliableMessageProtocol(c)) {
        SV_FreeClientScriptId(c);
        std::memset(c, 0, client_size);
        return "the server is out of memory";
    }
    auto* t = second_channel(c);
    t->out.next = rescue ? out : p.out_next;
    t->out.confirmed = t->out.turn = rescue ? out : p.out_confirmed;
    t->in.next = rescue ? in : p.in_next;
    for (int i = t->out.confirmed; i < t->out.next; ++i) {
        const auto& from = p.pieces[i - t->out.confirmed];
        auto& to = t->out.pieces[i % t->out.capacity];
        to = {};
        to.length = from.length;
        to.confirmed = -1;
        std::memcpy(to.data, from.data, sizeof from.data);
    }

    field<int>(c, cl::state) = cs_connected;
    renew_ticket(c);
    tell_to_load(c);
    return nullptr;
}

// ---- hooks ----

// Has a function's calls to another, or jumps where that is the last thing it does, go somewhere else. Returns how many there were. Of some
// functions the server does not say how long they are.
template <typename F, typename T> int redirect_calls(F* from, T* to, T* replacement, std::uint32_t at_least = 0) {
    Dl_info info;
    Elf32_Sym* symbol = nullptr;  // for how long the function is
    if (!dladdr1(reinterpret_cast<void*>(from), &info, reinterpret_cast<void**>(&symbol), RTLD_DL_SYMENT) || !symbol) return 0;
    const auto start = address_of(from), wanted = address_of(to), length = std::max<std::uint32_t>(symbol->st_size, at_least);
    int found = 0;
    for (auto at = start; at < start + length; ++at)
        if ((memory<std::uint8_t>(at) == 0xE8 || memory<std::uint8_t>(at) == 0xE9) && at + 5 + memory<std::uint32_t>(at + 1) == wanted) found += redirect_call(at, wanted, reinterpret_cast<const void*>(replacement));
    return found;
}

inline void (*message_target)(void* message, std::uint8_t* c);
__attribute__((regparm(2))) inline void message_hook(void* client, void* message) {
    auto* c = static_cast<std::uint8_t*>(client);
    forget_old_settings(c);
    message_target(message, c);
}
inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    // Everyone connects from the proxy's address. The server takes a second person joining from
    // one for an attack, unless the port has to be the same too.
    return redirect_calls(&SV_PacketEvent, &SV_ExecuteClientMessage, &message_hook) == 1 && redirect_calls(&SV_DirectConnect, &NET_CompareBaseAdr, &NET_CompareAdr) >= 1;
}

// Scripts that run with each map: see common/script_runs.h.
inline void (*on_scripts_load)();
inline void (*on_mode_start)();
inline void end_load_hook() { on_scripts_load(); Scr_EndLoadScripts(); }
inline void start_mode_hook() { on_mode_start(); Scr_StartupGameType(); }
inline int find_init(const char* script) { return GScr_LoadScriptAndLabel(script, "init", 0); }
inline void run_init(int at) { Scr_FreeThread(static_cast<unsigned short>(Scr_ExecThread(at, 0))); }
inline bool hook_script_runs() { return redirect_calls(&GScr_LoadScripts, &Scr_EndLoadScripts, &end_load_hook, 0x100) == 1 && redirect_calls(&G_InitGame, &Scr_StartupGameType, &start_mode_hook, 0x380) == 1; }

// Plugins are told of a frame when everybody has been sent theirs. This is just before that.
inline void (*before_sending)();
inline void sending_hook() { before_sending(); SV_SendClientMessages(); }
inline bool hook_sending(void (*target)()) { before_sending = target; return redirect_calls(&SV_Frame, &SV_SendClientMessages, &sending_hook) == 1; }

// Only players from the proxy may log in, and that only speaks IPv4. Bots do not come this way.
inline bool (*is_past_proxy)(const std::uint8_t* ip);
inline const char* past_proxy_text;
inline bool turns_away(netadr* from) {
    if (from->type == 4 && !is_past_proxy(from->ip)) return false;
    NET_OutOfBandPrint(1, from, "%s", past_proxy_text);
    return true;
}
__attribute__((regparm(1))) inline void challenge_hook(netadr* from) { if (!turns_away(from)) SV_GetChallenge(from); }
__attribute__((regparm(1))) inline void connect_hook(netadr* from) { if (!turns_away(from)) SV_DirectConnect(from); }
inline bool hook_logins(bool (*past_proxy)(const std::uint8_t*), const char* text) {
    is_past_proxy = past_proxy;
    past_proxy_text = text;
    return redirect_calls(&SV_ConnectionlessPacket, &SV_GetChallenge, &challenge_hook) >= 1 && redirect_calls(&SV_ConnectionlessPacket, &SV_DirectConnect, &connect_hook) >= 1;
}

inline const char* address_text(netadr a) {
    static char text[128];
    return NET_AdrToStringMT(&a, text, sizeof text);
}
// The server prints addresses in many places, all of which should show the real one.
inline const char* (*status_target)(netadr);
inline const char* address_hook(netadr* a) { return a ? status_target(*a) : "(null)"; }
inline bool hook_status_addresses(const char* (*target)(netadr)) {
    status_target = target;
    std::uint8_t jump[5] = {0xE9};
    const auto distance = address_of(&address_hook) - (address_of(&NET_AdrToString) + 5);
    std::memcpy(jump + 1, &distance, sizeof distance);
    return write_code(address_of(&NET_AdrToString), jump, sizeof jump);
}

// OnMessageSent, in agent.cpp, passes chat on, and can keep it from being shown.
inline void (*say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline bool hook_chat(void (*listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    return can_withhold_chat = true;
}

// Text commands that players type, which the server itself has no use for.
inline bool hook_commands(void (*target)(int slot)) { return redirect_calls(&SV_ExecuteClientCommand, &ClientCommand, target) == 1; }

// push ebp, mov ebp esp, push edi, push esi
inline bool hook_log(void (*listener)(const char*)) {
    constexpr std::uint8_t first[] = {0x55, 0x89, 0xE5, 0x57, 0x56};
    return hook_log_function(address_of(&G_LogPrintf), first, listener);
}
inline int log_time() { return *reinterpret_cast<const std::int32_t*>(level + 0x1EC); }
inline bool log_has_real_time() { return g_logTimeStampInSeconds && reinterpret_cast<const std::uint8_t*>(g_logTimeStampInSeconds)[0xC]; }

}  // namespace engine
