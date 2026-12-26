# The proxy as an image:  docker build -t plulocity .
# Mount a folder with proxy.json and networks/ at /config. See docs/networks.md and deploy/demo.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN bash scripts/build.sh

FROM mcr.microsoft.com/dotnet/runtime:11.0
LABEL org.opencontainers.image.title="Plulocity" org.opencontainers.image.licenses="AGPL-3.0-or-later AND MIT"
COPY --from=build /src/artifacts/proxy /proxy
COPY --chmod=755 deploy/entrypoint /usr/local/bin/entrypoint
RUN mkdir /config && chown 1000:1000 /config
# As in the game servers' image, so that both can write to folders of the same owner.
USER 1000:1000
WORKDIR /proxy
VOLUME /config
HEALTHCHECK --interval=15s --timeout=5s --retries=3 --start-period=20s CMD ["bash", "/proxy/healthcheck", "/config/proxy.json"]
ENTRYPOINT ["entrypoint"]
