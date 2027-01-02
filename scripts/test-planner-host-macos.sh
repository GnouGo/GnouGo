#!/bin/sh
# Run from a checkout with the frozen pnpm dependencies installed.
set -eu
cd "$(dirname "$0")/.."
# macOS normally sets TMPDIR under the /var symlink. Grants reject links.
TMPDIR="$(cd -P "${TMPDIR:-/tmp}" && pwd -P)/"
export TMPDIR
project=tests/GnOuGo.Agent.Server.Tests
PLAYWRIGHT_MODULE_PATH="$PWD/$project/bin/Release/net11.0/tools/GnOuGo.Browser.Mcp/.playwright/package/index.mjs"
export PLAYWRIGHT_MODULE_PATH
pnpm --dir src/GnOuGo.Agent.Server/ClientApp run build
exec dotnet test "$project" -c Release -m:1 -warnaserror -p:SkipClientBuild=true "$@"
