#!/usr/bin/env bash
# Isolated SDK package integration, without changing declared versions or starting/stopping the application.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SDK="${DOUGONG_SDK_PATH:-$(dirname "$ROOT")/dougong}"
VERSION="${DOUGONG_TASK_CONTEXT_PREVIEW_VERSION:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$SDK/Directory.Build.props" | head -1)}"
RUN="$(mktemp -d "${TMPDIR:-/tmp}/dougong-context-integration.XXXXXX")"
printf 'Integration artifacts and isolated NuGet cache: %s\n' "$RUN"
for package in Agent Kernel Ai Mcp Acp HostProtocol Hosting; do
  dotnet pack "$SDK/src/Dougong.$package" -c Release -p:Version="$VERSION" -o "$RUN/feed" --disable-build-servers -m:1 -p:UseSharedCompilation=false -v:q
done
# Reuse only third-party .nupkg archives as an offline feed, never a previously built Dougong preview.
python3 - "$RUN/dependencies" <<'PYDEPS'
import os, pathlib, sys
source = pathlib.Path(os.environ.get('NUGET_PACKAGES', pathlib.Path.home() / '.nuget/packages'))
target = pathlib.Path(sys.argv[1]); target.mkdir()
for package in source.rglob('*.nupkg'):
    if not package.name.lower().startswith('dougong.'):
        link = target / package.name
        if not link.exists(): link.symlink_to(package.resolve())
PYDEPS
cd "$ROOT"
dotnet restore DougongDesktop.slnx -p:DougongSdkPreviewVersion="$VERSION" --packages "$RUN/packages" -p:RestorePackagesPath="$RUN/packages" --source "$RUN/feed" --source "$RUN/dependencies" --disable-parallel --disable-build-servers -m:1 -v:q
dotnet build DougongDesktop.slnx --no-restore -p:RestorePackagesPath="$RUN/packages" -c Release -p:DougongSdkPreviewVersion="$VERSION" --disable-build-servers -m:1 -p:UseSharedCompilation=false -v:q
for suite in TaskContext TaskHandoff ProjectMemory; do
  dotnet "tests/DougongDesktop.$suite.Checks/bin/Release/net11.0/DougongDesktop.$suite.Checks.dll"
done
