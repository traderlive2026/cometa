#!/bin/bash
# Testa o núcleo Android (JVM) conversando com o núcleo do Mac (Swift). $1 = programa do servidor
set -e; cd "$(dirname "$0")"; W=$(mktemp -d); mkdir -p $W/mac $W/cel "$W/origem/pasta/dentro"
head -c 7340033 /dev/urandom > "$W/origem/foto ção.jpg"; echo oi > $W/origem/pasta/dentro/a.txt; head -c 300000 /dev/urandom > $W/origem/pasta/b.bin
"$1" $W/mac "$W/origem/foto ção.jpg" $W/origem/pasta > $W/log & S=$!; trap "kill $S" EXIT; sleep 1
JAVA_TOOL_OPTIONS= jvm/build/install/teste/bin/teste $W/cel "$W/origem/foto ção.jpg" $W/origem/pasta/b.bin
cmp "$W/origem/foto ção.jpg" "$W/mac/enviados/foto ção.jpg" && diff -r $W/origem/pasta $W/cel/pasta && echo "OK    arquivos idênticos nos dois sentidos"
[ $(stat -c %s $W/mac/grande.bin) = 2147483648 ] && echo "OK    2 GB completos"; [ -e $W/mac/cancelado.bin ] && echo FALHA
[ -z "$(find $W/mac -name '.cometa-*')" ] && echo "OK    sem restos de arquivos parciais"; head -5 $W/log; rm -rf $W
