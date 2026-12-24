// Plulocity agent for World at War multiplayer servers.
//
// Serves one request per TCP connection. A request is "<secret> <command> <arg> <length>\n"
// plus <length> payload bytes; the reply is "ok|err <length> <text>\n" plus payload.
// Engine state is only touched from the server's main thread.
#include <winsock2.h>
#include <windows.h>

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <iterator>
#include <mutex>
#include <string>
#include <vector>

#include "listing.h"
#include "plutonium.h"
#include "t4.h"

namespace {

constexpr std::uint32_t blob_magic = 0x33434C50;  // "PLC3"
constexpr std::uint32_t max_payload = 1 << 20;

pluto::iinterface* host;
std::string secret;

struct blob {
    std::uint32_t magic, size;
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    std::int32_t synthetic;  // an emulated player from the test tools
    std::uint8_t remote[24];
    char real_address[24];
    std::uint8_t connection[t4::cl::entity - t4::cl::userinfo];
    std::uint8_t identity[t4::client_size - t4::cl::identity];
};

struct request { std::string command, arg; std::vector<std::uint8_t> payload; };
struct reply { bool ok; std::string text; std::vector<std::uint8_t> payload; };

reply fail(std::string why) { return {false, std::move(why), {}}; }

constexpr std::size_t max_events = 1024;
std::vector<std::string> events;  // main thread only
int match_number;                 // likewise
bool match_over;                  // likewise
bool synthetic[64];               // likewise, by slot
std::deque<std::string> commands;  // likewise, those passed to the proxy; a deque so their text stays put
constexpr int whole_server = 64;  // after the player slots
constexpr std::size_t max_waiting = 1024, max_script_text = 1000;
constexpr int max_unread = 64;  // per channel
struct script_message { std::string channel, text; };
std::deque<script_message> for_scripts[whole_server + 1];  // main thread only

DWORD started_at;                 // tells the proxy when this is a new process

// ---- players still on their previous server's map ----
//
// The engine spots a client on an old map by the top half of a one-byte map id, which two
// servers can easily share. For an imported player the agent decides instead, by the whole
// byte: the bottom half is the server's own number, so ids from different servers differ.
//
// Should the ids match anyway (a map restart also counts in the bottom half), the fallback
// is that importing queues commands, which the client can only confirm once it has them.
// That can be wrong if the map state is lost and more commands follow it.
struct arrival { bool pending; int gamestate_reliable, imported_at, old_id; };
arrival arrivals[64];

// The proxy may have given up on an import that ran late, leaving the player elsewhere.
constexpr int arrival_grace_ms = 2500;

bool never_showed_up(int slot) {
    return arrivals[slot].pending &&
           t4::field<int>(t4::client(slot), t4::cl::last_packet_time) == arrivals[slot].imported_at;
}

void on_client_message(void* message, std::uint8_t* c) {
    using namespace t4;
    const auto slot = (reinterpret_cast<std::uint32_t>(c) - 0x28C7B10) / client_size;
    if (slot >= std::size(arrivals) || !arrivals[slot].pending) return execute_client_message(message, c);

    auto& a = arrivals[slot];
    const bool has_map_state = a.old_id != server_id() ? field<int>(c, cl::server_id) == server_id()
                                                       : field<int>(c, cl::reliable_acknowledge) >= a.gamestate_reliable;
    if (field<int>(c, cl::state) == cs_loading && has_map_state) {
        a.pending = false;
        return execute_client_message(message, c);
    }
    // Nothing in the message matters until then. It is not even readable for a rescued
    // player, whose last server took the text it is scrambled with down with it.
    if (field<int>(c, cl::message_acknowledge) <= field<int>(c, cl::gamestate_message)) return;
    send_map_state(c);
    if (field<int>(c, cl::state) == cs_loading) a.gamestate_reliable = field<int>(c, cl::reliable_sequence);
}

void (*message_target)(void*, std::uint8_t*) = on_client_message;

// Called in place of the engine function: message in eax, client on the stack.
extern "C" __attribute__((naked, used)) void message_hook() {
    asm volatile("pushl 4(%%esp)\n\tpushl %%eax\n\tcall *%0\n\taddl $8, %%esp\n\tret" : : "m"(message_target));
}

// Points an existing call instruction somewhere else, if it is the one expected.
bool redirect_call(std::uint32_t call, std::uint32_t expected, const void* replacement) {
    const auto operand = call + 1;
    if (t4::at<std::uint8_t>(call) != 0xE8 || t4::at<std::uint32_t>(operand) != expected - (operand + 4)) return false;
    DWORD old;
    if (!VirtualProtect(reinterpret_cast<void*>(operand), 4, PAGE_EXECUTE_READWRITE, &old)) return false;
    t4::at<std::uint32_t>(operand) = reinterpret_cast<std::uint32_t>(replacement) - (operand + 4);
    VirtualProtect(reinterpret_cast<void*>(operand), 4, old, &old);
    FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<void*>(operand), 4);
    return true;
}

// ---- real addresses ----
//
// Everyone reaches this server through the proxy, so the engine only knows the proxy's
// address. Admin tools read players' addresses from "status", so that prints the real ones.

char real_address[64][24];  // "1.2.3.4:28960", empty if not known

const char* __cdecl status_address(t4::netadr address) {
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        if (t4::field<int>(c, t4::cl::state) && real_address[i][0] && !std::memcmp(&t4::chan(c).remote, &address, sizeof address))
            return real_address[i];
    }
    return t4::address_text(address);
}

int slot_of(const std::uint8_t* c) { return static_cast<int>((reinterpret_cast<std::uint32_t>(c) - 0x28C7B10) / t4::client_size); }

std::uint8_t* find_client(const std::string& qport, int min_state) {
    const int wanted = std::atoi(qport.c_str());
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        if (t4::field<int>(c, t4::cl::state) >= min_state && t4::chan(c).qport == wanted) return c;
    }
    return nullptr;
}

reply status() {
    char line[256];
    std::snprintf(line, sizeof line, "%s %s server_id=%02x time=%d", t4::map_name(), t4::gametype(), t4::server_id(), t4::time());
    std::string text = line;
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        const int state = t4::field<int>(c, t4::cl::state);
        if (!state) continue;
        const auto& n = t4::chan(c);
        std::snprintf(line, sizeof line, " | slot=%d state=%d qport=%d out=%d in=%d client_server_id=%02x reliable=%d/%d fragments=%d arriving=%d",
                      i, state, n.qport, n.outgoing_sequence, n.incoming_sequence, t4::field<int>(c, t4::cl::server_id),
                      t4::field<int>(c, t4::cl::reliable_sequence), t4::field<int>(c, t4::cl::reliable_acknowledge), n.unsent_fragments, arrivals[i].pending);
        text += line;
    }
    return {true, text, {}};
}

reply export_client(const std::string& qport) {
    auto* c = find_client(qport, t4::cs_connected);
    if (!c) return fail("no such client");
    if (t4::field<int>(c, t4::cl::state) != t4::cs_active) return fail("client is still loading");
    const auto& n = t4::chan(c);
    if (n.unsent_fragments) return fail("client has a message in flight");

    reply r{true, "", std::vector<std::uint8_t>(sizeof(blob))};
    auto& b = *reinterpret_cast<blob*>(r.payload.data());
    b.magic = blob_magic;
    b.size = sizeof(blob);
    b.outgoing_sequence = n.outgoing_sequence;
    b.incoming_sequence = n.incoming_sequence;
    b.dropped = n.dropped;
    b.qport = n.qport;
    b.server_id = t4::field<int>(c, t4::cl::server_id);
    b.guid = t4::field<int>(c, t4::cl::guid);
    b.synthetic = synthetic[slot_of(c)];
    std::memcpy(b.real_address, real_address[slot_of(c)], sizeof b.real_address);
    std::memcpy(b.remote, &n.remote, sizeof b.remote);
    std::memcpy(b.connection, c + t4::cl::userinfo, sizeof b.connection);
    std::memcpy(b.identity, c + t4::cl::identity, sizeof b.identity);
    return r;
}

// Mirrors the engine's connect path from the point where the login has been accepted.
// The engine then sees a client on an old map and sends it the current one.
//
// For a rescue, the copy is a few seconds older than what the client last saw, and the
// proxy supplies how far it had got: "<next message number>,<last command received>".
reply import_client(const std::vector<std::uint8_t>& payload, const std::string& progress) {
    int next_message = 0, last_command = 0;
    const bool rescue = std::sscanf(progress.c_str(), "%d,%d", &next_message, &last_command) == 2;
    if (payload.size() != sizeof(blob)) return fail("wrong payload size");
    const auto& b = *reinterpret_cast<const blob*>(payload.data());
    if (b.magic != blob_magic || b.size != sizeof(blob)) return fail("wrong payload version");

    int slot = -1;
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        const int state = t4::field<int>(c, t4::cl::state);
        if (state != t4::cs_free && t4::chan(c).qport == b.qport) {
            if (state != t4::cs_zombie) {
                if (!never_showed_up(i)) return fail("client is already here");
                t4::drop_client(c, "EXE_DISCONNECTED");
            }
            slot = i;  // Left moments ago. Must be reused: the engine would match packets to it first.
            break;
        }
        if (state == t4::cs_free && slot < 0) slot = i;
    }
    if (slot < 0) return fail("server is full");

    arrivals[slot] = {};
    for_scripts[slot].clear();
    auto* c = t4::client(slot);
    std::memset(c, 0, t4::client_size);
    std::memcpy(c + t4::cl::userinfo, b.connection, sizeof b.connection);
    std::memcpy(c + t4::cl::identity, b.identity, sizeof b.identity);
    t4::field<std::uint32_t>(c, t4::cl::entity) = t4::at<std::uint32_t>(0x23C3968) + slot * t4::at<std::uint32_t>(0x23C396C);
    t4::field<int>(c, t4::cl::guid) = b.guid;
    t4::field<int>(c, t4::cl::server_id) = b.server_id;

    if (rescue)
        for (const auto offset : {t4::cl::reliable_sequence, t4::cl::reliable_acknowledge, t4::cl::reliable_sent})
            t4::field<int>(c, offset) = last_command;

    const int script_id = t4::alloc_script_id();
    t4::field<int>(c, t4::cl::script_id) = script_id;
    const auto variable = 0xF88D71C + script_id * 28;
    t4::at<std::uint32_t>(variable + 0x10) = 0x74;
    t4::at<std::uint16_t>(variable + 0x8) = 0;
    t4::at<std::uint16_t>(variable + 0xC) = 0;

    auto& n = t4::chan(c);
    n.outgoing_sequence = rescue ? next_message : b.outgoing_sequence;
    n.incoming_sequence = b.incoming_sequence;
    n.dropped = b.dropped;
    n.socket = 1;
    n.qport = b.qport;
    std::memcpy(&n.remote, b.remote, sizeof n.remote);
    n.unsent_buffer = c + t4::cl::unsent_buffer;
    n.unsent_buffer_size = 0x20000;
    n.fragment_buffer = c + t4::cl::fragment_buffer;
    n.fragment_buffer_size = 0x800;
    t4::field<std::uint8_t>(c, t4::cl::voice_flag) = 1;

    const int exported_reliable = t4::field<int>(c, t4::cl::reliable_sequence);
    if (const char* refusal = t4::client_connect(slot, script_id)) {
        const std::string why = refusal;
        std::memset(c, 0, t4::client_size);
        return fail("refused by game: " + why);
    }

    t4::field<int>(c, t4::cl::last_packet_time) = t4::time();
    t4::field<int>(c, t4::cl::last_connect_time) = t4::time();
    t4::field<int>(c, t4::cl::next_snapshot_time) = t4::time();
    t4::field<int>(c, t4::cl::gamestate_message) = -1;
    t4::field<int>(c, t4::cl::state) = t4::cs_connected;
    t4::userinfo_changed(c);
    if (t4::field<int>(c, t4::cl::reliable_sequence) == exported_reliable) t4::send_command(c, "e \"\"");
    arrivals[slot] = {true, 0, t4::time(), b.server_id};
    synthetic[slot] = b.synthetic != 0;
    std::memcpy(real_address[slot], b.real_address, sizeof b.real_address);
    real_address[slot][sizeof b.real_address - 1] = 0;

    // First line is the map-change notice for the proxy to relay.
    return {true, std::string(t4::map_name()) + " " + t4::gametype(), {}};
}

// Text: "<slots> <start stamp> <map> <game type> <match number> <1 if the match is over> <free slots>".
// Everyone in the game: one per line:
// "<id> <ping> <connection id> <1 if emulated> <score> <1 if not here yet> <real address or -> <name>"
reply roster() {
    int free = 0;
    for (int i = 0; i < t4::max_clients(); ++i) free += t4::field<int>(t4::client(i), t4::cl::state) == t4::cs_free;
    reply r{true, std::to_string(t4::max_clients()) + " " + std::to_string(started_at) + " " + t4::map_name() + " " + t4::gametype() + " " + std::to_string(match_number) + " " + (match_over ? "1" : "0") + " " + std::to_string(free), {}};
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        if (t4::field<int>(c, t4::cl::state) < t4::cs_connected || t4::field<int>(c, t4::cl::is_bot)) continue;
        // No ping has been measured until the first exchanges are done.
        const int ping = t4::field<int>(c, t4::cl::ping);
        char numbers[120];
        std::snprintf(numbers, sizeof numbers, "%d %d %d %d %d %d %s ", t4::field<int>(c, t4::cl::guid), ping < 0 || ping > 999 ? 0 : ping, t4::chan(c).qport, synthetic[i], t4::score(i),
                      arrivals[i].pending, real_address[i][0] ? real_address[i] : "-");
        const auto line = std::string(numbers) + reinterpret_cast<const char*>(c + t4::cl::name) + "\n";
        r.payload.insert(r.payload.end(), line.begin(), line.end());
    }
    return r;
}

// The network's slots, then lines: map text, mode text (either may be empty, to leave the
// server's own), then "<id> <ping> <name>" per player.
reply set_listing(const std::string& slots, const std::vector<std::uint8_t>& payload) {
    if (!listing::original) return fail("listing is not enabled on this server");
    std::vector<std::string> lines;
    const std::string text(payload.begin(), payload.end());
    for (std::size_t at = 0, end; (end = text.find('\n', at)) != std::string::npos; at = end + 1) lines.push_back(text.substr(at, end - at));
    if (lines.size() < 2) return fail("malformed listing");

    std::vector<listing::player> players;
    for (std::size_t i = 2; i < lines.size(); ++i) {
        listing::player p{};
        int name = 0;
        if (std::sscanf(lines[i].c_str(), "%d %d %n", &p.id, &p.ping, &name) != 2 || !name) return fail("malformed player");
        p.name = lines[i].substr(name);
        players.push_back(std::move(p));
    }
    std::lock_guard guard(listing::lock);
    listing::players = std::move(players);
    listing::map = lines[0].substr(0, 64);
    listing::mode = lines[1].substr(0, 64);
    listing::slots = std::min(std::max(std::atoi(slots.c_str()), 0), 32767);
    listing::updated_at = GetTickCount();
    return {true, "reported " + std::to_string(listing::reports) + " times", {}};
}

void __cdecl on_player_command(int client_num) {
    if (client_num < 0 || client_num >= t4::max_clients() || events.size() >= max_events) return;
    std::string text = std::to_string(t4::chan(t4::client(client_num)).qport);
    for (int i = 0; i < t4::argc() && i < 10; ++i) text += std::string(" ") + t4::argv(i);
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < ' ') ch = ' ';
    events.push_back(text.substr(0, 200));
}

// Game log from a position on; -1 for wherever it ends now. Text: the position to ask for next.
reply read_log(const std::string& from) {
    constexpr long long max_read = 256 * 1024;
    const std::string mod = t4::dvar_text("fs_game");
    const auto path = std::string(t4::dvar_text("fs_localAppData")) + "\\" + (mod.empty() ? "main" : mod) + "\\" + t4::dvar_text("g_log");
    const HANDLE file = CreateFileA(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE) return fail("no game log at " + path);
    LARGE_INTEGER size{};
    GetFileSizeEx(file, &size);
    long long at = std::atoll(from.c_str());
    if (at < 0) at = size.QuadPart;
    if (at > size.QuadPart) at = 0;  // it was emptied
    reply r{true, "", std::vector<std::uint8_t>(static_cast<std::size_t>(std::min(size.QuadPart - at, max_read)))};
    LARGE_INTEGER start;
    start.QuadPart = at;
    DWORD read = 0;
    if (!r.payload.empty() && (!SetFilePointerEx(file, start, nullptr, FILE_BEGIN) || !ReadFile(file, r.payload.data(), r.payload.size(), &read, nullptr))) read = 0;
    CloseHandle(file);
    r.payload.resize(read);
    r.text = std::to_string(at + read);
    return r;
}

// Has a console command passed to the proxy when a player types it.
reply register_command(const std::string& name) {
    if (name.empty() || name.size() > 32 || name.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_") != std::string::npos) return fail("bad command name");
    if (std::find(commands.begin(), commands.end(), name) != commands.end()) return {true, "", {}};
    commands.push_back(name);
    host->commands()->add(commands.back().c_str(), on_player_command);
    return {true, "", {}};
}

// ---- messages between game scripts and proxy plugins ----
//
//   [player] plulocity_send(channel, text)     returns 1, or 0 if it could not be sent
//   [player] plulocity_receive(channel)        returns the next text, or undefined
//
// Messages wait until a script asks for them, so none are missed while someone is loading.

bool valid_channel(const std::string& name) {
    return !name.empty() && name.size() <= 32 && name.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_") == std::string::npos;
}

std::string one_line(std::string text) {
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < ' ') ch = ' ';
    return text.substr(0, max_script_text);
}

void script_send(int slot) {
    const char* channel = t4::script_argument(0);
    const char* text = t4::script_argument(1);
    const bool sent = valid_channel(channel) && events.size() < max_events;
    if (sent) events.push_back("@ " + (slot == whole_server ? "-" : std::to_string(t4::chan(t4::client(slot)).qport)) + " " + channel + " " + one_line(text));
    t4::script_return(sent ? 1 : 0);
}

void script_receive(int slot) {
    const char* channel = t4::script_argument(0);
    auto& waiting = for_scripts[slot];
    const auto found = std::find_if(waiting.begin(), waiting.end(), [&](const auto& m) { return m.channel == channel; });
    if (found == waiting.end()) return;  // no result is undefined
    t4::script_return(found->text.c_str());
    waiting.erase(found);
}

bool is_player(pluto::entref who) { return who.kind == 0 && who.number < t4::max_clients(); }
void __cdecl script_send_function() { script_send(whole_server); }
void __cdecl script_receive_function() { script_receive(whole_server); }
void __cdecl script_send_method(pluto::entref who) { if (is_player(who)) script_send(who.number); }
void __cdecl script_receive_method(pluto::entref who) { if (is_player(who)) script_receive(who.number); }

// "<connection id, or - for the whole server>,<channel>", with the text as payload.
reply script_deliver(const std::string& to, const std::vector<std::uint8_t>& payload) {
    const auto comma = to.find(',');
    if (comma == std::string::npos || !valid_channel(to.substr(comma + 1))) return fail("bad channel");
    if (payload.size() > max_script_text) return fail("too long");
    int slot = whole_server;
    if (to.substr(0, comma) != "-") {
        auto* c = find_client(to.substr(0, comma), t4::cs_connected);
        if (!c) return fail("no such client");
        slot = slot_of(c);
    }
    const auto channel = to.substr(comma + 1);
    auto& waiting = for_scripts[slot];
    // Per channel, so that one nobody reads does not hold up the rest.
    const auto unread = std::count_if(waiting.begin(), waiting.end(), [&](const auto& m) { return m.channel == channel; });
    if (unread >= max_unread || waiting.size() >= max_waiting) return fail("no script is reading its messages");
    waiting.push_back({channel, one_line(std::string(payload.begin(), payload.end()))});
    return {true, "", {}};
}

reply handle(const request& r) {
    if (!t4::running()) return fail("no map running");
    if (r.command == "status") return status();
    if (r.command == "export") return export_client(r.arg);
    if (r.command == "import") return import_client(r.payload, r.arg);
    if (r.command == "roster") return roster();
    if (r.command == "listing") return set_listing(r.arg, r.payload);
    if (r.command == "release") {
        auto* c = find_client(r.arg, t4::cs_connected);
        if (!c) return fail("no such client");
        t4::drop_client(c, "EXE_DISCONNECTED");
        return {true, "", {}};
    }
    if (r.command == "script") return script_deliver(r.arg, r.payload);
    if (r.command == "log") return read_log(r.arg);
    if (r.command == "register") return register_command(r.arg);
    if (r.command == "kick") {
        auto* c = find_client(r.arg, t4::cs_connected);
        if (!c) return fail("no such client");
        std::string reason(r.payload.begin(), r.payload.end());
        for (auto& ch : reason) if (ch == '"' || ch < ' ') ch = ' ';
        t4::drop_client(c, reason.substr(0, 200).c_str());
        return {true, "", {}};
    }
    if (r.command == "address") {  // "<connection id>,<ip>:<port>"
        const auto comma = r.arg.find(',');
        auto* c = find_client(r.arg.substr(0, comma), t4::cs_connected);
        if (!c || comma == std::string::npos) return fail("no such client");
        std::snprintf(real_address[slot_of(c)], sizeof real_address[0], "%s", r.arg.c_str() + comma + 1);
        return {true, "", {}};
    }
    if (r.command == "tell") {
        auto* c = find_client(r.arg, t4::cs_active);
        if (!c) return fail("no such client");
        std::string text(r.payload.begin(), r.payload.end());
        for (auto& ch : text) if (ch == '"' || ch < ' ') ch = ' ';
        t4::send_command(c, ("e \"" + text.substr(0, 200) + "\"").c_str());
        return {true, "", {}};
    }
    if (r.command == "events") {
        reply out{true, "", {}};
        for (const auto& e : events) { out.payload.insert(out.payload.end(), e.begin(), e.end()); out.payload.push_back('\n'); }
        events.clear();
        return out;
    }
    return fail("unknown command");
}

// ---- main thread handoff ----

std::mutex job_lock;
const request* job;
reply job_reply;
HANDLE job_done;

// Notices matches starting and ending. The engine counts maps in the top half of its map id;
// rounds only change the bottom half.
void watch_match() {
    static int last_map = -1;
    if (!t4::running()) return;
    if (const int map = t4::server_id() >> 4; map != last_map) {
        last_map = map;
        ++match_number;
        match_over = false;
    }
    if (match_over) return;
    int playing = 0, finished = 0;
    for (int i = 0; i < t4::max_clients(); ++i) {
        if (t4::field<int>(t4::client(i), t4::cl::state) != t4::cs_active) continue;
        ++playing;
        finished += t4::in_intermission(i);
    }
    match_over = finished * 2 > playing;
}

void __cdecl on_frame() {
    watch_match();
    // A freed slot may next go to someone joining normally.
    for (int i = 0; t4::running() && i < t4::max_clients(); ++i) {
        if (t4::field<int>(t4::client(i), t4::cl::state) < t4::cs_connected) { arrivals[i] = {}; synthetic[i] = false; real_address[i][0] = 0; for_scripts[i].clear(); }
        else if (never_showed_up(i) && t4::time() - arrivals[i].imported_at > arrival_grace_ms) t4::drop_client(t4::client(i), "EXE_DISCONNECTED");
    }

    std::lock_guard guard(job_lock);
    if (!job) return;
    job_reply = handle(*job);
    job = nullptr;
    SetEvent(job_done);
}

reply run_on_main_thread(const request& r) {
    ResetEvent(job_done);
    { std::lock_guard guard(job_lock); job = &r; }
    if (WaitForSingleObject(job_done, 5000) == WAIT_OBJECT_0) return std::move(job_reply);
    std::lock_guard guard(job_lock);
    if (!job) return std::move(job_reply);  // finished while we were timing out
    job = nullptr;
    return fail("server did not respond");
}

// ---- network thread ----

bool read_exact(SOCKET s, char* out, int length) {
    while (length > 0) {
        const int n = recv(s, out, length, 0);
        if (n <= 0) return false;
        out += n; length -= n;
    }
    return true;
}

void send_all(SOCKET s, const char* data, int length) {
    while (length > 0) {
        const int n = send(s, data, length, 0);
        if (n <= 0) return;
        data += n; length -= n;
    }
}

// Senders keep their side open until they have the reply, so a closed one has left.
bool abandoned(SOCKET s) {
    fd_set readable;
    FD_ZERO(&readable);
    FD_SET(s, &readable);
    timeval none{};
    char byte;
    return select(0, &readable, nullptr, nullptr, &none) == 1 && recv(s, &byte, 1, MSG_PEEK) <= 0;
}

void serve(SOCKET s) {
    // Both ways: this thread serves everyone, and a peer that has gone would hold it forever.
    DWORD timeout = 2000;
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<char*>(&timeout), sizeof timeout);
    setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, reinterpret_cast<char*>(&timeout), sizeof timeout);
    std::string line;
    for (char ch; line.size() < 512 && read_exact(s, &ch, 1) && ch != '\n';) line += ch;

    char key[129] = {}, command[33] = {}, arg[65] = {};
    unsigned length = 0;
    if (std::sscanf(line.c_str(), "%128s %32s %64s %u", key, command, arg, &length) != 4 || secret != key || length > max_payload) return;

    request r{command, arg, std::vector<std::uint8_t>(length)};
    if (length && !read_exact(s, reinterpret_cast<char*>(r.payload.data()), static_cast<int>(length))) return;
    // After a freeze there is a queue of requests whose senders gave up. Acting on those
    // late does harm, and answering them keeps live ones waiting.
    if (abandoned(s)) return;
    const auto out = run_on_main_thread(r);
    const auto head = std::string(out.ok ? "ok " : "err ") + std::to_string(out.payload.size()) + " " + out.text + "\n";
    send_all(s, head.data(), static_cast<int>(head.size()));
    send_all(s, reinterpret_cast<const char*>(out.payload.data()), static_cast<int>(out.payload.size()));
}

DWORD WINAPI listen_thread(void* parameter) {
    WSADATA data;
    WSAStartup(MAKEWORD(2, 2), &data);
    const SOCKET listener = socket(AF_INET, SOCK_STREAM, 0);
    sockaddr_in address{};
    address.sin_family = AF_INET;
    address.sin_port = htons(static_cast<u_short>(reinterpret_cast<std::uintptr_t>(parameter)));
    if (bind(listener, reinterpret_cast<sockaddr*>(&address), sizeof address) || listen(listener, 128)) return 1;
    for (;;) {
        const SOCKET s = accept(listener, nullptr, nullptr);
        if (s == INVALID_SOCKET) { Sleep(100); continue; }
        serve(s);
        shutdown(s, SD_SEND);
        closesocket(s);
    }
}

std::string env(const char* name) {
    char value[256];
    const DWORD n = GetEnvironmentVariableA(name, value, sizeof value);
    return n && n < sizeof value ? std::string(value, n) : std::string();
}

struct agent final : pluto::plugin {
    void destroy(unsigned) override {}
    std::uint32_t version() override { return 1; }
    const char* name() override { return "plulocity-agent"; }
    bool supports(pluto::game g) override { return g == pluto::game::t4; }
    void on_shutdown() override {}

    void on_startup(pluto::iinterface* i, pluto::game) override {
        host = i;
        secret = env("PLULOCITY_SECRET");
        const int port = std::atoi(env("PLULOCITY_AGENT_PORT").c_str());
        if (secret.empty() || !port) return i->log()->error("plulocity: PLULOCITY_SECRET and PLULOCITY_AGENT_PORT are required");
        // SP and MP share a game id; every address here is for the MP binary.
        if (t4::at<std::uint8_t>(0x576CB2) != 0xE8 || std::strcmp(reinterpret_cast<const char*>(0x873D9C), "loadingnewmap\n%s\n%s"))
            return i->log()->error("plulocity: unsupported game binary");

        // The engine counts maps in the top half and leaves this alone.
        t4::server_id() = std::atoi(env("PLULOCITY_SERVER_NUMBER").c_str()) & 15;
        if (!redirect_call(t4::execute_message_call, t4::execute_message, reinterpret_cast<void*>(&message_hook))) return i->log()->error("plulocity: could not hook client messages");
        for (const auto call : t4::status_address_calls)
            if (!redirect_call(call, 0x56E5A0, reinterpret_cast<void*>(&status_address))) i->log()->warn("plulocity: status will show the proxy's address");
        job_done = CreateEventA(nullptr, TRUE, FALSE, nullptr);
        started_at = GetTickCount();
        i->gsc()->add_function("plulocity_send", script_send_function);
        i->gsc()->add_function("plulocity_receive", script_receive_function);
        i->gsc()->add_method("plulocity_send", script_send_method);
        i->gsc()->add_method("plulocity_receive", script_receive_method);
        i->schedule()->on_frame(on_frame, 0);
        CloseHandle(CreateThread(nullptr, 0, listen_thread, reinterpret_cast<void*>(static_cast<std::uintptr_t>(port)), 0, nullptr));
        if (!env("PLULOCITY_LISTING").empty()) {
            listing::debug_file = env("PLULOCITY_LISTING_DEBUG_FILE");
            if (const char* mismatch = listing::install())
                i->log()->warn((std::string("plulocity: this Plutonium version is not known (") + mismatch + "), so the listing is left as it is").c_str());
            else i->log()->info("plulocity: listing for the whole network");
        }
        i->log()->info("plulocity: agent ready");
    }
} instance;

}  // namespace

extern "C" __declspec(dllexport) pluto::plugin* __cdecl on_initialize() { return &instance; }
BOOL APIENTRY DllMain(HMODULE, DWORD, LPVOID) { return TRUE; }
