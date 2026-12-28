// For a game where what a command prints cannot be read. If someone wants the answer, the agent asks its own server over
// RCON, inside the machine. Nobody has to set anything up: without a password, it gives the server one of its own.
#pragma once
#include "commands.h"

namespace {

// On the game's thread and right before use, as a config may have cleared it.
std::string own_password() {
    static std::string ours;
    if (const std::string now = engine::dvar_text("rcon_password"); !now.empty()) return now;
    if (ours.empty()) {
        std::random_device random;
        char part[9];
        for (int i = 0; i < 6; ++i) { std::snprintf(part, sizeof part, "%08x", static_cast<unsigned>(random())); ours += part; }
    }
    console::execute(("set rcon_password " + ours).c_str());
    return ours;
}

struct question { job asked; std::string packet; };
std::mutex questions_lock;
std::condition_variable questions_changed;
std::deque<question> questions;
std::atomic<std::uint32_t> frames;

// Whatever a command prints comes in one go. So once the game has come round again after it, all of it is here. Map
// loads take long.
void wait_for_frames(std::uint32_t count) {
    const auto from = frames.load();
    for (const auto began = milliseconds(); frames - from < count && milliseconds() - began < 60000;) std::this_thread::sleep_for(std::chrono::milliseconds(5));
}

void ask_questions() {
    constexpr std::uint32_t gap = 550;  // the game ignores those that come sooner
    std::uint32_t last = 0;
    for (;;) {
        question q;
        {
            std::unique_lock guard(questions_lock);
            questions_changed.wait(guard, [] { return !questions.empty(); });
            q = std::move(questions.front());
            questions.pop_front();
        }
        if (const auto since = milliseconds() - last; last && since < gap) std::this_thread::sleep_for(std::chrono::milliseconds(gap - since));
        if (is_too_late(q.asked)) {
            answer(q.asked.to, q.asked.request, failed, "the game was busy for too long, so this was not done", {});
            continue;
        }
        const socket_t s = socket(AF_INET, SOCK_DGRAM, 0);
        sockaddr_in to{};
        to.sin_family = AF_INET;
        to.sin_port = htons(static_cast<std::uint16_t>(std::atoi(engine::dvar_text("net_port"))));
        to.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        sendto(s, q.packet.data(), static_cast<int>(q.packet.size()), 0, reinterpret_cast<sockaddr*>(&to), sizeof to);
        std::string out;
        int packets = 0;
        const auto collect = [&](int patience) {
            constexpr int head = 10;  // four bytes, "print" and the end of a line
            for (char part[4096]; wait_until_ready(s, false, patience); ++packets) {
                const int n = recv(s, part, sizeof part, 0);
                if (n < head) return;
                out.append(part + head, n - head);
            }
        };
        wait_for_frames(2);
        collect(40);
        if (!packets) { wait_for_frames(2); collect(150); }
        last = milliseconds();
        close_socket(s);
        answer(q.asked.to, q.asked.request, done, "", out, packets == 0);
    }
}

void ask_over_rcon(job j, std::string command) {
    question q{std::move(j), "\xff\xff\xff\xffrcon " + own_password() + " " + command};
    std::lock_guard guard(questions_lock);
    questions.push_back(std::move(q));
    questions_changed.notify_one();
}

void offer_own_rcon() {
    ask_own_server = ask_over_rcon;
    host->schedule()->on_frame([] { ++frames; }, 0);
    std::thread(ask_questions).detach();
}

}  // namespace
