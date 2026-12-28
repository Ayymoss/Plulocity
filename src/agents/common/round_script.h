// The round of a zombies game, for games whose engine does not know it. There, only the game's scripts have it, so a small
// one of ours tells it by a dvar. It needs nothing of the agent, so a server also starts with it if the agent is taken away.
#pragma once
#include "common.h"

namespace {

constexpr char round_script[] = R"(// Tells Plulocity which round it is. Its agent puts this file here, and also writes over it

init()
{
    SetDvar( "plulocity_round", 0 );
    thread follow_round();
}

follow_round()
{
    told = 0;

    for ( ;; )
    {
        wait ( 0.5 );

        if ( IsDefined( level.round_number ) && level.round_number != told )
        {
            told = level.round_number;
            SetDvar( "plulocity_round", told );
        }
    }
}
)";

int told_round() { return std::atoi(engine::dvar_text("plulocity_round")); }

// folder: where the game looks for scripts, from Plutonium's storage. The agent is in the folder next to that.
bool install_round_script(const std::wstring& folder) {
    HMODULE self = nullptr;
    wchar_t own[1024];
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(&told_round), &self)) return false;
    const DWORD length = GetModuleFileNameW(self, own, 1024);
    if (!length || length == 1024) return false;
    std::wstring path = own;
    for (int i = 0; i < 2; ++i) path.resize(std::min(path.find_last_of(L"\\/"), path.size()));
    path += L"\\storage\\";
    const auto storage = path.size();
    path += folder + L"\\";
    for (auto end = path.find(L'\\', storage); end != std::wstring::npos; end = path.find(L'\\', end + 1)) CreateDirectoryW(path.substr(0, end).c_str(), nullptr);
    path += L"plulocity_round.gsc";

    std::string there(sizeof round_script, '\0');  // one more than it has, so that a longer one differs
    if (FILE* in = _wfopen(path.c_str(), L"rb")) { there.resize(std::fread(there.data(), 1, there.size(), in)); std::fclose(in); }
    if (there == round_script) return true;
    FILE* out = _wfopen(path.c_str(), L"wb");
    if (!out) return false;
    const bool written = std::fwrite(round_script, 1, sizeof round_script - 1, out) == sizeof round_script - 1;
    return std::fclose(out) == 0 && written;
}

}  // namespace
