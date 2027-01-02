// Scripts that the proxy hands out, for the game to load with its next map. What an owner has put there is never touched, and
// a set that it would clash with is left out. See ScriptSet in src/contract/link.proto.
#pragma once
#include "common.h"
#include "wire.h"
#include <filesystem>
#include <fstream>
#include <optional>
#include <set>
#include <sstream>

namespace {

namespace files = std::filesystem;

constexpr int most_bad_starts = 3;              // so often a server may fail to start with new scripts before they are taken out
constexpr std::uint32_t idle_for = 10000;        // without a map for so long, the game has given up on loading one. It stands still while it loads
constexpr std::uint32_t proven_after = 15000;   // a map that ran for so long has shown that they work

struct given_script { std::string text; bool runs; };
struct given_set { std::string name; std::map<std::string, given_script> scripts; std::vector<std::string> look; std::set<std::string> rivals; };
struct own_script { std::string set, checksum; bool runs; };

// What is on the disk from here, by place. And how new scripts do: the starts since then, and the checksum of those that failed.
std::map<std::string, own_script> own_scripts;
int unproven_starts = -1;  // -1 if there is nothing to prove
std::string rejected_scripts;
std::uint32_t scripts_changed_in;
std::optional<std::uint32_t> running_since, idle_since;

std::string checksum_of(std::string_view text, std::uint64_t sum = 0xcbf29ce484222325) {  // FNV-1a: to tell changes, not to stop anyone
    for (const unsigned char ch : text) sum = (sum ^ ch) * 0x100000001b3;
    char out[17];
    std::snprintf(out, sizeof out, "%016llx", static_cast<unsigned long long>(sum));
    return out;
}

// Plutonium's folder, in which the agent is under plugins. The game's is where it runs.
files::path plutonium_folder() {
#ifdef NOT_PLUTONIUM
    return {};
#else
    HMODULE self = nullptr;
    wchar_t own[1024];
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(&most_bad_starts), &self)) return {};
    const DWORD length = GetModuleFileNameW(self, own, 1024);
    return length && length < 1024 ? files::path(own).parent_path().parent_path() : files::path();
#endif
}
files::path scripts_root() { static const files::path root = plutonium_folder(); return root; }
files::path on_disk(const std::string& place) { return place.starts_with("storage/") ? scripts_root() / place : files::path(place); }
files::path scripts_record() { return scripts_root() / "plulocity-scripts.txt"; }

bool is_script_place(const std::string& place) {
    const auto dot = place.rfind('.');
    if (place.empty() || place.size() > 200 || place.front() == '/' || place.front() == '.' || dot == std::string::npos || place.find("..") != std::string::npos) return false;
    const auto kind = place.substr(dot);
    return (kind == ".gsc" || kind == ".gsx" || kind == ".gsh") && std::all_of(place.begin(), place.end(), [](unsigned char ch) { return std::isalnum(ch) || ch == '_' || ch == '-' || ch == '.' || ch == '/'; });
}

std::optional<std::string> text_of(const files::path& path) {
    std::ifstream in(path, std::ios::binary);
    if (!in) return std::nullopt;
    return std::string(std::istreambuf_iterator<char>(in), {});
}
bool write_file(const files::path& path, std::string_view text) {
    std::error_code ignored;
    if (path.has_parent_path()) files::create_directories(path.parent_path(), ignored);
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    out.write(text.data(), static_cast<std::streamsize>(text.size()));
    return static_cast<bool>(out.flush());
}

void save_record() {
    std::string text = "proof " + std::to_string(unproven_starts) + " " + (rejected_scripts.empty() ? "-" : rejected_scripts) + "\n";
    for (const auto& [place, own] : own_scripts) text += own.checksum + " " + own.set + (own.runs ? " runs " : " - ") + place + "\n";
    std::error_code ignored;
    if (own_scripts.empty() && rejected_scripts.empty()) files::remove(scripts_record(), ignored);
    else write_file(scripts_record(), text);
}

// It is ours as long as it is as we left it.
bool is_own_script(const std::string& place) {
    const auto found = own_scripts.find(place);
    if (found == own_scripts.end()) return false;
    const auto there = text_of(on_disk(place));
    return !there || checksum_of(*there) == found->second.checksum;
}
void take_out(const std::string& place) {
    std::error_code ignored;
    if (is_own_script(place)) files::remove(on_disk(place), ignored);
    own_scripts.erase(place);
}

std::vector<std::string> own_places() {
    std::vector<std::string> all;
    for (const auto& [place, own] : own_scripts) all.push_back(place);
    return all;
}

// Of scripts as a whole, by place with the checksum of each.
std::string checksum_of(const std::map<std::string, std::string>& scripts) {
    std::string all;
    for (const auto& [place, checksum] : scripts) all += place + checksum;
    return checksum_of(std::string_view(all));
}

// A script of the owner's that a set would clash with, or nothing.
std::string clash_of(const given_set& set) {
    std::set<std::string> names = set.rivals;
    std::set<files::path> own;
    for (const auto& [place, script] : set.scripts) {
        const auto& text = script.text;
        names.insert(place.substr(place.rfind('/') + 1));
        if (is_own_script(place)) own.insert(on_disk(place).lexically_normal());
        else if (const auto there = text_of(on_disk(place)); there && *there != text) return place;
        else if (there) own.insert(on_disk(place).lexically_normal());  // the very same, so it can be taken over
    }
    for (const auto& [place, known] : own_scripts) if (is_own_script(place)) own.insert(on_disk(place).lexically_normal());
    int looked_at = 0;
    for (const auto& folder : set.look) {
        std::error_code problem;
        const auto options = files::directory_options::follow_directory_symlink | files::directory_options::skip_permission_denied;
        for (files::recursive_directory_iterator at(folder.starts_with("storage/") ? scripts_root() / folder : files::path(folder), options, problem), end; !problem && at != end && ++looked_at < 50000; at.increment(problem))
            if (names.count(at->path().filename().string()) && !own.count(at->path().lexically_normal())) return (scripts_root().empty() ? at->path() : at->path().lexically_relative(scripts_root())).generic_string();
    }
    return {};
}

std::vector<given_set> read_sets(const request& r) {
    std::vector<given_set> sets;
    for (wire::reader all({reinterpret_cast<const char*>(r.payload.data()), r.payload.size()}); all.next();) {
        if (all.field != 1) continue;
        auto& set = sets.emplace_back();
        for (wire::reader s(all.text); s.next();) {
            if (s.field == 1) set.name = s.text;
            if (s.field == 3) set.look.emplace_back(s.text);
            if (s.field == 4) set.rivals.emplace(s.text);
            if (s.field != 2) continue;
            std::string place, text;
            bool runs = false;
            for (wire::reader one(s.text); one.next();) { if (one.field == 1) place = one.text; if (one.field == 2) text = one.text; if (one.field == 3) runs = one.value; }
            set.scripts[place] = {text, runs};
        }
    }
    return sets;
}

// All the sets there are. Answers with how many files have changed, and a line for each set that is left out.
reply take_scripts(const request& r) {
    auto sets = read_sets(r);
    std::string problems;
    const auto leave_out = [&](const given_set& set, const std::string& why) { problems += set.name + ": " + why + "\n"; };
    std::erase_if(sets, [&](const given_set& set) {
        for (const auto& [place, script] : set.scripts) if (!is_script_place(place)) return leave_out(set, place + " is no place for a script"), true;
        if (const auto clash = clash_of(set); !clash.empty()) return leave_out(set, "there is a script of your own, " + clash), true;
        return false;
    });
    std::map<std::string, std::string> wanted;  // with their checksums
    for (const auto& set : sets) for (const auto& [place, script] : set.scripts) wanted[place] = checksum_of(script.text);
    if (!wanted.empty() && checksum_of(wanted) == rejected_scripts) {
        for (const auto& set : sets) leave_out(set, "the server did not run with these scripts, so they are left out until they change");
        sets.clear();
        wanted.clear();
    }
    else rejected_scripts.clear();

    int changed = 0;
    for (const auto& place : own_places())
        if (!wanted.count(place)) { take_out(place); ++changed; }
    for (const auto& set : sets) for (const auto& [place, script] : set.scripts) {
        const auto& text = script.text;
        const auto there = text_of(on_disk(place));
        if (!there || *there != text) {
            if (!write_file(on_disk(place), text)) { leave_out(set, "cannot write " + place); continue; }
            ++changed;
        }
        own_scripts[place] = {set.name, checksum_of(text), script.runs};
    }
    if (changed) {
        unproven_starts = own_scripts.empty() ? -1 : 0;
        scripts_changed_in = static_cast<std::uint32_t>(engine::server_id());
        running_since.reset();
    }
    save_record();
    return {true, std::to_string(changed), {problems.begin(), problems.end()}};
}

// They keep the server from running, so they go, and do not come back until they change.
void reject_scripts() {
    host->log()->error("plulocity: the server does not run with its new scripts, so they are taken out again");
    std::map<std::string, std::string> all;
    for (const auto& [place, own] : own_scripts) all[place] = own.checksum;
    rejected_scripts = checksum_of(all);
    for (const auto& place : own_places()) take_out(place);
    unproven_starts = -1;
}

// In every frame: new scripts have to get a map to run for a while.
void watch_scripts() {
    if (unproven_starts < 0) { idle_since.reset(); return; }
    if (engine::running()) idle_since.reset();
    else if (!idle_since) idle_since = milliseconds();
    else if (milliseconds() - *idle_since > idle_for) {
        reject_scripts();
        save_record();
        console::execute("map_rotate");
        return;
    }
    if (!engine::running() || static_cast<std::uint32_t>(engine::server_id()) == scripts_changed_in) { running_since.reset(); return; }
    if (!running_since) running_since = milliseconds();
    if (milliseconds() - *running_since < proven_after) return;
    unproven_starts = -1;
    save_record();
}

// Once, as the server starts and before it loads any: one that stops the game may leave no later chance to count the start.
void count_start() {
    static bool counted;
    if (counted) return;
    counted = true;
    std::istringstream record(text_of(scripts_record()).value_or(""));
    std::string word;
    if (!(record >> word >> unproven_starts >> rejected_scripts) || word != "proof") { unproven_starts = -1; rejected_scripts.clear(); return; }
    if (rejected_scripts == "-") rejected_scripts.clear();
    for (own_script own; record >> own.checksum >> own.set >> word;) { own.runs = word == "runs"; if (record >> word) own_scripts[word] = own; }
    if (unproven_starts < 0) return;
    if (++unproven_starts > most_bad_starts) {
        reject_scripts();
    }
    save_record();
}

void offer_given_scripts() {
    requests["scripts"] = take_scripts;
    count_start();
}

}  // namespace
