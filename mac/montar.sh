#!/bin/bash
# Monta o Cometa.app. Precisa só das ferramentas da Apple (xcode-select --install).
#   ./montar.sh             monta para este Mac
#   ./montar.sh universal   monta para Apple Silicon e Intel
set -euo pipefail
cd "$(dirname "$0")"
VERSAO="${VERSAO:-$(sed -n 's/^versao=//p' ../android/gradle.properties)}"
REPO="${REPO:-$(sed -n 's/^repo=//p' ../android/gradle.properties)}"
CHAVE="$(cat ../chave-publica.txt 2>/dev/null || true)"
A=saida/Cometa.app/Contents
rm -rf saida && mkdir -p $A/MacOS $A/Resources
[ "${1:-}" = universal ] && ARCOS="arm64 x86_64" || ARCOS="$(uname -m)"
for a in $ARCOS; do
  xcrun swiftc -swift-version 5 -O -wmo -gnone -target "$a-apple-macos13.0" Sources/*.swift -o "saida/$a"
done
lipo -create $(for a in $ARCOS; do echo "saida/$a"; done) -output $A/MacOS/Cometa
strip -x $A/MacOS/Cometa
sed -e "s|@VERSAO@|$VERSAO|g" -e "s|@REPO@|$REPO|g" -e "s|@CHAVE@|$CHAVE|g" Info.plist > $A/Info.plist
cp AppIcon.icns $A/Resources/
codesign --force --sign - saida/Cometa.app
(cd saida && ditto -c -k --keepParent Cometa.app "Cometa-$VERSAO-mac.zip")
du -sh saida/Cometa.app
