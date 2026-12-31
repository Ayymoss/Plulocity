# The proxy as an image:  docker build -t plulocity .
# Mount a folder with proxy.json and networks/ at /config. See docs/networks.md and deploy/demo.
#
# It holds the agents of all games, as it gives servers theirs. Just those, as an image or as files:
#   docker build --target agents -t plulocity-agents .
#   docker build --target agents --output out .
# With its digest, as it also decides on the compilers: see tools/agent-builder/install. The same is in the Dockerfile there.
FROM debian:12-slim@sha256:8fc23199a66929a35c183c2592c022cd5a99f07fd512fc0e1b9cee4b7329fe2c AS agent-build
COPY tools/agent-builder /builder
RUN sh /builder/install
ARG AGENT_VERSION=dev
COPY src/agents /work
RUN set -e; mkdir /out; for game in t4mp t4sp t5mp t5sp t6mp t6zm iw5mp iw4x cod4x cod1 coduo cod2 cod2x boiii; do \
      sh /work/common/build.sh $game; mkdir /out/$game; mv /work/$game/*.dll /out/$game/ 2>/dev/null || mv /work/$game/*.so /out/$game/; done; \
    cp /work/common/README.txt /work/common/LICENSE /work/BUILDS /THIRD-PARTY-NOTICES.txt /out/; echo "$AGENT_VERSION" > /out/VERSION; \
    cd /out && find . -name '*.dll' -o -name '*.so' | sort | xargs sha256sum > SHA256SUMS && cat SHA256SUMS

FROM scratch AS agents
LABEL org.opencontainers.image.title="Plulocity agents" org.opencontainers.image.licenses="AGPL-3.0-or-later" org.opencontainers.image.source="https://github.com/Ayymoss/Plulocity"
COPY --from=agent-build /out /

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN CI=true bash scripts/build.sh

FROM mcr.microsoft.com/dotnet/runtime:11.0
LABEL org.opencontainers.image.title="Plulocity" org.opencontainers.image.licenses="AGPL-3.0-or-later AND MIT"
COPY --from=build /src/artifacts/proxy /proxy
COPY --from=agents / /proxy/agents
COPY --chmod=755 deploy/entrypoint deploy/control /usr/local/bin/
RUN mkdir /config && chown 1000:1000 /config
# As in the game servers' image, so that both can write to folders of the same owner.
USER 1000:1000
WORKDIR /proxy
VOLUME /config
HEALTHCHECK --interval=15s --timeout=5s --retries=3 --start-period=20s CMD ["bash", "/proxy/healthcheck", "/config/proxy.json"]
ENTRYPOINT ["entrypoint"]
