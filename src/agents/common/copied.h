// What another server says about a player, looked at before anything of it goes into the game.
//
// That server may be in somebody else's hands. What the game uses as an index, a length or a pointer has to be what a server that
// runs as it should could have sent, or the copy is refused. Texts end where their room does. What a game does not know of
// someone who has just joined, such as their last movement, is left out: they are about to load a map.
#pragma once
#include "common.h"

namespace {

constexpr std::int32_t most_messages = 1 << 28;  // the bits above say something else in some games
bool is_count(std::int32_t n) { return n >= 0 && n < most_messages; }

// Returns why the copy cannot be used, or null. Mends the rest in place.
const char* wrong_with(engine::carried& p) {
    using namespace engine;
    constexpr std::uint32_t from = copied_from, challenge = cl::gamestate_message + 4;
    const auto number = [&p](std::uint32_t offset) -> std::int32_t& { return *reinterpret_cast<std::int32_t*>(p.connection + (offset - copied_from)); };
    const auto end_text = [&p](std::uint32_t end) { p.connection[end - 1 - copied_from] = 0; };
    static_assert(sizeof p.connection == cl::entity - from && last_text + 0x400 <= cl::entity && challenge + 4 < last_text - 4);

    if (!is_count(p.outgoing_sequence) || !p.outgoing_sequence) return "the copy's message numbers are wrong";
    if (counts_their_messages && !is_count(p.incoming_sequence)) return "the copy's message numbers are wrong";
    const int said = number(cl::reliable_sequence), confirmed = number(cl::reliable_acknowledge), sent = number(cl::reliable_sent), seen = number(cl::message_acknowledge);
    if (!is_count(said) || !is_count(confirmed) || !is_count(sent) || !is_count(seen)) return "the copy's command numbers are wrong";
    if (confirmed > said || said - confirmed > command_count || sent > said || said - sent > command_count || seen > p.outgoing_sequence) return "the copy's command numbers are wrong";

    if constexpr (command_size) {
        constexpr std::uint32_t commands = cl::reliable_sequence - command_count * command_size;
        for (int i = 0; i < command_count; ++i) end_text(commands + (i + 1) * command_size - 8);  // a time and a type follow
        end_text(commands);  // the settings, which are in front of them
    }
    end_text(last_text + 0x400);
    std::memset(&number(challenge + 4), 0, last_text - 4 - (challenge + 4));
    return check_rest(p);
}

}  // namespace
