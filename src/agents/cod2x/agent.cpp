// Plulocity agent for CoD2x servers.
#include "../cod2/preloaded.h"

// After the one in there, by which the agent starts with the game. If it cannot, the server would go on without.
__attribute__((constructor)) static void stop_if_not_in() {
    if (!engine::init_before) stop_if_behind_proxy(unsupported);
}
