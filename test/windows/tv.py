# Anuncia uma "TV" com outra implementação de mDNS, e confere se ela enxerga o Cometa do Windows.
import socket, time
from zeroconf import Zeroconf, ServiceInfo, ServiceBrowser
s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.connect(("224.0.0.251", 5353)); ip = s.getsockname()[0]
z = Zeroconf()
z.register_service(ServiceInfo("_cometa._tcp.local.", "Fire TV da sala._cometa._tcp.local.", addresses=[socket.inet_aton(ip)], port=9,
    properties={"id": "03" * 16, "nome": "Fire TV da sala", "tipo": "tv"}, server="firetv.local."))
seen = set()
class L:
    def add_service(self, zc, t, n):
        i = zc.get_service_info(t, n)
        if i and n not in seen:
            seen.add(n); print("outro mDNS viu:", n.split(".")[0], i.port, i.properties.get(b"tipo"), flush=True)
    update_service = remove_service = lambda *a: None
ServiceBrowser(z, "_cometa._tcp.local.", L())
time.sleep(110)
