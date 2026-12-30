// Who may log in here: only those the proxy has announced. Everyone else came past it, and is told so.
//
// The proxy puts a key into the login, which only it and this agent know, and says who that is. The game has already read the
// login by the time it asks its scripts and libraries whether they want this player, in one call. That is where this looks.
// Someone who is handed over was let in at their last server, and goes around it: see restore() in the games' engine.h.
#pragma once
#include "common.h"
#include "proxy_link.h"

namespace {

constexpr char key_name[] = "plulocity";

struct expected_login {
    std::string key;            // empty if the proxy could not put it in, in games of which no real login has been seen. Then the account, the name and the proxy's address have to do
    std::uint32_t account = 0;  // 0 if nobody has confirmed who it is
    std::string name, address;
    std::uint32_t since = 0, lifetime = 0;
    bool used = false;
    engine::netadr by{};        // who used it. They may again, as their game repeats what is not answered
};
std::deque<expected_login> expected_logins;

// The first value by that name in a text of \key\value pairs, as the engine finds it. Not found: no data.
std::string_view value_of(const char* info, std::string_view name) {
    const char* c = info;
    while (*c == '\\') {
        const char* const key = c + 1;
        const char* const middle = std::strchr(key, '\\');
        if (!middle) break;
        const char* const end = middle + 1 + std::strcspn(middle + 1, "\\");
        if (static_cast<std::size_t>(middle - key) == name.size() && std::equal(name.begin(), name.end(), key, [](char a, char b) { return std::tolower(static_cast<unsigned char>(a)) == std::tolower(static_cast<unsigned char>(b)); }))
            return {middle + 1, static_cast<std::size_t>(end - middle - 1)};
        c = end;
    }
    return {};
}

// The payload is an ExpectLogin.
reply expect_login(const request& r) {
    constexpr std::size_t most = 512;
    expected_login e;
    for (wire::reader a({reinterpret_cast<const char*>(r.payload.data()), r.payload.size()}); a.next();) switch (a.field) {
        case 1: e.key = a.text; break;
        case 2: e.account = static_cast<std::uint32_t>(a.value); break;
        case 3: e.name = a.text; break;
        case 4: e.address = a.text; break;
        case 5: e.lifetime = static_cast<std::uint32_t>(std::min<std::uint64_t>(a.value, 120)) * 1000; break;
    }
    if (e.key.empty() && (engine::login_form_known || !e.account)) return fail("no key");
    e.since = milliseconds();
    std::erase_if(expected_logins, [](const auto& x) { return milliseconds() - x.since > x.lifetime; });
    std::erase_if(expected_logins, [&](const auto& x) { return x.key == e.key && x.account == e.account; });
    if (expected_logins.size() >= most) expected_logins.pop_front();
    expected_logins.push_back(std::move(e));
    return {true, "", {}};
}

const char* __cdecl on_login(int slot, int script_id) {
    static const char refusal[] = "Join through the network's own address.";
    if (slot < 0 || slot >= 64) return refusal;
    auto* const c = engine::client(slot);
    const auto& from = engine::chan(c).remote;
    if (engine::is_inside(from)) {
        confirmed[slot] = 0;
        real_address[slot][0] = 0;
        return engine::connect(slot, script_id);
    }
    auto* const info = reinterpret_cast<char*>(c + engine::cl::userinfo);
    const auto key = value_of(info, key_name), id = value_of(info, engine::login_id), name = value_of(info, "name");
    const auto full = std::strtoull(std::string(id).c_str(), nullptr, engine::login_base);
    const auto account = !engine::login_upper || full >> 32 == engine::login_upper ? static_cast<std::uint32_t>(full) : 0;
    // Where players are known by all of their id, the engine has taken that from another place of the login.
    if (engine::login_upper && std::strtoull(engine::player_id(c).c_str(), nullptr, 16) != full) return refusal;
    const auto found = std::find_if(expected_logins.begin(), expected_logins.end(), [&](const auto& e) {
        return milliseconds() - e.since <= e.lifetime && e.key == key && (!e.key.empty() || is_proxy_address(engine::ip_of(from))) && (!e.account || e.account == account) && (!e.account || e.name == name) && (!e.used || !std::memcmp(&e.by, &from, sizeof e.by));
    });
    if (found == expected_logins.end()) return refusal;
    found->used = true;
    std::memcpy(&found->by, &from, sizeof found->by);
    if (found->key.empty()) host->log()->warn("plulocity: a login has a form the proxy could not put its key into. It was let in by its account, name and the proxy's address");
    confirmed[slot] = found->account;
    std::snprintf(real_address[slot], sizeof real_address[slot], "%s", found->address.c_str());
    if (key.data()) {  // nobody else needs to see it
        const auto from = static_cast<std::size_t>(key.data() - info) - sizeof key_name - 1, to = static_cast<std::size_t>(key.data() + key.size() - info);
        std::memmove(info + from, info + to, std::strlen(info + to) + 1);
    }
    return engine::connect(slot, script_id);
}

// Some games only take over the id after that. Whoever turns out to be another than announced goes again.
void watch_logins() {
    for (int i = 0; i < std::min(engine::max_clients(), 64); ++i) {
        auto* const c = engine::client(i);
        if (!confirmed[i] || engine::field<int>(c, engine::cl::state) < engine::cs_connected || engine::is_bot(c)) continue;
        if (const auto now = account_of(engine::player_id(c)); now && now != confirmed[i]) {
            host->log()->warn("plulocity: someone was let in under an id that is not theirs, and is thrown out");
            confirmed[i] = 0;
            engine::drop_client(c, "EXE_DISCONNECTED");
        }
    }
}

bool offer_logins() {
    requests["login.expect"] = expect_login;
    on_vacant.push_back([](int slot) { confirmed[slot] = 0; });
    return engine::hook_login(on_login);
}

}  // namespace
