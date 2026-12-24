#!/bin/sh
# Runs inside the plulocity-re image.
set -e
i686-w64-mingw32-g++-posix -std=c++20 -O2 -Wall -Wextra -fno-omit-frame-pointer -msse2 -shared -static \
  -o plulocity-agent.dll agent.cpp -lws2_32
i686-w64-mingw32-objdump -p plulocity-agent.dll | grep -A3 "Ordinal/Name" ; i686-w64-mingw32-objdump -p plulocity-agent.dll | grep "DLL Name"
