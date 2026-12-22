# Cometa

Manda arquivos entre Android e Mac pela rede local, direto, sem nuvem.

- `android/`: app Android em Kotlin, sem bibliotecas (cerca de 100 KB)
- `mac/`: app do Mac em Swift, sem bibliotecas
- `docs/PROTOCOLO.md`: a conversa entre os dois, base para a versão Windows
- `test/`: teste das duas pontas conversando
- `.github/workflows/lancar.yml`: monta, assina e publica cada versão

## Instalar
- **Mac:** dois cliques em `Instalar no Mac.command`.
- **Android:** abra o arquivo `Cometa-<versão>.apk` no celular.

## Lançar uma atualização para todo mundo
1. Os segredos da pasta `chaves/` precisam estar no GitHub (Settings > Secrets and variables > Actions).
2. Mude `versao=` em `android/gradle.properties` (por exemplo `0.2.0`) e envie para a `main`.

O GitHub monta tudo. No app, **Procurar atualização** baixa e instala a versão nova; nada é consultado sozinho. **O repositório precisa ser público** para os apps enxergarem as versões.

A pasta `chaves/` nunca vai para o GitHub. Sem ela não dá mais para atualizar quem já instalou: guarde uma cópia.

## Windows

Baixe o `Cometa-<versão>-windows.exe` na página de versões e abra. Ele se instala sozinho e fica perto do relógio.
Na primeira vez, o Windows pode avisar que o programa é de um autor desconhecido (**Mais informações > Executar assim mesmo**)
e perguntar sobre o firewall (**Permitir acesso**). Feito para Windows 10 e 11; não precisa instalar mais nada.
