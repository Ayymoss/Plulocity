// The game's log as it is written, taken from the game itself and not from its file. The proxy keeps a connection open
// and is sent every line at once. Each has a number, so whoever was cut off goes on where they were.
#pragma once
#include <ctime>

#include "common.h"
#include "transport.h"

namespace {

class log_lines {
public:
    struct part { std::uint64_t next, missed; std::string text; };

    // From the game's thread. Not always a whole line.
    void add(const std::string& text) {
        std::lock_guard guard(lock_);
        for (std::size_t from = 0; from < text.size();) {
            const auto end = text.find('\n', from), to = end == std::string::npos ? text.size() : end + 1;
            unfinished_ += text.substr(from, to - from);
            from = to;
            if (end == std::string::npos && unfinished_.size() < longest_line) continue;
            size_ += unfinished_.size();
            lines_.push_back({milliseconds(), std::move(unfinished_)});
            unfinished_.clear();
        }
        forget_old();
        changed_.notify_all();
    }

    std::uint64_t end() {
        std::lock_guard guard(lock_);
        return first_ + lines_.size();
    }

    // What there is from a line on. Waits for a while if there is none yet, and may still have none then.
    part take(std::uint64_t from, std::chrono::milliseconds patience) {
        std::unique_lock guard(lock_);
        changed_.wait_for(guard, patience, [&] { return first_ + lines_.size() > from; });
        forget_old();
        part out{std::max(from, first_), first_ > from ? first_ - from : 0, {}};
        for (; out.next < first_ + lines_.size() && out.text.size() < most_at_once; ++out.next) out.text += lines_[out.next - first_].text;
        return out;
    }

private:
    static constexpr std::size_t longest_line = 64 * 1024, most_at_once = 256 * 1024, most = 1024 * 1024;
    static constexpr std::uint32_t kept_for = 60000;

    // Not once they were fetched: an answer can be lost on the way, and there can be several who read.
    void forget_old() {
        while (!lines_.empty() && (size_ > most || milliseconds() - lines_.front().at > kept_for)) {
            size_ -= lines_.front().text.size();
            lines_.pop_front();
            ++first_;
        }
    }

    struct line { std::uint32_t at; std::string text; };
    std::mutex lock_;
    std::condition_variable changed_;
    std::deque<line> lines_;
    std::uint64_t first_ = 0;  // the number of the oldest that is left
    std::size_t size_ = 0;
    std::string unfinished_;
} game_log;

// As the engine puts it before what it is told to log.
std::string log_time() {
    char text[32];
    const int seconds = engine::log_time() / 1000;
    if (engine::log_has_real_time()) std::snprintf(text, sizeof text, "%lld ", static_cast<long long>(std::time(nullptr)));
    else std::snprintf(text, sizeof text, "%3i:%i%i ", seconds / 60, seconds % 60 / 10, seconds % 10);
    return text;
}

void on_log(const char* text) {
    constexpr std::size_t engine_limit = 1023;
    game_log.add((log_time() + text).substr(0, engine_limit));
}

// "<start stamp>:<number of a line>" goes on there, and anything else begins with the next line. After a restart of the
// game every line is new. Sends "<next> <how many were missed> <length>\n" and the lines, or none to show that it is there.
void send_log(socket_t s, const std::string& from) {
    constexpr auto sign_of_life = std::chrono::milliseconds(5000);
    const std::string stamp = std::to_string(started_at) + ":";
    const auto colon = from.find(':');
    std::uint64_t next = colon == std::string::npos ? game_log.end() : from.compare(0, stamp.size(), stamp) ? 0 : std::strtoull(from.c_str() + colon + 1, nullptr, 10);
    if (next > game_log.end()) next = game_log.end();
    const std::string head = "ok 0 log\n";
    bool there = send_all(s, head.data(), static_cast<int>(head.size()));
    for (auto patience = std::chrono::milliseconds(0); there; patience = sign_of_life) {  // where they are now, at once
        const auto part = game_log.take(next, patience);
        next = part.next;
        const auto frame = stamp + std::to_string(next) + " " + std::to_string(part.missed) + " " + std::to_string(part.text.size()) + "\n" + part.text;
        there = send_all(s, frame.data(), static_cast<int>(frame.size()));
    }
}

void offer_log() {
    if (engine::hook_log(on_log)) follow_log = send_log;
    else host->log()->warn("plulocity: could not hook the game's log, so it is read from its file");
}

}  // namespace
