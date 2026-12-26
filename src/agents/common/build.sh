#!/bin/sh
# Builds one game's agent, inside the plulocity-build image (tools/agent-builder), with src/agents as /work:
#   sh common/build.sh t4mp
set -e
cd "$(dirname "$0")/../$1"
common="-std=c++20 -O2 -Wall -Wextra -fno-omit-frame-pointer -shared -I . -I ../common agent.cpp"
case $1 in
  cod4x) g++ -m32 -msse2 -fPIC -fvisibility=hidden -static-libstdc++ -static-libgcc -pthread $common -o plulocity-agent.so -ldl ;;
  iw4x) x86_64-w64-mingw32-g++-posix -static $common -o powrprof.dll agent.def -lws2_32 ;;
  boiii) x86_64-w64-mingw32-g++-posix -static $common -o plulocity-agent.dll -lws2_32 ;;
  *) i686-w64-mingw32-g++-posix -msse2 -static $common -o plulocity-agent.dll -lws2_32 ;;
esac
