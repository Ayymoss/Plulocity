#!/bin/bash
# Publishes the proxy with its bundled plugins to artifacts/proxy.
set -euo pipefail
cd "$(dirname "$0")/.."
rm -rf artifacts/proxy
dotnet publish src/Plulocity.Proxy -c Release -o artifacts/proxy --nologo -v quiet
cp LICENSE LICENSING.md deploy/healthcheck artifacts/proxy/; cp src/Plulocity.Api/LICENSE artifacts/proxy/LICENSE-MIT  # these belong with every copy
# For servers that ask the proxy for theirs:  docker build --target agents --output artifacts/agents .
[ ! -d artifacts/agents ] || cp -r artifacts/agents artifacts/proxy/agents
for plugin in plugins/*/; do
  name=$(basename "$plugin")
  dotnet publish "$plugin" -c Release -o "artifacts/proxy/plugins/$name" --nologo -v quiet
done
