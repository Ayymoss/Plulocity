// Plulocity agent for Black Ops multiplayer servers.
#include "startup.h"

namespace {

// Next to the plugins folder this DLL is in.
std::string shipped_online_file() {
    char path[MAX_PATH] = {};
    HMODULE self = nullptr;
    GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCSTR>(&shipped_online_file), &self);
    GetModuleFileNameA(self, path, sizeof path);
    std::string folder(path);
    for (int up = 0; up < 2; ++up) folder.erase(std::min(folder.find_last_of("\\/"), folder.size()));
    return folder + "\\storage\\demonware\\18301\\pub\\online_tu14_mp_english.wad";
}

// Gives the server the copy that came with Plutonium if it has not got one by itself.
void __cdecl provide_online_file() {
    static const DWORD first = GetTickCount();
    static bool tried;
    if (tried || engine::has_online_file() || GetTickCount() - first < 5000) return;
    tried = true;
    const HANDLE file = CreateFileA(shipped_online_file().c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    DWORD size = 0;
    if (file == INVALID_HANDLE_VALUE || !ReadFile(file, reinterpret_cast<void*>(engine::online_file), engine::online_file_size, &size, nullptr) || !size)
        host->log()->warn(("plulocity: no map can load without a valid key or " + shipped_online_file()).c_str());
    else {
        memory<bool>(engine::online_file_arrived) = true;
        host->log()->info("plulocity: using the online file that came with Plutonium");
    }
    if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
}

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        i->schedule()->on_frame(provide_online_file, 0);
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
