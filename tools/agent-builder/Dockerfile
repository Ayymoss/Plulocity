# Builds any game's agent: 32- and 64-bit for Windows, and 32-bit for Linux.
#   docker build -t plulocity-build tools/agent-builder
FROM debian:12-slim
RUN apt-get update && apt-get install -y --no-install-recommends g++-multilib libc6-dev-i386 g++-mingw-w64-i686-posix g++-mingw-w64-x86-64-posix && rm -rf /var/lib/apt/lists/*
