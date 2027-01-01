// The connections with the proxy, which opens them and keeps them open: one for events, state and commands, and one for
// handing players over, which nothing may hold up. See src/contract/link.proto for what is said on them.
//
// Each has two threads. One reads, and puts what it is asked for in a queue for the game's own thread. The other writes,
// so that a proxy that does not read holds up nobody but itself.
#pragma once
#include <atomic>
#include <condition_variable>
#include <ctime>
#include <memory>
#include <random>
#include <thread>

#include "common.h"
#include "tls.h"

// From build.sh.
#define AGENT_TEXT_(x) #x
#define AGENT_TEXT(x) AGENT_TEXT_(x)

namespace {

constexpr std::size_t longest_message = 1 << 20;
constexpr int silence_limit = 15000;  // the proxy says something every few seconds

std::int64_t clock_milliseconds() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::system_clock::now().time_since_epoch()).count();
}

// ---- how the game is doing ----

// The engine does nothing else while it loads a map, for 20 seconds or more, and everyone stays on. The proxy has to know, or it
// would take the silence for a server that hangs, and move them all away.
std::atomic<std::int32_t> last_frame_id;
std::atomic<std::uint32_t> last_frame;
std::atomic<bool> ended_match;  // what comes after one is a map, but the engine may be slow to say so
std::atomic<bool> in_command;

void saw_frame(bool match_over) {
    last_frame_id = engine::running() ? engine::server_id() : 0;
    ended_match = match_over;
    last_frame = milliseconds();
}

bool is_loading() {
    constexpr std::uint32_t busy = 500, longest = 90000;  // one that takes longer hangs
    const std::uint32_t silent = milliseconds() - last_frame;
    return last_frame && silent > busy && silent < longest && (ended_match || !engine::running() || engine::server_id() != last_frame_id);
}

// ---- what the proxy is told ----

std::mutex news_lock;
std::condition_variable news;  // any of this has changed

// Numbered events. Kept for a minute, whether they were sent or not, for a proxy that was cut off.
class event_log {
public:
    struct item { std::uint64_t number; std::uint32_t when; std::string message; };

    std::uint64_t last() const { return first_ + items_.size() - 1; }

    void add(std::string_view type, std::string_view body) {
        std::lock_guard guard(news_lock);
        const auto number = last() + 1;
        wire::writer w;
        w.number(1, wire::event).number(3, started_at).number(4, number).text(6, type).text(7, body).number(8, clock_milliseconds());
        size_ += w.out.size();
        items_.push_back({number, milliseconds(), std::move(w.out)});
        forget_old();
        news.notify_all();
    }

    // The first one after this number, or null. Not before some that are gone, but after them. Under the lock.
    const item* after(std::uint64_t number) {
        if (number >= last()) return nullptr;
        return &items_[number < first_ ? 0 : static_cast<std::size_t>(number + 1 - first_)];
    }

    void forget_old() {
        while (!items_.empty() && (size_ > most || milliseconds() - items_.front().when > kept_for)) {
            size_ -= items_.front().message.size();
            items_.pop_front();
            ++first_;
        }
    }

private:
    static constexpr std::size_t most = 2 << 20;
    static constexpr std::uint32_t kept_for = 60000;
    std::deque<item> items_;
    std::uint64_t first_ = 1;
    std::size_t size_ = 0;
} event_numbers;

// All about this server as it is now, and how often that has changed.
std::string state_now;
std::uint64_t state_sequence, state_version;

void set_state(std::string body) {
    std::lock_guard guard(news_lock);
    state_now = std::move(body);
    state_sequence = event_numbers.last();
    ++state_version;
    news.notify_all();
}

// For the proxy's own use, and so without a number: what players typed, and what scripts answered. Waits if there is no proxy. Goes to the last one
// that said where to go on, as one that was cut off may seem to be there for a while. Once that is gone, to the one before
// it: a second proxy with the same key must not leave the first without.
struct connection;
std::vector<const connection*> own_proxies;  // under news_lock
bool is_own_proxy(const connection* c) { return !own_proxies.empty() && own_proxies.back() == c; }
constexpr std::size_t most_for_proxy = 1024;
constexpr std::uint32_t typed_counts_for = 10000;  // nobody still wants what they typed long before the proxy was back
struct unnumbered { std::uint32_t when; std::string message; };
std::deque<unnumbered> for_proxy;

void tell_proxy(std::string_view type, std::string_view body) {
    wire::writer w;
    w.number(1, wire::event).number(3, started_at).text(6, type).text(7, body);
    std::lock_guard guard(news_lock);
    if (for_proxy.size() >= most_for_proxy) for_proxy.pop_front();
    for_proxy.push_back({milliseconds(), std::move(w.out)});
    news.notify_all();
}
void tell_proxy(std::string_view type, std::int64_t client, std::string_view text, bool to_team = false, bool withheld = false) {
    tell_proxy(type, wire::writer().either_sign(1, client).text(2, text).number(3, to_team).number(4, withheld).out);
}

// ---- connections ----

struct connection {
    explicit connection(socket_t s, std::string from) : stream(s), from(std::move(from)) {}
    tls stream;
    const std::string from;
    std::atomic<bool> closed{false};
    bool is_admin = false;
    int told = 0;                  // what has_news_for_hello() was when it got its hello
    std::uint64_t sent = 0;        // the last event
    std::string hands_out;         // which agent, if it is a proxy that has them. Under news_lock
    std::deque<std::string> answers;  // under news_lock

    void close() { closed = true; stream.hang_up(); std::lock_guard guard(news_lock); news.notify_all(); }
};

// The game has quit, and is not coming back before it is started again. See quit.h.
std::atomic<bool> is_leaving;

enum outcome { done = 0, failed = 1, broken_off = 2 };

void answer(const std::shared_ptr<connection>& to, std::uint64_t request, outcome how, std::string_view reason, std::string_view output, bool unreadable = false, cause what = cause::other) {
    constexpr std::size_t piece = 256 * 1024;
    std::lock_guard guard(news_lock);
    do {
        const auto part = output.substr(0, piece);
        output.remove_prefix(part.size());
        wire::writer body, w;
        body.number(1, how).text(2, reason).text(3, part).number(4, !output.empty()).number(5, unreadable).number(6, static_cast<std::uint64_t>(what));
        w.number(1, wire::result).number(3, started_at).number(5, request).message(7, body.out);
        to->answers.push_back(std::move(w.out));
    } while (!output.empty());
    news.notify_all();
}

// Where proxies are connected from, for what can only be believed from there. There can be several. The last one also counts
// while it is away.
std::mutex address_lock;
std::vector<std::uint32_t> proxy_addresses;  // one for each connection
std::uint32_t last_proxy_address;
[[maybe_unused]] bool is_proxy_address(const std::uint8_t* ip) {
    std::uint32_t a;
    std::memcpy(&a, ip, sizeof a);
    std::lock_guard guard(address_lock);
    return a && (a == last_proxy_address || std::find(proxy_addresses.begin(), proxy_addresses.end(), a) != proxy_addresses.end());
}

// ---- what the proxy asks for ----

struct job {
    std::shared_ptr<connection> to;
    std::uint64_t request;
    std::string type, body;
    std::uint32_t came, patience;
    std::uint64_t number;  // in the order in which they came
};

std::mutex job_lock;
std::deque<job> handovers, ticket_jobs, admin_jobs, console_jobs;  // each in order

// Those who asked have given up, or are gone. Acting on that late does harm.
bool is_too_late(const job& j) { return j.to->closed || milliseconds() - j.came > j.patience; }

void queue_job(const std::shared_ptr<connection>& to, wire::envelope e) {
    job j{to, e.request, std::move(e.type), std::move(e.body), milliseconds(), 30000};
    if (j.type.starts_with("agent.")) for (wire::reader r(j.body); r.next();) if (r.field == 3 && r.value) j.patience = static_cast<std::uint32_t>(std::min<std::uint64_t>(r.value, 60000));
    const bool console = j.type == "exec" || j.type == "dvar.set";
    static std::uint64_t jobs_so_far;
    std::lock_guard guard(job_lock);
    j.number = ++jobs_so_far;
    (console ? console_jobs : j.type == "agent.login.check" ? ticket_jobs : to->is_admin ? admin_jobs : handovers).push_back(std::move(j));
}

bool next_job(std::deque<job>& from, job& to) {
    std::lock_guard guard(job_lock);
    while (!from.empty()) {
        to = std::move(from.front());
        from.pop_front();
        if (!is_too_late(to)) return true;
        if (!to.to->closed && !to.type.starts_with("agent.")) answer(to.to, to.request, failed, "the game was busy for too long, so this was not done", {});
    }
    return false;
}

std::atomic<bool> is_doing_jobs;  // all but console commands

// In a game that runs its commands on another thread: whether something that came before the next one is still to be done. Otherwise a
// command could overtake it, and what was asked of scripts just before a map change would only reach those of the new map after they
// have started. It does not wait for long, as a command may be what gets the server going again.
bool has_to_wait() {
    constexpr std::uint32_t longest = 1000;
    std::lock_guard guard(job_lock);
    if (console_jobs.empty() || milliseconds() - console_jobs.front().came > longest) return false;
    const auto is_before = [](const std::deque<job>& jobs) { return !jobs.empty() && jobs.front().number < console_jobs.front().number; };
    return is_before(admin_jobs) || is_before(handovers) || is_doing_jobs;
}

// Nobody waits for a handover while a map loads: the players stay on, and there may be another server for them.
void refuse_while_loading() {
    if (!is_loading()) return;
    for (auto* const jobs : {&handovers, &ticket_jobs}) for (job j; next_job(*jobs, j);) answer(j.to, j.request, failed, "loading a map", {}, false, cause::loading_map);
}

// ---- threads of a connection ----

bool send_message(connection& c, std::string_view message) {
    const auto size = static_cast<std::uint32_t>(message.size());
    std::string out{static_cast<char>(size), static_cast<char>(size >> 8), static_cast<char>(size >> 16), static_cast<char>(size >> 24)};
    out += message;
    return c.stream.write(out, silence_limit);
}

bool read_message(connection& c, wire::envelope& to, int limit) {
    std::uint8_t head[4];
    if (!c.stream.read(reinterpret_cast<char*>(head), sizeof head, limit)) return false;
    const std::uint32_t size = head[0] | head[1] << 8 | head[2] << 16 | static_cast<std::uint32_t>(head[3]) << 24;
    if (size > longest_message) return false;
    std::string body(size, '\0');
    if (size && !c.stream.read(body.data(), size, limit)) return false;
    to = wire::read(body);
    return true;
}

std::string alive_message(std::uint64_t request) {
    wire::writer body, w;
    body.number(1, last_frame ? milliseconds() - last_frame : 0).number(2, is_loading()).number(3, in_command).number(4, clock_milliseconds());
    w.number(1, wire::alive).number(3, started_at).number(5, request).message(7, body.out);
    return w.out;
}

std::string hello_message(const std::string& key);
int has_news_for_hello() { return engine::can_withhold_chat + 2 * has_looked; }  // changes as more is known
void write_all(const std::shared_ptr<connection>& c) {
    constexpr int sign_of_life = 250;
    std::uint64_t seen = 0;  // version of the state
    std::uint32_t last_sign = 0;
    while (!c->closed) {
        std::vector<std::string> out;
        {
            std::unique_lock guard(news_lock);
            news.wait_for(guard, std::chrono::milliseconds(sign_of_life), [&] {
                return c->closed || !c->answers.empty() || (c->is_admin && (state_version != seen || (is_own_proxy(c.get()) && !for_proxy.empty()) || event_numbers.last() > c->sent));
            });
            for (; !c->answers.empty(); c->answers.pop_front()) out.push_back(std::move(c->answers.front()));
            if (c->is_admin) {
                std::size_t size = 0;
                while (size < 256 * 1024) {
                    const auto* const e = event_numbers.after(c->sent);
                    if (!e) break;
                    if (e->number != c->sent + 1) seen = 0;  // some are gone, so all has to be said again
                    c->sent = e->number;
                    size += e->message.size();
                    out.push_back(e->message);
                }
                if (is_own_proxy(c.get())) for (; !for_proxy.empty(); for_proxy.pop_front())
                    if (milliseconds() - for_proxy.front().when < typed_counts_for) out.push_back(std::move(for_proxy.front().message));
                // Not before the events it includes.
                if (state_version != seen && c->sent >= state_sequence) {
                    seen = state_version;
                    wire::writer body, w;
                    body.text(11, c->from);
                    w.number(1, wire::state).number(3, started_at).number(4, state_sequence).message(7, state_now + body.out);
                    out.push_back(std::move(w.out));
                }
            }
        }
        if (const int now = has_news_for_hello(); c->is_admin && c->told != now) { c->told = now; out.push_back(hello_message(c->stream.used->secret)); }
        if (milliseconds() - last_sign >= sign_of_life) {
            last_sign = milliseconds();
            out.push_back(alive_message(0));
        }
        for (const auto& message : out) if (!send_message(*c, message)) return c->close();
        if (is_leaving) return c->close();
    }
}

std::vector<proxy_key> proxy_keys;
std::string can;  // types of commands, one after the other with spaces
std::string revision;  // of Plutonium
std::string build_of_agent();
// To the proxy again if what it says there has changed, as some find out what they can do when they load the game's library.
std::string hello_message(const std::string& key) {
    wire::writer body, now, w;
    { std::lock_guard guard(news_lock); now.number(2, started_at).number(3, event_numbers.last()); }
    body.number(1, 1).text(2, key).text(3, AGENT_TEXT(AGENT_VERSION)).text(4, engine::game_name);
    for (std::size_t at = 0; at < can.size();) {
        const auto end = std::min(can.find(' ', at), can.size());
        body.text(5, std::string_view(can).substr(at, end - at));
        at = end + 1;
    }
    if (engine::can_withhold_chat) body.text(5, "mute");
    body.message(7, now.out).text(9, revision).number(14, clock_milliseconds()).text(16, build_of_agent());
#ifndef NOT_PLUTONIUM
    body.number(15, std::string_view(GetCommandLineA()).find("-lan") == std::string_view::npos);
#endif
    if (std::lock_guard guard(missing_lock); has_looked) for (const auto& what : missing) body.text(17, what);
    w.number(1, wire::hello).number(3, started_at).message(7, body.out);
    return w.out;
}

// From the logger's own thread or not: what goes wrong here has to be seen. Not again and again.
void complain(const std::string& text) {
    static std::mutex lock;
    static std::map<std::string, std::uint32_t> said;
    std::lock_guard guard(lock);
    const auto now = milliseconds();
    if (const auto found = said.find(text); found != said.end() && now - found->second < 600000) return;
    if (said.size() > 100) said.clear();
    said[text] = now;
    std::printf("plulocity: %s\n", text.c_str());
    std::fflush(stdout);
}

// Those who have not proved yet that they are the proxy. Only so many, so that connections that say nothing do not keep the
// proxy out: whoever has the most of them makes room, with the one that has taken longest.
std::mutex strangers_lock;
std::deque<std::shared_ptr<connection>> strangers;
std::atomic<int> friends, handshakes;

void make_room() {
    std::map<std::string, int> count;
    for (const auto& c : strangers) ++count[c->from];
    const auto most = std::max_element(count.begin(), count.end(), [](const auto& a, const auto& b) { return a.second < b.second; });
    const auto oldest = std::find_if(strangers.begin(), strangers.end(), [&](const auto& c) { return c->from == most->first; });
    (*oldest)->stream.hang_up();
    strangers.erase(oldest);
}

void no_longer_strange(const std::shared_ptr<connection>& c) {
    std::lock_guard guard(strangers_lock);
    std::erase(strangers, c);
}

void serve(std::shared_ptr<connection> c) {
    constexpr int handshake_limit = 5000, most_friends = 24;
    const auto how = c->stream.begin(proxy_keys, handshake_limit);
    no_longer_strange(c);
    --handshakes;
    if (how == tls::outcome::stranger) complain(c->from + " wants to be the proxy of this server, but is not the one in PLULOCITY_PROXY. If it is yours, its key has changed: put the line in there that the proxy's command \"agents\" shows");
    if (how != tls::outcome::trusted || friends >= most_friends) return;
    ++friends;
    wire::envelope e;
    c->told = has_news_for_hello();
    if (send_message(*c, hello_message(c->stream.used->secret)) && read_message(*c, e, handshake_limit) && e.kind == wire::hello) {
        std::uint64_t lane = 0, start = 0, sequence = 0;
        bool goes_on = false;
        for (wire::reader r(e.body); r.next();) {
            if (r.field == 11) lane = r.value;
            if (r.field == 16) { std::lock_guard guard(news_lock); c->hands_out = r.text; }
            if (r.field != 6) continue;
            goes_on = true;
            for (wire::reader p(r.text); p.next();) (p.field == 2 ? start : p.field == 3 ? sequence : p.value) = p.value;
        }
        c->is_admin = !lane;
        std::uint32_t address = 0;
        inet_pton(AF_INET, c->from.c_str(), &address);
        { std::lock_guard guard(address_lock); proxy_addresses.push_back(last_proxy_address = address); }
        {
            std::lock_guard guard(news_lock);
            if (c->is_admin && goes_on) own_proxies.push_back(c.get());
            c->sent = !goes_on ? event_numbers.last() : start == started_at ? std::min(sequence, event_numbers.last()) : 0;
        }
        std::thread writer;
        try { writer = std::thread(write_all, c); } catch (const std::system_error&) { c->close(); }
        while (!c->closed && read_message(*c, e, silence_limit)) {
            if (e.kind == wire::command && e.request) queue_job(c, std::move(e));
            else if (e.kind == wire::alive && e.request) { std::lock_guard guard(news_lock); c->answers.push_back(alive_message(e.request)); news.notify_all(); }  // to measure how far away the proxy is
        }
        c->close();
        if (writer.joinable()) writer.join();
        { std::lock_guard guard(address_lock); proxy_addresses.erase(std::find(proxy_addresses.begin(), proxy_addresses.end(), address)); }
        std::lock_guard guard(news_lock);
        std::erase(own_proxies, c.get());
        news.notify_all();
    }
    --friends;
}

void listen_for_proxy(int port) {
    start_sockets();
    const socket_t listener = socket(AF_INET, SOCK_STREAM, 0);
    sockaddr_in address{};
    address.sin_family = AF_INET;
    address.sin_port = htons(static_cast<std::uint16_t>(port));
#ifndef _WIN32  // where a server that was just restarted could not have its port back at once
    const int again = 1;
    setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, &again, sizeof again);
#endif
    // Whatever had the port before, such as what took this agent in, may need a moment to let go of it.
    while (bind(listener, reinterpret_cast<sockaddr*>(&address), sizeof address)) std::this_thread::sleep_for(std::chrono::milliseconds(250));
    if (listen(listener, 128)) return;
    do_not_wait(listener);
    for (;;) {
        if (is_leaving) return close_socket(listener);
        refuse_while_loading();
        if (!wait_until_ready(listener, false, 100)) continue;
        sockaddr_in peer{};
        socklen_t size = sizeof peer;
        const socket_t s = accept(listener, reinterpret_cast<sockaddr*>(&peer), &size);
        if (s == no_socket) { std::this_thread::sleep_for(std::chrono::milliseconds(10)); continue; }
        constexpr int most_handshakes = 160;  // each has a thread, and those that were hung up on take a moment to end
        if (handshakes >= most_handshakes) { close_socket(s); continue; }
        const int yes = 1;
        setsockopt(s, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&yes), sizeof yes);
        const auto* const ip = reinterpret_cast<const std::uint8_t*>(&peer.sin_addr);
        const auto c = std::make_shared<connection>(s, std::to_string(ip[0]) + "." + std::to_string(ip[1]) + "." + std::to_string(ip[2]) + "." + std::to_string(ip[3]));
        {
            constexpr std::size_t most = 64;
            std::lock_guard guard(strangers_lock);
            if (strangers.size() >= most) make_room();
            strangers.push_back(c);
        }
        ++handshakes;
        try { std::thread(serve, c).detach(); } catch (const std::system_error&) { --handshakes; no_longer_strange(c); }
    }
}

}  // namespace
