#!/bin/bash
# Publishes the proxy with its bundled plugins to artifacts/proxy.
set -euo pipefail
cd "$(dirname "$0")/.."
rm -rf artifacts/proxy
dotnet publish src/Plulocity.Proxy -c Release -o artifacts/proxy --nologo -v quiet
cp LICENSE LICENSING.md deploy/healthcheck deploy/control artifacts/proxy/; cp src/Plulocity.Api/LICENSE artifacts/proxy/LICENSE-MIT  # these belong with every copy

# The licences of the packages in it. One that is new here stops the build until its text is in licences/, too.
packages=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //' | tr '\\' /)
shipped=$(sed -n 's/^ *"path": "\(.*\)".*/\1/p' artifacts/proxy/Plulocity.Proxy.deps.json)
new=$(grep -Ev '^(google\.protobuf|microsoft\.(codeanalysis|extensions)(\.[a-z]+)*|system\.diagnostics\.eventlog)/' <<< "$shipped" || true)
[ -z "$new" ] || { echo "no licence in licences/ for: $new" >&2; exit 1; }
{
  echo "Works of others in this copy of Plulocity's proxy, with their licences. Those in the agents are in agents/THIRD-PARTY-NOTICES.txt."
  printf '\n=== Protocol Buffers for .NET ===\n\n'; grep '^google' <<< "$shipped"; echo; cat licences/protobuf.txt
  printf '\n=== .NET, with its compiler and libraries ===\n\n'; grep -v '^google' <<< "$shipped"; echo "the program's host and the code generators in generators/, from the .NET SDK"; echo; cat licences/dotnet.txt
  printf '\n=== What .NET says about works of others in it ===\n\n'; cat "$packages/$(grep '^microsoft.extensions.hosting/' <<< "$shipped")/THIRD-PARTY-NOTICES.TXT"
} | tr -d '\r' > artifacts/proxy/THIRD-PARTY-NOTICES.txt
# For servers that ask the proxy for theirs:  docker build --target agents --output artifacts/agents .
[ ! -d artifacts/agents ] || cp -r artifacts/agents artifacts/proxy/agents
for plugin in plugins/*/; do
  name=$(basename "$plugin")
  dotnet publish "$plugin" -c Release -o "artifacts/proxy/plugins/$name" --nologo -v quiet
done
