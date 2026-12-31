#!/bin/sh
# Builds one game's agent, inside the plulocity-build image (tools/agent-builder), with src/agents as /work:
#   [AGENT_VERSION=1.0.0] sh common/build.sh t4mp
# The same source gives the same file, so anyone can check a published one. All of them at once: ../../Dockerfile.
set -e
game=$1; version=${AGENT_VERSION:-dev}
cd "$(dirname "$0")/../$game"
common="-std=c++20 -O2 -Wall -Wextra -fno-omit-frame-pointer -shared -DAGENT_VERSION=$version -I . -I ../common -isystem /mbedtls/include -DMBEDTLS_CONFIG_FILE=<mbedtls_config.h> -ffunction-sections -fdata-sections -Wl,--gc-sections agent.cpp"
windows() {
  kind=$1; out=$2; shift 2
  case $kind in x86_64*) bits=windows64 ;; *) bits=windows32 ;; esac
  "$kind-windres" --codepage=65001 -DGAME="$game" -DAGENT_VERSION="$version" ../common/version.rc -O coff -o /tmp/version-$game.o
  "$kind-g++-posix" -s -static $common /tmp/version-$game.o "$@" -o "$out" /mbedtls/$bits.a -lbcrypt -lws2_32 -Wl,--no-insert-timestamp
}
# The 32-bit games align their stack to 4 bytes only, and our functions are called from theirs.
old="-msse2 -mstackrealign"
case $game in
  cod1|coduo|cod2|cod2x) g++ -m32 $old -fPIC -fvisibility=hidden -static-libstdc++ -static-libgcc -Wl,--version-script=../common/private.map -pthread $common -o plulocity-agent.so /mbedtls/linux32.a -ldl ;;
  cod4x) g++ -m32 $old -fPIC -fvisibility=hidden -static-libstdc++ -static-libgcc -pthread $common -o plulocity-agent.so /mbedtls/linux32.a -ldl ;;
  iw4x) windows x86_64-w64-mingw32 powrprof.dll agent.def ;;
  boiii) windows x86_64-w64-mingw32 plulocity-agent.dll ;;
  *) windows i686-w64-mingw32 plulocity-agent.dll $old ;;
esac
# Which one it is, for restart.h and the proxy: the SHA-256 of the file as it is now, written over the zeros in it.
for file in plulocity-agent.dll plulocity-agent.so powrprof.dll; do
  [ -f $file ] || continue
  mark='plulocity tells that it runs, plulocity build '
  at=$(LC_ALL=C grep -abo "${mark}0\{64\}" $file | cut -d: -f1)
  [ "$(echo "$at" | wc -w)" = 1 ] || { echo "error: $file has to have one place for its build, after what restart.h says there" >&2; exit 1; }
  sha256sum $file | cut -c1-64 | tr -d '\n' | dd of=$file bs=1 seek=$((at + ${#mark})) conv=notrunc status=none
done
