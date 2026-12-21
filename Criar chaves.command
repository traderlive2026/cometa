#!/bin/bash
# Uma vez só: cria as chaves que assinam o app e as atualizações. Elas ficam SÓ neste Mac, em chaves/.
set -euo pipefail
cd "$(dirname "$0")"
if [ -e chaves/cometa.p12 ]; then echo "As chaves já existem em chaves/. Não vou trocar: sem elas, quem já instalou para de receber atualização."; exit 0; fi
K="/Applications/Android Studio.app/Contents/jbr/Contents/Home/bin/keytool"
[ -x "$K" ] || K="$(command -v keytool || true)"
[ -x "$K" ] || { echo "Não achei o Android Studio em Aplicativos."; exit 1; }
xcrun --find swift >/dev/null 2>&1 || { xcode-select --install; exit 1; }
umask 077; mkdir -p chaves
S="$(LC_ALL=C tr -dc 'A-Za-z0-9' < /dev/urandom | head -c 40 || true)"
printf %s "$S" > chaves/COMETA_SENHA.txt
COMETA_SENHA="$S" "$K" -genkeypair -keystore chaves/cometa.p12 -storetype PKCS12 -alias cometa -keyalg RSA -keysize 4096 \
  -validity 20000 -dname "CN=Cometa" -storepass:env COMETA_SENHA -keypass:env COMETA_SENHA
base64 -i chaves/cometa.p12 | tr -d '\n' > chaves/COMETA_KEYSTORE_BASE64.txt
cat > chaves/gerar.swift <<'SW'
import CryptoKit
import Foundation
let k = Curve25519.Signing.PrivateKey()
let der = Data([0x30,0x2e,0x02,0x01,0x00,0x30,0x05,0x06,0x03,0x2b,0x65,0x70,0x04,0x22,0x04,0x20]) + k.rawRepresentation
let pem = "-----BEGIN PRIVATE KEY-----\n" + der.base64EncodedString() + "\n-----END PRIVATE KEY-----\n"
try Data(pem.utf8).base64EncodedString().write(toFile: "chaves/COMETA_ASSINATURA_BASE64.txt", atomically: true, encoding: .utf8)
try k.publicKey.rawRepresentation.base64EncodedString().write(toFile: "chave-publica.txt", atomically: true, encoding: .utf8)
SW
xcrun swift chaves/gerar.swift; rm chaves/gerar.swift; chmod 600 chaves/*; chmod 644 chave-publica.txt
echo
echo "Chaves criadas em chaves/. Guarde uma cópia dessa pasta em lugar seguro e nunca mande para ninguém."
echo "No GitHub: Settings > Secrets and variables > Actions, crie um segredo para cada arquivo .txt, com o mesmo nome dele."
