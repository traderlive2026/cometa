import subprocess, time, re, os, sys, threading
OUT='/tmp/tv'; os.makedirs(OUT, exist_ok=True)
P='br.com.cometa.app'; fails=[]
def sh(*a): return subprocess.run(['adb', *a], capture_output=True, text=True, timeout=240).stdout
def log(*a): print(*a, flush=True)
def check(name, ok):
    log(('OK   ' if ok else 'FALHOU ') + name)
    if not ok: fails.append(name)
def shot(n):
    time.sleep(1.5)
    with open(f'{OUT}/{n}.png','wb') as f: f.write(subprocess.run(['adb','exec-out','screencap','-p'],capture_output=True).stdout)
def dump():
    sh('shell','uiautomator','dump','/sdcard/u.xml'); return sh('shell','cat','/sdcard/u.xml')
def find(pat, wait=20):
    end=time.time()+wait
    while True:
        for m in re.finditer(r'<node [^>]*>', dump()):
            n=m.group(0)
            if any(re.search(k+'="(?:'+pat+')"', n, re.I) for k in ('text','content-desc','resource-id')):
                b=list(map(int,re.findall(r'\d+', re.search(r'bounds="([^"]+)"',n).group(1))))
                return ((b[0]+b[2])//2, (b[1]+b[3])//2, n)
        if time.time()>end: return None
        time.sleep(1)
# Só o controle remoto, como numa TV de verdade: anda até o botão e aperta OK.
def key(k): sh('shell','input','keyevent',k); time.sleep(.6)
def focused(pat):
    f=find(pat,1)
    if not f: return False
    # O foco pode estar na linha em volta do texto (menus e perguntas do Android).
    for n in re.findall(r'<node [^>]*>', dump()):
        if 'focused="true"' in n or 'selected="true"' in n:
            b=list(map(int,re.findall(r'\d+', re.search(r'bounds="([^"]+)"',n).group(1))))
            if b[0]<=f[0]<=b[2] and b[1]<=f[1]<=b[3] and (b[3]-b[1])<300: return True
    return False
def walk(pat):
    for k in ['']+['DPAD_DOWN']*4+['DPAD_RIGHT']*2+['DPAD_LEFT']*2+['DPAD_UP']*6+['DPAD_RIGHT']*2+['DPAD_DOWN','DPAD_LEFT','DPAD_DOWN','DPAD_LEFT','DPAD_DOWN','DPAD_RIGHT']:
        if k: key('KEYCODE_'+k)
        if focused(pat): return True
    return False
def tap(pat, wait=20):
    f=find(pat,wait); check('apareceu '+pat, f is not None)
    if not f: return
    ok=walk(pat); check('controle remoto alcança '+pat, ok)
    if ok: key('KEYCODE_DPAD_CENTER')
    time.sleep(1); return f
def granted(): return bool(re.search(r'WRITE_EXTERNAL_STORAGE: granted=true', sh('shell','dumpsys','package',P)))
def open_app(): sh('shell','am','start','-n',P+'/.MainActivity'); time.sleep(4)

mobile, tv = sys.argv[1], sys.argv[2]
log('android', sh('shell','getprop','ro.build.version.release').strip())
log(sh('install', mobile).strip())
r=sh('install','-r',tv).strip(); check('pacote de TV instala por cima do comum', 'Success' in r)
check('mira o Android 10', 'targetSdk=29' in sh('shell','dumpsys','package',P))
check('permissao ainda nao dada', not granted())
open_app(); shot('01-aberto')

drv=subprocess.Popen(['java','-cp',os.environ['CP'],'br.com.cometa.app.Tv'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True)
said=[]
threading.Thread(target=lambda:[ (said.append(l.strip()), log('  computador:',l.strip())) for l in drv.stdout],daemon=True).start()
def cmd(c): drv.stdin.write(c+'\n'); drv.stdin.flush()
def heard(t, wait=40):
    end=time.time()+wait
    while time.time()<end:
        if any(x.startswith(t) for x in said): return True
        time.sleep(.3)
    return False
sh('forward','tcp:5000','tcp:47800')
cmd('parear'); check('codigo', heard('codigo'))
tap('É igual, autorizar'); check('autorizado', heard('autorizado true'))
cmd('ligar'); check('ligado', heard('ligado'))
find('Desligar'); shot('02-conectado')
sh('shell','input','keyevent','DPAD_RIGHT'); shot('03-foco-direita')
sh('shell','input','keyevent','DPAD_LEFT'); shot('04-foco-esquerda')
cmd('enviar recebido.bin'); check('envio para Downloads', heard('enviou 1 de 1'))
check('arquivo esta em Download', 'recebido.bin' in sh('shell','ls','/sdcard/Download'))
time.sleep(8)
tap('Arquivos'); check('lista mostra o arquivo', find('recebido.bin') is not None); shot('05-lista')
tap('Fechar')
cmd('pedir'); check('TV pede para liberar', find('Liberar') is not None); shot('06-pede-liberar')
check('Liberar ja comeca escolhido', focused('Liberar'))
key('KEYCODE_DPAD_CENTER'); time.sleep(3); shot('07-pergunta-do-android')
tap('.*permission_allow_button|Allow|Permitir',15); time.sleep(3)
check('permissao dada', granted()); shot('08-liberado')
cmd('pedir'); time.sleep(3); check('nao pede de novo', find('Liberar',1) is None)
cmd('enviar |DCIM|foto.bin'); time.sleep(5)
check('envio para a pasta aberta', 'foto.bin' in sh('shell','ls','/sdcard/DCIM'))
# Mexer nos arquivos pelo computador: voltar um arquivo editado, renomear e apagar.
def ls(p): return sh('shell',f'ls "{p}"').split('\n')
bin_='/sdcard/Lixeira do Cometa'
cmd('enviar |=DCIM|foto.bin'); time.sleep(5)
check('arquivo editado toma o lugar do antigo', 'foto.bin' in ls('/sdcard/DCIM') and 'foto (2).bin' not in ls('/sdcard/DCIM') and 'foto.bin' in ls(bin_))
cmd('op 6 {"p":"DCIM/foto.bin","n":"renomeado.bin"}'); time.sleep(3)
check('renomeia', 'renomeado.bin' in ls('/sdcard/DCIM') and 'foto.bin' not in ls('/sdcard/DCIM'))
cmd('op 5 {"p":["DCIM/renomeado.bin","","..",".."]}'); time.sleep(3)
check('apagar leva para a lixeira', 'renomeado.bin' not in ls('/sdcard/DCIM') and 'renomeado.bin' in ls(bin_))
check('nunca apaga o armazenamento inteiro', 'DCIM' in ls('/sdcard') and 'Download' in ls('/sdcard'))
# Segurar 2 segundos o aparelho conectado mostra as informações; toque curto não.
sh('shell','input','keyevent','HOME'); time.sleep(1); open_app()
c=find('Informações do aparelho',8); check('desenho do aparelho conectado na tela', c is not None)
if c:
    x,y=str(c[0]),str(c[1])
    sh('shell','input','tap',x,y); time.sleep(1); check('toque curto nao abre informacoes', find('[^"]*IP: [^"]*',2) is None)
    sh('shell','input','swipe',x,y,x,y,'2600'); time.sleep(1); check('segurar mostra o IP', find('[^"]*IP: [^"]*',8) is not None); shot('08b-informacoes')
    tap('Fechar')
cmd('sair'); time.sleep(2)
sh('shell','am','force-stop',P); open_app()
check('continua liberado depois de fechar', granted())
sh('reboot'); time.sleep(20); sh('wait-for-device')
for i in range(120):
    if sh('shell','getprop','sys.boot_completed').strip()=='1': break
    time.sleep(3)
time.sleep(15)
check('continua liberado depois de reiniciar a TV', granted())
sh('shell','input','keyevent','WAKEUP'); open_app(); shot('09-depois-de-reiniciar')
tap('Mais opções'); tap('Acesso do computador aos arquivos'); shot('10-ja-liberado')
check('nao pergunta de novo depois de liberado', find('.*permission_allow_button',3) is None)
check('sem queda', 'FATAL EXCEPTION' not in sh('logcat','-d','-b','crash'))
log(sh('logcat','-d','-b','crash')[-3000:])
log('FALHAS:', fails if fails else 'nenhuma')
