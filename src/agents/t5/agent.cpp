// Plulocity agent for Black Ops multiplayer servers.
#include "startup.h"

namespace {

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override { start(i); }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
