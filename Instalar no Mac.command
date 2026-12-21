#!/bin/bash
# Dois cliques: monta o Cometa neste Mac, coloca em Aplicativos e abre.
cd "$(dirname "$0")"
if ! xcrun --find swiftc >/dev/null 2>&1; then
  echo "Faltam as ferramentas da Apple. Vai abrir a instalação; quando terminar, clique aqui de novo."
  xcode-select --install; exit 1
fi
set -o pipefail
if ! ./mac/montar.sh 2>&1 | tee mac/montar.log; then
  echo; echo "Não deu certo. O motivo ficou em mac/montar.log."; exit 1
fi
# Gera o Cometa.dmg nesta pasta (app + atalho para Aplicativos).
T="$(mktemp -d)"
cp -R mac/saida/Cometa.app "$T/" && ln -s /Applications "$T/Applications"
if hdiutil create -volname Cometa -srcfolder "$T" -ov -format UDZO Cometa.dmg >/dev/null; then echo "Cometa.dmg criado nesta pasta."; else echo "Não consegui criar o Cometa.dmg; a instalação continua."; fi
rm -rf "$T"
osascript -e 'tell application id "br.com.cometa.mac" to quit' >/dev/null 2>&1; pkill -x Cometa; sleep 1
rm -rf /Applications/Cometa.app && cp -R mac/saida/Cometa.app /Applications/ && open /Applications/Cometa.app
echo; echo "Pronto. O Cometa está na barra de menus, no alto da tela."
