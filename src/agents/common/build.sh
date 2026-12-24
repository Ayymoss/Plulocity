#!/bin/sh
# Builds one game's agent, inside the plulocity-re image, with src/agents as /work:
#   sh common/build.sh t4
set -e
cd "$(dirname "$0")/../$1"
i686-w64-mingw32-g++-posix -std=c++20 -O2 -Wall -Wextra -fno-omit-frame-pointer -msse2 -shared -static \
  -I . -I ../common -o plulocity-agent.dll agent.cpp -lws2_32
