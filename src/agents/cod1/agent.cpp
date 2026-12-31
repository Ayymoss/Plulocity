// Plulocity agent for Call of Duty 1.5 servers.
#include "preloaded.h"

// After the one in there, by which the agent starts with the first map. If it cannot, the server would go on without.
__attribute__((constructor)) static void stop_if_not_in() {
    using engine::address::load_call;
    if (!engine::is_supported() || load_call + 5 + memory<std::int32_t>(load_call + 1) != reinterpret_cast<std::uintptr_t>(&on_load)) stop_if_behind_proxy(unsupported);
}
