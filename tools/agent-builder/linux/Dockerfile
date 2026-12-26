# Builds agents for games whose servers run on Linux. They are 32-bit.
FROM debian:12-slim
RUN apt-get update && apt-get install -y --no-install-recommends g++-multilib libc6-dev-i386 && rm -rf /var/lib/apt/lists/*
