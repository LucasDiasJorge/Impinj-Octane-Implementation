#!/usr/bin/env bash
# Gera os pacotes de uma versão em platform/pacotes/, prontos para anexar a uma release.
#   ./release.sh 1.1.0
set -euo pipefail
cd "$(dirname "$0")"

version="${1:-}"
if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]]; then
  echo "Diga a versão, como em: ./release.sh 1.1.0" >&2
  exit 1
fi

work="$(mktemp -d)"
trap 'rm -rf "${work:?}"' EXIT

dotnet test tests/Rfid.Platform.Tests -p:SkipWeb=true --nologo

publish() { # projeto, sistemas
  local project="$1" runtime
  shift
  for runtime in "$@"; do
    dotnet publish "src/$project" -c Release -r "$runtime" -p:Version="$version" -o "$work/$project-$runtime" --nologo -v quiet
  done
}

publish Rfid.Platform.Host linux-x64 linux-arm64 win-x64
publish Rfid.Platform.Edge linux-x64 linux-arm64 linux-arm win-x64

cd pacotes
sha256sum "rfid-platform-$version-"*.zip "rfid-edge-$version-"*.zip | tee "SHA256SUMS-$version.txt"
