// What Call of Duty 2 servers share, with either add-on. Version 1.3: Activision's Linux server (cod2_lnxded, sha256 05e774a3...), with zk_libcod or CoD2x.
// See common/engine-interface.md for what the shared code expects.
//
// It is a 32-bit program at fixed addresses. All of its functions take their arguments on the stack.
// zk_libcod puts jumps at the start of functions, CoD2x changes calls. So functions are called at the
// game's own address, which leads to either's version, or where CoD2x changed a call, at what that call goes to.
#pragma once
#include <dlfcn.h>
#include <link.h>

#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>
#include <string_view>

#include "../common/chat_hook.h"
#include "../common/log_hook.h"
#include "../common/no_mod.h"
#include "../common/patch.h"
#include "../common/settings.h"

namespace engine {

enum client_state { cs_free, cs_zombie, cs_connected, cs_loading, cs_active };

constexpr std::uint32_t client_size = 0xB1064;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0;
constexpr std::uint32_t userinfo = 0xC;  // start of the block that moves with the player
constexpr std::uint32_t reliable_commands = 0x40C;  // 128 of 0x408: text, time, type
constexpr std::uint32_t reliable_sequence = 0x2080C, reliable_acknowledge = 0x20810, reliable_sent = 0x20814, message_acknowledge = 0x20818, gamestate_message = 0x2081C;
constexpr std::uint32_t challenge = 0x20820, last_command = 0x20840, last_command_text = 0x20844;
constexpr std::uint32_t entity = 0x20C44;  // end of that block
constexpr std::uint32_t name = 0x20C48, name_end = 0x20C68;
constexpr std::uint32_t last_packet_time = 0x20E20, last_connect_time = 0x20E24, next_snapshot_time = 0x20E28, ping = 0x6E6B4, pure = 0x6E6C0;
constexpr std::uint32_t netchan = 0x6E6C4;
constexpr std::uint32_t guid = 0xAE704, script_id = 0xAE708, is_bot = 0xAE70C, server_id = 0xAE710;
constexpr std::uint32_t send_voice = 0xB1020, identity = 0xB1021;  // two texts of 33, to 0xB1063
}  // namespace cl

// gclient_t offsets
namespace gc { constexpr std::uint32_t size = 0x28A4, session_state = 0x26A8, score = 0x26B8; }

namespace address {
constexpr std::uint32_t clients = 0x842308C, time = 0x8423084, server_id = 0x8423008, game_clients = 0x864C380, level_time = 0x864C56C;
constexpr std::uint32_t sv_maxclients = 0x849F74C, sv_running = 0x81A218C, g_gametype = 0x849F778;
constexpr std::uint32_t command_argc = 0x819F100, command_argv = 0x819F180;
constexpr std::uint32_t find_dvar = 0x80B2ED8, address_text = 0x806B1D4, print = 0x8060DEA;
constexpr std::uint32_t drop_client = 0x808F02E, send_command = 0x8094A10, send_map_state = 0x808F302, client_connect = 0x80F8E7A;
constexpr std::uint32_t entity_of = 0x80916F8, new_script_id = 0x807BCA8, free_script_id = 0x8096558, netchan_setup = 0x806B9D0;
constexpr std::uint32_t script_get_string = 0x8084BB2, script_add_string = 0x8085262, script_add_int = 0x8085164;
constexpr std::uint32_t challenges = 0x84230DC, challenge_size = 0x74;
constexpr std::uint32_t authorize = 0x808CFC6, take_packet = 0x80960E2, is_lan = 0x80D5638, print_out_of_band = 0x806C8CC;  // SV_AuthorizeRequest, SV_PacketEvent, Sys_IsLANAddress, NET_OutOfBandPrint, which takes text as it is
constexpr std::uint32_t settings_text = 0x80641EA, execute_message = 0x809114E, say = 0x80FF734, log_print = 0x8109992, change_map_text = 0x814AFDA;
constexpr std::uint32_t verify_entry = 0x817D9F4, pure_checksums = 0x8065A0E;  // SV_VerifyIwds_f in the list of commands, FS_LoadedIwdPureChecksums
// Calls, which may already go elsewhere
constexpr std::uint32_t userinfo_changed_call = 0x808EEDB;                // in SV_DirectConnect
constexpr std::uint32_t give_chat_call = 0x80FFAEB;                       // in G_Say, where it goes through all players
constexpr std::uint32_t say_call = 0x80FFB54;                             // the one for what players type
constexpr std::uint32_t typed_call = 0x8090BA0;                           // ClientCommand, in SV_ExecuteClientCommand
constexpr std::uint32_t init_call = 0x80D50BA, frame_call = 0x806281A;    // Com_Init in main, and Com_Frame where errors can be caught
// A function that loads a script and finds a function of it, Scr_ExecThread and Scr_FreeThread. And calls: of what loads the map's own script,
// the last before all are put together, and of Scr_StartupGameType
constexpr std::uint32_t find_in_script = 0x8110208, run_script = 0x8083FD6, free_script = 0x80841D6, load_level_script_call = 0x8110491, start_mode_call = 0x8109499;
constexpr std::uint32_t script_function_call = 0x8070BE7, script_method_call = 0x8070E0B;
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x8061271, goodbye_call = 0x8094343;
}  // namespace address

struct netadr { std::int32_t type; std::uint8_t ip[4]; std::uint16_t port; std::uint8_t ipx[10]; };  // type 0 is a bot, 2 this machine, 4 IPv4
static_assert(sizeof(netadr) == 0x14);

struct netchan {
    std::int32_t outgoing_sequence, socket, dropped, incoming_sequence;
    netadr remote;
    std::int32_t qport;
    std::int32_t fragment_sequence, fragment_length;
    std::uint8_t fragment_buffer[0x20000];
    std::int32_t unsent_fragments, unsent_start, unsent_length;
    std::uint8_t unsent_buffer[0x20000];
    void* profile;
};
static_assert(sizeof(netchan) == 0x40040 && cl::netchan + sizeof(netchan) == cl::guid);

struct dvar { const char* name; std::uint16_t flags; std::uint8_t type; bool modified; union { std::int32_t integer; const char* string; bool enabled; const float* numbers; } current; };

template <typename T> T& at(std::uint32_t address) { return memory<T>(address); }
template <typename F> F* function(std::uint32_t address) { return reinterpret_cast<F*>(address); }
inline std::uint32_t target_of(std::uint32_t call) { return call + 5 + at<std::int32_t>(call + 1); }

// Allocated anew when a map starts with another sv_maxclients.
inline std::uint8_t* client(int n) { return at<std::uint8_t*>(address::clients) + n * client_size; }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((c - client(0)) / static_cast<std::ptrdiff_t>(client_size)); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets.
inline std::int64_t connection_id(std::uint8_t* c) { return chan(c).qport; }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(address::game_clients) + n * gc::size; }
inline int score(int n) { return field<std::int32_t>(game_client(n), gc::score); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), gc::session_state) == 3; }

inline bool is_bot(std::uint8_t* c) { return field<int>(c, cl::is_bot) != 0 || chan(c).remote.type == 0; }
inline bool is_person(std::uint8_t* c) { return !is_bot(c); }
// The number in the log. With CoD2x it is made from their computer's id, and can be negative.
inline std::string player_id(std::uint8_t* c) { return std::to_string(field<int>(c, cl::guid)); }

inline int max_clients() { const auto* d = at<dvar*>(address::sv_maxclients); return d && at<void*>(address::clients) ? d->current.integer : 0; }
inline bool running() { const auto* d = at<dvar*>(address::sv_running); return d && d->current.enabled; }
inline std::int32_t& time() { return at<std::int32_t>(address::time); }
inline std::int32_t& server_id() { return at<std::int32_t>(address::server_id); }
inline int maps_played() { return server_id() >> 4; }
inline const char* gametype() { return at<dvar*>(address::g_gametype)->current.string; }

inline const char* dvar_text(const char* name) {
    const auto* const d = function<dvar*(const char*)>(address::find_dvar)(name);
    has_setting = d;
    if (d && d->type >= 2 && d->type <= 4) return setting_text(static_cast<setting_type>(d->type), d->current.numbers, 0, nullptr);
    return setting_text<std::uint8_t>(d, 6, 0, 8, 4);
}
inline const char* map_name() { return dvar_text("mapname"); }

inline int argc() { return at<std::int32_t>(address::command_argc); }
inline const char* argv(int n) { return n < argc() ? at<const char*>(address::command_argv + n * 4) : ""; }

inline void drop_client(std::uint8_t* c, const char* reason) { function<void(std::uint8_t*, const char*)>(address::drop_client)(c, reason); }
inline void userinfo_changed(std::uint8_t* c) { function<void(std::uint8_t*)>(target_of(address::userinfo_changed_call))(c); }
inline void send_map_state(std::uint8_t* c) { function<void(std::uint8_t*)>(address::send_map_state)(c); }
// 1 is for commands that must arrive. Others are thrown away, and those not sent yet with them, for anyone who is not playing.
inline void print(std::uint8_t* c, const std::string& text) {
    function<void(std::uint8_t*, int, const char*, ...)>(address::send_command)(c, 1, "%s", ((text.empty() ? "e \"" : "h \"\x15") + text + "\"").c_str());
}

// A setting of the player's game, as when a script calls setClientCvar.
inline void set_client_setting(std::uint8_t* c, const char* name, const char* value) { function<void(std::uint8_t*, int, const char*, ...)>(address::send_command)(c, 1, "v %s \"%s\"", name, value); }
// Someone who plays here is to get the map again, as when they are taken in.
inline void expect_map(std::uint8_t* c) {
    field<int>(c, cl::gamestate_message) = -1;
    field<int>(c, cl::state) = cs_connected;
}

inline const char* script_argument(int n) { const char* text = function<const char*(unsigned)>(address::script_get_string)(n); return text ? text : ""; }
inline void script_return(const char* text) { function<void(const char*)>(address::script_add_string)(text); }
inline void script_return(int value) { function<void(int)>(address::script_add_int)(value); }

namespace libcod { bool is_known(); }
inline bool is_supported() { return libcod::is_known() && !std::strcmp(reinterpret_cast<const char*>(address::change_map_text), "loadingnewmap\n%s\n%s") && at<std::uint8_t>(address::init_call) == 0xE8; }

// ---- zk_libcod ----

// What it keeps of each player. Without the version of their game it sends them packets in the format of older ones.
namespace libcod {
constexpr std::uint32_t size = 0x3124, protocol = 0x2098, real_address = 0x20A0, cod2x = 0x30E8, cod2x_end = 0x3123;  // version, computer id, authorization
inline std::uint8_t* player(int slot) {
    static std::uint8_t* const all = [] {
        auto* const found = dlsym(RTLD_DEFAULT, "customPlayerState");
        Dl_info info;
        Elf32_Sym* symbol = nullptr;
        const bool known = found && dladdr1(found, &info, reinterpret_cast<void**>(&symbol), RTLD_DL_SYMENT) && symbol && symbol->st_size == 64 * size;
        return static_cast<std::uint8_t*>(known ? found : nullptr);
    }();
    return all ? all + slot * size : nullptr;
}
// Without it, or with a version whose array is as expected.
inline bool is_known() { return !dlsym(RTLD_DEFAULT, "customPlayerState") || player(0); }
}  // namespace libcod

// ---- moving a player ----

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    netadr remote;
    std::uint8_t connection[cl::entity - cl::userinfo];
    std::uint8_t name[cl::name_end - cl::name];
    std::uint8_t identity[66];
    std::int32_t protocol;  // 0 if this server does not keep it
    std::uint8_t cod2x[libcod::cod2x_end - libcod::cod2x];
};

inline std::int64_t connection_id(const carried& p) { return p.qport; }
inline std::string player_id(const carried& p) { return std::to_string(p.guid); }

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::userinfo, last_text = cl::entity - 0x400;
constexpr int command_count = 128, command_size = 0x408;
constexpr bool counts_their_messages = true;
template <typename F> bool goes_on_with_rest(const carried&, long long&, long long&, F) { return true; }  // has no more
inline const char* check_rest(carried& p) {
    p.name[sizeof p.name - 1] = p.identity[32] = p.identity[65] = 0;
    if (p.remote.type != 4 || !is_qport(p.qport)) return "the copy's address is wrong";
    return nullptr;
}

inline void save(std::uint8_t* c, carried& p) {
    const auto& n = chan(c);
    p.outgoing_sequence = n.outgoing_sequence;
    p.incoming_sequence = n.incoming_sequence;
    p.dropped = n.dropped;
    p.qport = n.qport;
    p.remote = n.remote;
    p.server_id = field<int>(c, cl::server_id);
    p.guid = field<int>(c, cl::guid);
    std::memcpy(p.connection, c + cl::userinfo, sizeof p.connection);
    std::memcpy(p.name, c + cl::name, sizeof p.name);
    std::memcpy(p.identity, c + cl::identity, sizeof p.identity);
    if (auto* const extra = libcod::player(slot_of(c))) {
        p.protocol = field<int>(extra, libcod::protocol);
        std::memcpy(p.cod2x, extra + libcod::cod2x, sizeof p.cod2x);
    }
}

// Mirrors SV_DirectConnect from the point where the login has been accepted.
// Returns why the game refused, or null. For a rescue, progress is "<next message number>,<last command received>".
inline const char* restore(int slot, const carried& p, const char* progress) {
    int next_message = 0, last_command = 0;
    const bool rescue = std::sscanf(progress, "%d,%d", &next_message, &last_command) == 2;
    auto* c = client(slot);
    std::memset(c, 0, client_size);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::name, p.name, sizeof p.name);
    std::memcpy(c + cl::identity, p.identity, sizeof p.identity);
    field<void*>(c, cl::entity) = function<void*(int)>(address::entity_of)(slot);
    field<int>(c, cl::guid) = p.guid;
    field<int>(c, cl::server_id) = p.server_id;
    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    function<void(int, netchan*, netadr, int)>(address::netchan_setup)(1, &chan(c), p.remote, p.qport);
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<std::uint8_t>(c, cl::send_voice) = 1;

    if (auto* const extra = libcod::player(slot)) {
        std::memset(extra + libcod::real_address, 0, sizeof(netadr));  // it takes this from the connection, unless there is one
        field<int>(extra, libcod::protocol) = p.protocol ? p.protocol : 118;
        std::memcpy(extra + libcod::cod2x, p.cod2x, sizeof p.cod2x);
        extra[libcod::cod2x_end] = 0;  // nothing is there, so whatever text is last ends
    }

    const auto script_id = static_cast<std::uint16_t>(function<unsigned()>(address::new_script_id)());
    field<std::uint16_t>(c, cl::script_id) = script_id;
    const char* const refusal = function<const char*(unsigned, unsigned)>(address::client_connect)(slot, script_id);
    if (refusal) {
        function<void(std::uint8_t*)>(address::free_script_id)(c);
        std::memset(c, 0, client_size);
    }
    return refusal;
}

// ---- hooks ----

// Has a call go to a function of ours, and gives where it went before.
inline std::uint32_t take_call(std::uint32_t call, const void* replacement) {
    if (at<std::uint8_t>(call) != 0xE8) return 0;
    const auto before = target_of(call);
    return redirect_call(call, before, replacement) ? before : 0;
}
// The same for a whole function, which zk_libcod may have replaced.
template <std::size_t size> std::uint32_t take_function(std::uint32_t start, const std::uint8_t (&first)[size], const void* replacement) {
    std::uint32_t before = 0;
    if (at<std::uint8_t>(start) == 0xE9) { before = target_of(start); if (!redirect_call(start, before, replacement)) before = 0; }
    else before = reinterpret_cast<std::uint32_t>(replace_function(start, replacement, first, size));
    return before;
}

inline std::uint32_t execute_before;
inline void execute_client_message(void* message, std::uint8_t* c) { function<void(std::uint8_t*, void*)>(execute_before)(c, message); }
inline void (*message_target)(void* message, std::uint8_t* c);
inline void message_hook(std::uint8_t* c, void* message) { message_target(message, c); }
inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    constexpr std::uint8_t first[] = {0x55, 0x89, 0xE5, 0x53, 0x83, 0xEC, 0x64};
    return (execute_before = take_function(address::execute_message, first, reinterpret_cast<const void*>(&message_hook)));
}

inline std::uint32_t address_text_before;
inline const char* address_text(netadr a) { return function<const char*(netadr)>(address_text_before)(a); }
inline bool hook_status_addresses(const char* (*target)(netadr)) {
    constexpr std::uint8_t first[] = {0x55, 0x89, 0xE5, 0x83, 0xEC, 0x38};
    return (address_text_before = take_function(address::address_text, first, reinterpret_cast<const void*>(target)));
}

// G_Say(from, to, mode, text). Mode 1 is team chat.
inline std::uint32_t say_before;
inline void (*say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline void say_hook(const std::int32_t* entity, void* to, int mode, const char* text) {
    say_listener(text, entity, mode == 1);
    function<void(const std::int32_t*, void*, int, const char*)>(say_before)(entity, to, mode, text);
}
inline bool hook_chat(void (*listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    hook_giving_chat(address::give_chat_call);
    return (say_before = take_call(address::say_call, reinterpret_cast<const void*>(&say_hook)));
}

inline std::uint32_t settings_before;
inline const char* settings_hook(int kind) {
    constexpr int for_clients = 8;
    const char* const text = function<const char*(int)>(settings_before)(kind);
    return kind == for_clients ? with_mod_named(text) : text;
}
inline bool name_mods() {
    constexpr std::uint8_t first[] = {0x55, 0x89, 0xE5, 0x83, 0xEC, 0x18};
    return (settings_before = take_function(address::settings_text, first, reinterpret_cast<const void*>(&settings_hook)));
}

// Text commands that players type. The target hands on what it does not want with act_on_typed.
inline std::uint32_t typed_before;
inline void act_on_typed(int slot) { function<void(int)>(typed_before)(slot); }
inline bool hook_commands(void (*target)(int slot)) { return (typed_before = take_call(address::typed_call, reinterpret_cast<const void*>(target))); }

// Before anyone gets on, the server asks Activision's who is at their address, and gets the number they are known by. It
// asks nobody about a player on its own network. Behind a proxy that would both be about the proxy's address. So the proxy
// writes the real one in place of the 0 in "getchallenge 0 <hash>", which no server reads.
inline bool (*is_from_proxy)(const netadr& from);
inline bool (*find_real)(const netadr& from, std::uint8_t* ip);
inline void (*before_login)(const netadr& from, const std::uint8_t* ip);
inline void (*after_login)(const netadr& from, const std::uint8_t* ip);
inline netadr asking;  // where someone who asks to log in really is, while that is being answered. Type 0 otherwise
inline std::uint32_t packet_before, authorize_before, is_lan_before;
struct message { std::int32_t overflowed; const char* data; std::int32_t capacity, length; };
// Whether this is part of a login. The engine reads the first word whatever its case, and also behind spaces, quotes and
// comments, which no game sends: "strange" is true for those.
inline bool is_login(std::string_view all, bool& strange) {
    std::string word;
    for (const char ch : all.substr(4)) {
        const char low = static_cast<char>(ch | 0x20);
        if (low < 'a' || low > 'z' || word.size() > 12) break;
        word += low;
    }
    strange = word.empty();
    return word == "getchallenge" || word == "connect";
}
inline bool (*is_past_proxy)(const netadr& from);
inline const char* past_proxy_text;
// The add-ons answer that packet in ways of their own, but this is where both have it from.
inline void packet_hook(netadr from, message* packet) {
    constexpr std::string_view ask = "\xFF\xFF\xFF\xFFgetchallenge ";
    const std::string_view all(packet->data, packet->length > 0 ? packet->length : 0);
    if (bool strange = false; from.type == 4 && all.starts_with("\xFF\xFF\xFF\xFF") && !is_from_proxy(from) && (is_login(all, strange) || strange)) {
        if (!strange && is_past_proxy(from)) function<void(int, netadr, const char*)>(address::print_out_of_band)(1, from, past_proxy_text);
        return;
    }
    unsigned ip[4];
    if (from.type == 4 && all.starts_with(ask) && is_from_proxy(from) &&
        std::sscanf(std::string(all.substr(ask.size(), 24)).c_str(), "%3u.%3u.%3u.%3u:", &ip[0], &ip[1], &ip[2], &ip[3]) == 4 && (ip[0] | ip[1] | ip[2] | ip[3]) < 256) {
        asking = from;
        for (int i = 0; i < 4; ++i) asking.ip[i] = static_cast<std::uint8_t>(ip[i]);
        before_login(from, asking.ip);
    }
    function<void(netadr, message*)>(packet_before)(from, packet);
    if (asking.type) after_login(from, asking.ip);
    asking = {};
}
// The engine also asks after a change of map, about those who are on.
inline netadr real_one(netadr from) {
    if (asking.type) return asking;
    if (from.type == 4 && is_from_proxy(from)) find_real(from, from.ip);
    return from;
}
inline int is_lan_hook(netadr from) { return function<int(netadr)>(is_lan_before)(real_one(from)); }
inline void authorize_hook(netadr from, int challenge, const char* hash) { function<void(netadr, int, const char*)>(authorize_before)(real_one(from), challenge, hash); }
inline bool hook_authorization(bool (*from_proxy)(const netadr&), bool (*past_proxy)(const netadr&), const char* text) {
    is_from_proxy = from_proxy;
    is_past_proxy = past_proxy;
    past_proxy_text = text;
    constexpr std::uint8_t ask[] = {0x55, 0x89, 0xE5, 0x81, 0xEC, 0x48, 0x04, 0x00, 0x00}, lan[] = {0x55, 0x89, 0xE5, 0x83, 0xEC, 0x08}, take[] = {0x55, 0x89, 0xE5, 0x53, 0x83, 0xEC, 0x34};
    return (is_lan_before = take_function(address::is_lan, lan, reinterpret_cast<const void*>(&is_lan_hook))) &&
           (authorize_before = take_function(address::authorize, ask, reinterpret_cast<const void*>(&authorize_hook))) &&
           (packet_before = take_function(address::take_packet, take, reinterpret_cast<const void*>(&packet_hook)));
}

// zk_libcod lets each address ask and log in only so often. Behind a proxy all players have one, so they would keep each other
// out, without a word. The proxy has limits of its own, which go by where players really are. True if there is nothing to do.
inline int (*limit_before)(netadr from, int burst, int period);
inline int limit_hook(netadr from, int burst, int period) { return is_from_proxy(from) ? 0 : limit_before(from, burst, period); }
inline bool lift_limits() {
    if (!dlsym(RTLD_DEFAULT, "customPlayerState")) return true;
    const auto limit = reinterpret_cast<std::uintptr_t>(dlsym(RTLD_DEFAULT, "_Z20SVC_RateLimitAddress8netadr_tii"));
    constexpr std::uint8_t first[] = {0x55, 0x89, 0xE5, 0x57, 0x56, 0x53, 0x83, 0xEC, 0x1C};
    return limit && (limit_before = reinterpret_cast<decltype(limit_before)>(replace_function(limit, reinterpret_cast<const void*>(&limit_hook), first, sizeof first)));
}

inline bool hook_log(void (*listener)(const char*)) {
    constexpr std::uint8_t first[] = {0x55, 0x89, 0xE5, 0x81, 0xEC, 0x48, 0x08, 0x00, 0x00};
    return hook_log_function(address::log_print, first, listener);
}
inline int log_time() { return at<std::int32_t>(address::level_time); }
inline bool log_has_real_time() { return false; }

// From the library's constructor: main has yet to run, so all that the others change at the start is changed by the time this is called.
inline std::uint32_t init_before, frame_before;
inline void (*on_init)();
inline void (*on_frame)();
inline void init_hook(char* command_line) { on_init(); function<void(char*)>(init_before)(command_line); }
inline void frame_hook() { function<void()>(frame_before)(); if (on_frame) on_frame(); }
inline bool hook_start(void (*target)()) { on_init = target; return (init_before = take_call(address::init_call, reinterpret_cast<const void*>(&init_hook))); }
// Both add-ons have changed where these calls go, and are asked after us.
using find_script = void* (*)(const char** name, int* developer);
inline find_script take_script_call(std::uint32_t call, find_script ours) { return reinterpret_cast<find_script>(take_call(call, reinterpret_cast<const void*>(ours))); }

inline std::uint32_t load_level_script_before, start_mode_before;
inline void (*on_scripts_load)();
inline void (*on_mode_start)();
inline void load_level_script_hook() { function<void()>(load_level_script_before)(); on_scripts_load(); }
inline void start_mode_hook() { on_mode_start(); function<void()>(start_mode_before)(); }
inline int find_init(const char* script) { return function<int(const char*, const char*, int)>(address::find_in_script)(script, "init", 0); }  // 0: it is no error if it is not there
inline void run_init(int at) { function<void(std::uint16_t)>(address::free_script)(function<std::uint16_t(int, int)>(address::run_script)(at, 0)); }
inline bool hook_script_runs() {
    return (load_level_script_before = take_call(address::load_level_script_call, reinterpret_cast<const void*>(&load_level_script_hook))) &&
           (start_mode_before = take_call(address::start_mode_call, reinterpret_cast<const void*>(&start_mode_hook)));
}

// With sv_pure, a server throws out those whose game has used a file that it does not have, and does not say which. This does.
inline std::uint32_t verify_before;
inline void verify_hook(std::uint8_t* c) {
    std::string used;
    for (int i = 2; i < argc() - 1; ++i) used += std::string(argv(i)) + " ";  // after "cp @", and the last is a sum of all
    function<void(std::uint8_t*)>(verify_before)(c);
    if (field<int>(c, cl::pure) != 2) return;
    const std::string ours = std::string(" ") + function<const char*()>(address::pure_checksums)();
    int count = 0, unknown = 0;
    for (std::size_t at = 0, end; (end = used.find(' ', at)) != std::string::npos; at = end + 1) { ++count; unknown += ours.find(" " + used.substr(at, end - at) + " ") == std::string::npos; }
    function<void(const char*, ...)>(address::print)("plulocity: %s fails the file check of sv_pure: %d of the %d .iwd files their game has used are not on this server\n", reinterpret_cast<const char*>(c + cl::name), unknown, count);
}
inline void explain_impure() {
    if (std::strcmp(at<const char*>(address::verify_entry - 4), "cp")) return;
    auto& handler = at<std::uint32_t>(address::verify_entry);
    verify_before = handler;  // an add-on may have put its own there
    handler = reinterpret_cast<std::uint32_t>(&verify_hook);
}

inline bool hook_frames(void (*target)()) { on_frame = target; return (frame_before = take_call(address::frame_call, reinterpret_cast<const void*>(&frame_hook))); }

}  // namespace engine
