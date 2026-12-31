# Builds any game's agent: 32- and 64-bit for Windows, and 32-bit for Linux.
#   docker build -t plulocity-build tools/agent-builder
FROM debian:12-slim@sha256:8fc23199a66929a35c183c2592c022cd5a99f07fd512fc0e1b9cee4b7329fe2c
COPY . /builder
RUN sh /builder/install
