// What another server says about a player, looked at before anything of it goes into the game.
//
// That server may be in somebody else's hands. What the game uses as an index, a length or a pointer has to be what a server that
// runs as it should could have sent, or the copy is refused. Texts end where their room does. What a game does not know of
// someone who has just joined, such as their last movement, is left out: they are about to load a map.
#pragma once
#include "common.h"

namespace {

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

// How far someone rescued had got: "<next message number>,<last command received>" and what else a game has, see its restore. The proxy
// has seen it go by, much of it in what the player sent, who can write anything there. So it has to go on from where the copy is, but
// not farther than a copy can be old. Returns why it cannot be used, or null. A proxy that has only just started gives zeros.
const char* wrong_with_progress(std::string& progress, engine::carried& p) {
    using namespace engine;
    if (progress == "-") return nullptr;
    constexpr std::int64_t most_messages_since = 1 << 20, most_commands_since = 1 << 16;
    long long next = 0, command = 0, third = 0, fourth = 0;
    const int found = std::sscanf(progress.c_str(), "%lld,%lld,%lld,%lld", &next, &command, &third, &fourth);
    if (found < 2) return "how far they had got cannot be read";
    const auto goes_on = [](long long& now, std::int64_t then, std::int64_t since) { now = std::max<long long>(now, then); return is_count(now) && now - then <= since; };
    const auto confirmed = *reinterpret_cast<const std::int32_t*>(p.connection + (cl::reliable_acknowledge - copied_from));
    if (!goes_on(next, p.outgoing_sequence, most_messages_since) || !goes_on(command, confirmed, most_commands_since)) return "how far they had got does not go with their copy";
    progress = std::to_string(next) + "," + std::to_string(command);
    if (found > 2) {
        if (!goes_on_with_rest(p, third, fourth, goes_on)) return "how far they had got does not go with their copy";
        progress += "," + std::to_string(third) + (found > 3 ? "," + std::to_string(fourth) : "");
    }
    return nullptr;
}

}  // namespace
