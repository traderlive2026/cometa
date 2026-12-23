# Protocolo Cometa v1

O mesmo protocolo vale para Android, Mac e Windows. Quem é encontrado escuta, quem toca conecta. O computador escuta sempre e só procura com a janela **Dispositivos por perto** aberta; o Android faz os dois papéis só com o app na tela.

- **Descoberta:** mDNS, serviço `_cometa._tcp`, com TXT `id` (16 bytes em hex), `nome` `tipo` (`mac`, `pc`, `cel`, `tab`, `tv`; sem ele, `mac`), `so` (sistema), `v` (versão do Cometa) e, nos computadores, `navega=1` (deixa outro computador autorizado ver as pastas pessoais, sem as ocultas nem as do sistema). Operação 7 `{q, m?}`: busca em todas as pastas pelo nome; com `m`, só fotos e vídeos.
- **Transporte:** uma única conexão TCP na rede local, usada nos dois sentidos.
- **Quadro:** `u32` big-endian com o tamanho, depois o conteúdo.
- **Criptografia:** ECDH P-256 a cada conexão, HKDF-SHA256, HMAC-SHA256 e AES-256-GCM (acelerado pelo processador).

`h(x)` é SHA-256. `T` é a transcrição: `h(len(q1) q1 len(q2) q2 ...)` com `len` em `u32`.

## Autorizar (uma vez)
1. C→S `"PNT1" 01 idC[16] h(pkC nC)[32] nomeC`
2. S→C `pkS[65] nS[32] idS[16] nomeS`
3. C→S `pkC[65] nC[32]`
4. `chave = HKDF(ecdh, salt=T, "cometa par chave", 32)`; `codigo = HKDF(ecdh, salt=T, "cometa par codigo", 4) mod 1000000`
5. Os dois mostram o código de 6 números. A pessoa confirma nos dois lados.
6. Cada lado envia `01 HMAC(chave, "ok-s" | "ok-c" + T)`, ou `00` se recusou. Só então a chave é guardada.

O compromisso `h(pkC nC)` do passo 1 impede que alguém no meio procure chaves que deem o mesmo código.

## Conectar (aparelho já autorizado)
1. C→S `"PNT1" 02 idC[16] pkC[65] nC[32]`
2. S→C `pkS[65] nS[32] HMAC(chave, "s" T)`, com `T` sobre q1 e `pkS nS`. Aparelho desconhecido recebe `00`.
3. C→S `HMAC(chave, "c" T)`
4. Chaves da sessão: `HKDF(ecdh + chave, salt=T, "c2s" | "s2c", 32)`

Depois disso todo quadro é AES-256-GCM (texto cifrado + tag de 16), com nonce `00000000` + contador `u64` por sentido.

Um computador que vai até outro computador usa `03` no lugar de `02` (o resto é igual): a conexão serve só para entregar arquivos e não vira o “celular conectado” de quem recebe.

Para um computador ver a pasta Downloads do outro, quem conecta usa `04` (Windows) ou `05` (Mac). A conexão fica aberta, os dois podem PEDIR, e cada um responde só com o que está dentro da própria pasta Downloads: nada de `..`, ocultos ou atalhos. Operações: 1, 3 e 4. O que se solta numa pasta do outro vai com o nome `\u0001/pasta\u0001nome`. Se os dois clicarem ao mesmo tempo, fica a ligação iniciada por quem tem o menor `id`. Só se usa com quem anuncia `navega=1`.

## Mensagens
| Tipo | Conteúdo |
|---|---|
| 1 LOTE | `u32` quantidade, `u64` total de bytes |
| 2 INICIO | `u32` id, `i64` tamanho (-1 = desconhecido), nome UTF-8 (pastas com `/`) |
| 3 DADOS | `u32` id, bytes (até 256 KB) |
| 4 FIM | `u32` id, `u8` 0 = completo, 1 = falhou na origem |
| 5 RECEBIDO | `u32` id, `u8` 0 = gravado, 1 = erro |
| 6 CANCELAR | `u8` 1 = quem envia, 2 = quem recebe |
| 7 TCHAU | conexão encerrada de propósito |
| 8 PEDIR | computador → celular (ou computador ↔ computador): `u32` pedido, `u8` operação, JSON |
| 9 RESPOSTA | `u32` pedido, `u8` 0 = certo, 1 = falta liberar no celular, 2 = erro; conteúdo |
| 10 OLHE | o celular avisa que vale a pena pedir de novo |

Operações do PEDIR (caminhos relativos ao armazenamento comum): 1 abrir pasta `{p,o}`, 2 galeria `{o}`, 3 miniatura JPEG `{p,i,m,z}`,
4 puxar `{i:[{k,p}]}`, 5 apagar `{p:[...]}` (responde `{f:[índices que falharam]}`; vai para a Lixeira no computador e para a pasta "Lixeira do Cometa" no Android),
6 renomear `{p,n}`. Um nome que chega como `\u0001=pasta\u0001nome` (computador: `=/pasta`) toma o lugar do arquivo que já está lá, e o antigo vai para a lixeira: é a volta de um arquivo editado. O que foi puxado volta como um LOTE normal, com o nome `\u0001k\u0001nome` quando `k` > 0.
Na outra direção, `\u0001pasta\u0001nome` grava na pasta do celular que estava aberta. Quem não conhece um tipo o ignora.
