// Players who are moved to a map or mod that their game does not have. In the games from Call of Duty to Call of Duty 4 it stays
// connected and gets the files first, from the server or from where that sends it. Then it asks for the map again.
#pragma once
#include <cstdlib>

#include "commands.h"

namespace {

// With this, a server that sends players elsewhere for its files has them leave meanwhile. They come back by themselves, but as
// anyone who joins: on the network's default server. So they stay.
void keep_those_who_download() {
    constexpr const char* setting = "sv_wwwDlDisconnected";
    if (!std::atoi(engine::dvar_text(setting))) return;
    console::execute((std::string("set ") + setting + " 0").c_str());
    host->log()->info("plulocity: sv_wwwDlDisconnected is 0 now, or players who are moved here and have to download first would end up on the default server");
}

void offer_downloads() {
    static const auto take = requests["import"];
    requests["import"] = [](const request& r) { keep_those_who_download(); return take(r); };
    // The proxy asks this before every move, also of those who then log in here instead of being handed over.
    static const auto about = requests["arrival"];
    requests["arrival"] = [](const request& r) { keep_those_who_download(); return about(r); };
}

}  // namespace
