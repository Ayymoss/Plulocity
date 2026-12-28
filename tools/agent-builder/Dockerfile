# Builds any game's agent: 32- and 64-bit for Windows, and 32-bit for Linux.
#   docker build -t plulocity-build tools/agent-builder
FROM debian:12-slim
COPY . /builder
RUN sh /builder/install
