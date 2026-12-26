# All agents, in an image with nothing else, for other images to copy from:
#   docker build -t plulocity-agents src/agents
#   COPY --from=ghcr.io/ayymoss/plulocity-agents / /somewhere/
# Or as files:  docker build --output out src/agents
FROM debian:12-slim AS build
RUN apt-get update && apt-get install -y --no-install-recommends g++-multilib libc6-dev-i386 g++-mingw-w64-i686-posix g++-mingw-w64-x86-64-posix && rm -rf /var/lib/apt/lists/*
ARG AGENT_VERSION=dev
COPY . /work
RUN set -e; mkdir /out; for game in t4mp t4sp t5mp t5sp t6mp t6zm iw5mp iw4x cod4x boiii; do \
      sh /work/common/build.sh $game; mkdir /out/$game; mv /work/$game/*.dll /out/$game/ 2>/dev/null || mv /work/$game/*.so /out/$game/; done; \
    cp /work/common/README.txt /work/common/LICENSE /work/BUILDS /out/; echo "$AGENT_VERSION" > /out/VERSION; \
    cd /out && find . -name '*.dll' -o -name '*.so' | sort | xargs sha256sum > SHA256SUMS && cat SHA256SUMS

FROM scratch
LABEL org.opencontainers.image.title="Plulocity agents" org.opencontainers.image.licenses="AGPL-3.0-or-later" org.opencontainers.image.source="https://github.com/Ayymoss/Plulocity"
COPY --from=build /out /
