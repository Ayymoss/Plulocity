// For games that have no folder of scripts that always run: the agent has the engine load those it was given along with
// the map's own, and starts them just before the game mode. So they take no mod, and nothing of the game's has to be replaced.
#pragma once
#include "given_scripts.h"

namespace {

// Loads a script by its name, such as "scripts/mine", and returns where its init() is, or 0 if it has none or is not there.
int (*find_init)(const char* script);
void (*run_init)(int at);

std::vector<int> inits;

// While the game loads its scripts.
void load_given_scripts() {
    inits.clear();
    for (const auto& [place, own] : own_scripts) {
        if (!own.runs) continue;
        // from behind "main/", without what kind of file it is
        const auto name = place.substr(place.find('/') + 1, place.rfind('.') - place.find('/') - 1);
        if (const int at = find_init(name.c_str())) inits.push_back(at);
        else host->log()->warn(("plulocity: " + place + " has no init() to run").c_str());
    }
}

// Once all are loaded, and before the game mode begins.
void start_given_scripts() { for (const int at : inits) run_init(at); }

}  // namespace
