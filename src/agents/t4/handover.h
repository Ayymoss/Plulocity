// Taking players over from another server, and handing them on.
#pragma once
#include "common.h"
#include "scripts.h"

namespace {

constexpr std::uint32_t blob_magic = 0x33434C50;  // "PLC3"

struct blob {
    std::uint32_t magic, size;
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    std::int32_t synthetic;  // an emulated player from the test tools
    std::uint8_t remote[24];
    char real_address[24];
    std::uint8_t connection[t4::cl::entity - t4::cl::userinfo];
    std::uint8_t identity[t4::client_size - t4::cl::identity];
};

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

}  // namespace
