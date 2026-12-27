#!/usr/bin/env bash
# Validation sur émulateur neuf uniquement : jamais le paquet d'une école.
set -euo pipefail
apk="${1:?APK de validation requis}"
output="${2:?Dossier de résultats requis}"
package=com.jpservices.scolia.nativevalidation
mkdir -p "$output"
rm -f "$output/resultat.json"
test "$(adb shell getprop ro.build.version.sdk | tr -d '\r')" = 36
# Contrôler le manifeste compilé : stopWithTask absent vaut false par défaut Android.
aapt="$(find "$ANDROID_HOME/build-tools" -name aapt -type f | sort -V | tail -1)"
"$aapt" dump xmltree "$apk" AndroidManifest.xml > "$output/manifeste-apk.txt"
python3 - "$output/manifeste-apk.txt" <<'PYMANIFEST'
import re, sys
manifest=open(sys.argv[1]).read()
services=re.split(r'(?m)^\s*E: ',manifest)
server=next(part for part in services if part.startswith('service ') and
            'com.jpservices.scolia.ServeurScolia' in part)
flag=next((line for line in server.splitlines() if 'android:stopWithTask' in line),None)
assert flag is None or flag.strip().endswith('(type 0x12)0x0'), flag
assert 'android.permission.REQUEST_IGNORE_BATTERY_OPTIMIZATIONS' in manifest
print('Manifeste APK : service conservé au retrait de tâche (stopWithTask false) et demande batterie déclarée.')
PYMANIFEST
adb install -r "$apk"
adb shell pm grant "$package" android.permission.POST_NOTIFICATIONS
adb logcat -c
trap 'adb logcat -d -s AndroidRuntime:V ActivityManager:I ActivityTaskManager:I DOTNET:V SCOLIA:V SCOLIA-Startup:V > "$output/logcat.txt" || true' EXIT
component="$(adb shell cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.LAUNCHER "$package" | tr -d '\r' | tail -1)"
[[ "$component" == "$package"/* ]]
# Ne jamais confondre le logo de démarrage avec une page réellement utilisable.
wait_for_connection() {
  local label="$1" found=0
  for attempt in $(seq 1 25); do
    sleep 1
    adb shell uiautomator dump /sdcard/scolia-ready.xml >/dev/null 2>&1 || continue
    adb pull /sdcard/scolia-ready.xml "$output/$label.xml" >/dev/null 2>&1 || continue
    if python3 - "$output/$label.xml" <<'PY'
import sys, xml.etree.ElementTree as ET
nodes = list(ET.parse(sys.argv[1]).getroot().iter("node"))
assert any(n.get("resource-id") == "CompactRoot" for n in nodes)
assert any(n.get("text") == "Scanner le code QR de jumelage" and n.get("enabled") == "true" for n in nodes)
PY
    then found=1; break; fi
  done
  test "$found" = 1
}

# Un arbre d'accessibilité valide ne garantit pas que le GPU a dessiné la page.
# Contrôler la capture elle-même, sans dépendance Python extérieure.
capture_rendered() {
  local label="$1" mode="$2" found=0 stable=0
  for attempt in $(seq 1 18); do
    sleep 1
    adb exec-out screencap -p > "$output/$label.png"
    if python3 - "$output/$label.png" "$mode" <<'PY'
import struct, sys, zlib
from pathlib import Path
p, mode = sys.argv[1:3]
data = Path(p).read_bytes()
assert data[:8] == b'\x89PNG\r\n\x1a\n'
w,h,depth,kind,compression,filter_method,interlace = struct.unpack('>IIBBBBB',data[16:29])
assert (depth,kind,compression,filter_method,interlace) in [(8,2,0,0,0),(8,6,0,0,0)]
bpp = 4 if kind == 6 else 3
pos=8; chunks=[]
while pos+12 <= len(data):
    n=struct.unpack_from('>I',data,pos)[0]
    if data[pos+4:pos+8]==b'IDAT': chunks.append(data[pos+8:pos+8+n])
    pos+=12+n
raw=zlib.decompress(b''.join(chunks)); stride=w*bpp
assert len(raw)==h*(stride+1)
def paeth(a,b,c):
    p=a+b-c; da,db,dc=abs(p-a),abs(p-b),abs(p-c)
    return a if da<=db and da<=dc else b if db<=dc else c
prev=bytearray(stride); dark=light=blue=total=0
for y in range(h):
    start=y*(stride+1); f=raw[start]; row=bytearray(raw[start+1:start+1+stride]); assert f in range(5)
    for i in range(stride):
        a=row[i-bpp] if i>=bpp else 0; b=prev[i]; c=prev[i-bpp] if i>=bpp else 0
        row[i]=(row[i]+(0 if f==0 else a if f==1 else b if f==2 else (a+b)//2 if f==3 else paeth(a,b,c)))&255
    prev=row
    if h*.12<=y<h*.85 and y%3==0:
        for x in range(int(w*.08),int(w*.92),3):
            r,g,b=row[x*bpp:x*bpp+3]; lum=(54*r+183*g+19*b)//256
            dark+=lum<75; light+=lum>180; blue+=b>r+35 and b>g+20; total+=1
assert total>0
print(f'{p}: dark={dark/total:.3f}, light={light/total:.3f}, blue={blue/total:.3f}')
# Le bouton QR occupe plus de 10 % de cette zone sur les captures utilisables.
# Un logo en fondu peut dépasser 0,3 %, mais ne doit pas valider la page.
assert blue/total>.04, 'Action button not fully rendered'
if mode=='yes': assert dark/total>.45, 'Dark theme not rendered'
if mode=='no': assert light/total>.45, 'Light theme not rendered'
PY
    then
      stable=$((stable+1))
      if [[ "$stable" -ge 2 ]]; then found=1; break; fi
    else
      stable=0
    fi
  done
  test "$found" = 1
}

# Mesure du temps réel de bout en bout : lancement ADB puis deux captures
# stables de l'écran utilisable. Cette borne haute inclut le coût de l'outil.
printf 'scenario\tandroid_launch_ms\tverified_render_upper_bound_ms\n' > "$output/launch-timings.tsv"
start_measured() {
  launch_label="$1"; launch_started="$(date +%s%3N)"
  adb shell am start -W -n "$component" | tee "$output/launch-$launch_label.txt"
}
finish_measured() {
  local elapsed="$(( $(date +%s%3N) - launch_started ))" system_time
  system_time="$(sed -n 's/^TotalTime: *//p' "$output/launch-$launch_label.txt" | tr -d '\r' | tail -1)"
  printf '%s\t%s\t%s\n' "$launch_label" "${system_time:-non-disponible}" "$elapsed" | tee -a "$output/launch-timings.tsv"
  adb logcat -d -s SCOLIA-Startup:I > "$output/launch-$launch_label-phases.txt"
}
start_measured cold-chooser
adb exec-out screencap -p > "$output/lancement-neutre.png"
sleep 0.35
adb exec-out screencap -p > "$output/chargement.png"
wait_for_connection ouverture
pid="$(adb shell pidof "$package" | tr -d '\r ')"
test -n "$pid"
capture_rendered ouverture any
finish_measured
size="$(adb shell wm size | tr -d '\r' | sed -n 's/.*size: \([0-9]*\)x\([0-9]*\).*/\1 \2/p' | tail -1)"
read -r width height <<< "$size"
test "$width" -gt 0 && test "$height" -gt 0
# Les gestes sont exercés sur le premier écran, avec les animations système actives.
adb shell input swipe "$((width/2))" "$((height*3/4))" "$((width/2))" "$((height/3))" 350
adb shell input swipe "$((width/2))" "$((height/3))" "$((width/2))" "$((height*3/4))" 350
sleep 2
test "$(adb shell pidof "$package" | tr -d '\r ')" = "$pid"
adb exec-out screencap -p > "$output/apres-gestes.png"
adb shell input keyevent KEYCODE_HOME
sleep 2
start_measured warm-resume
sleep 3
test "$(adb shell pidof "$package" | tr -d '\r ')" = "$pid"
adb shell dumpsys activity activities > "$output/activites.txt"
grep -E '(mResumedActivity|topResumedActivity)' "$output/activites.txt" | grep -F "$package"
wait_for_connection reprise
test "$(adb shell pidof "$package" | tr -d '\r ')" = "$pid"
capture_rendered reprise any
finish_measured
echo 'SCOLIA native : démarrage, gestes et reprise utilisable validés sur Android 16.'

dump_update() {
  adb shell rm -f /sdcard/scolia-update.xml &&
    adb shell uiautomator dump /sdcard/scolia-update.xml >/dev/null 2>&1 &&
    adb pull /sdcard/scolia-update.xml "$output/$1.xml" >/dev/null 2>&1
}

# Exercer aussi un onglet Avalonia de l'application, en plus des boutons Android de mise à jour.
read -r tab_x tab_y <<< "$(python3 - "$output/reprise.xml" <<'PY'
import re, sys, xml.etree.ElementTree as ET
tab = next(n for n in ET.parse(sys.argv[1]).iter('node') if n.get('resource-id') == 'TabCode')
x1, y1, x2, y2 = map(int, re.findall(r'\d+', tab.get('bounds')))
print((x1 + x2) // 2, (y1 + y2) // 2)
PY
)"
adb shell input mouse motionevent MOVE "$tab_x" "$tab_y"
wait_for_connection navigation-survol
adb shell input swipe "$tab_x" "$tab_y" "$tab_x" "$((height/2))" 350
wait_for_connection navigation-glissement
adb shell input tap "$tab_x" "$tab_y"
found=0
for attempt in $(seq 1 12); do
  sleep 1
  if dump_update navigation-clic && grep -q 'resource-id="ImportQrButton"' "$output/navigation-clic.xml"; then
    found=1; break
  fi
done
test "$found" = 1
adb exec-out screencap -p > "$output/navigation-clic.png"
echo 'Onglet de jumelage : ouverture au clic confirmé après un survol et un geste annulé.'

# Le compte central reste dans la même activité, depuis le jumelage.
read -r central_x central_y <<< "$(python3 - "$output/navigation-clic.xml" <<'PY'
import re, sys, xml.etree.ElementTree as ET
button = next(n for n in ET.parse(sys.argv[1]).iter('node') if n.get('resource-id') == 'OpenSharedSchoolCompact')
x1, y1, x2, y2 = map(int, re.findall(r'\d+', button.get('bounds')))
print((x1 + x2) // 2, (y1 + y2) // 2)
PY
)"
adb shell input tap "$central_x" "$central_y"
found=0
for attempt in $(seq 1 12); do
  sleep 1
  if dump_update compte-central &&
     grep -q 'text="SCOLIA central"' "$output/compte-central.xml" &&
     grep -q 'Identifiant de l’établissement' "$output/compte-central.xml"; then
    found=1; break
  fi
done
test "$found" = 1
adb shell dumpsys window > "$output/fenetres-compte-central.txt"
grep 'mCurrentFocus=' "$output/fenetres-compte-central.txt" | grep -F "$package"
adb exec-out screencap -p > "$output/compte-central.png"

# Variantes système : mêmes données de validation, sans toucher au paquet officiel.
# Les captures attestent de l'affichage réel ; elles ne prouvent pas à elles seules la conformité visuelle.
for mode in yes no; do
  adb shell cmd uimode night "$mode"
  adb shell am force-stop "$package"
  start_measured "cold-theme-$mode"
  wait_for_connection "theme-$mode"
  test -n "$(adb shell pidof "$package" | tr -d '\r ')"
  capture_rendered "theme-$mode" "$mode"
  finish_measured
done
adb shell cmd uimode night auto
adb shell settings put system font_scale 1.3
adb shell wm size 720x1440
adb shell wm density 360
adb shell am force-stop "$package"
adb shell am start -W -n "$component"
wait_for_connection compact-grands-textes
test -n "$(adb shell pidof "$package" | tr -d '\r ')"
capture_rendered compact-grands-textes any
adb shell settings put system font_scale 1.0
adb shell wm size reset
adb shell wm density reset
# Un appareil vierge sans Internet ni Wi-Fi doit montrer les mêmes commandes
# utilisables sans attendre une découverte réseau. Ne pas simuler une session.
adb shell svc wifi disable
adb shell svc data disable
adb shell am force-stop "$package"
start_measured cold-offline-chooser
wait_for_connection hors-ligne-demarrage
capture_rendered hors-ligne-demarrage any
finish_measured
adb shell svc wifi enable
adb shell svc data enable

# Les décisions gardent leur carte. Le transfert a sa ligne et sa légende séparées.
for scenario in available downloading waiting ready failure downloading-large ready-large downloading-dark ready-dark; do
  stage="${scenario%%-*}"
  if [[ "$scenario" == downloading-dark ]]; then
    adb shell cmd uimode night yes
    adb shell settings put system font_scale 1.0
    adb shell wm size reset
    adb shell wm density reset
    height="$(adb shell wm size | tr -d '\r' | sed -n 's/.*size: [0-9]*x\([0-9]*\)/\1/p' | tail -1)"
  elif [[ "$scenario" == downloading-large ]]; then
    adb shell settings put system font_scale 1.6
    adb shell wm size 720x1440
    adb shell wm density 360
    height=1440
  fi
  if [[ "$scenario" == downloading-large || "$scenario" == downloading-dark ]]; then
    # Un changement de densité ou de police peut recréer l’activité.
    # Attendre le nouvel écran avant d’envoyer l’intention de validation.
    adb shell am force-stop "$package"
    adb shell am start -W -n "$component"
    wait_for_connection "configuration-$scenario"
  fi
  adb shell am start -W --activity-single-top -n "$component" --es scolia-validation-update "$stage"
  found=0
  for attempt in $(seq 1 16); do
    sleep 1
    dump_update "maj-$scenario" || continue
    if python3 - "$output/maj-$scenario.xml" "$height" "$stage" <<'PY'
import sys,re,xml.etree.ElementTree as ET
nodes=list(ET.parse(sys.argv[1]).getroot().iter('node'))
card=next((n for n in nodes if n.get('content-desc')=='Barre de mise à jour SCOLIA'),None)
line=next((n for n in nodes if n.get('content-desc')=='Progression de la mise à jour SCOLIA'),None)
height=int(sys.argv[2])
if sys.argv[3] in ('downloading','waiting'):
    assert line is not None and card is None
    x1,y1,x2,y2=map(int,re.findall(r'\d+',line.get('bounds')))
    assert y1 > height*.82 and 0 < y2-y1 < height*.10,(x1,y1,x2,y2,height)
    progress=next(n for n in nodes if n.get('class')=='android.widget.ProgressBar' and '33 %' in n.get('content-desc',''))
    bx1,by1,bx2,by2=map(int,re.findall(r'\d+',progress.get('bounds')))
    assert x1<=bx1<bx2<=x2 and y1<=by1<by2<=y2 and by2-by1 < height*.02
    expected='En attente du Wi-Fi' if sys.argv[3]=='waiting' else 'Téléchargement'
    labels=[n for n in nodes if n.get('class')=='android.widget.TextView']
    for value in (expected,'33 %'):
        label=next(n for n in labels if n.get('text')==value)
        tx1,ty1,tx2,ty2=map(int,re.findall(r'\d+',label.get('bounds')))
        assert x1<=tx1<tx2<=x2 and y1<=ty1<ty2<=by1,(value,label.attrib)
    setup_button=next(n for n in nodes if n.get('text','').startswith('Configurer ce téléphone comme serveur'))
    button_bottom=int(re.findall(r'\d+',setup_button.get('bounds'))[-1])
    assert y1 >= button_bottom,(button_bottom,line.get('bounds'))
    assert not any(n.get('clickable')=='true' or n.get('class')=='android.widget.Button' for n in line.iter('node'))
    assert any('33 %' in n.get('content-desc','') for n in line.iter('node'))
    print('Ligne et légende hors carte :',line.get('bounds'))
else:
    assert card is not None and line is None
    x1,y1,x2,y2=map(int,re.findall(r'\d+',card.get('bounds')))
    assert y1 > height*.5 and 0 < y2-y1 < height*.45,(x1,y1,x2,y2,height)
    for button in (n for n in card.iter('node') if n.get('class')=='android.widget.Button'):
        bx1,by1,bx2,by2=map(int,re.findall(r'\d+',button.get('bounds')))
        assert x1<=bx1<bx2<=x2 and y1<=by1<by2<=y2,button.attrib
    print('Carte de décision en bas :',card.get('bounds'))
PY
    then found=1; break; fi
  done
  adb exec-out screencap -p > "$output/maj-$scenario.png"
  if [[ "$found" != 1 ]]; then
    echo "La vue de mise à jour attendue n’a pas été relevée pour $scenario." >&2
    exit 1
  fi
  adb shell dumpsys window > "$output/fenetres-$scenario.txt"
  grep 'mCurrentFocus=' "$output/fenetres-$scenario.txt" | grep -F "$package"
done
adb shell cmd uimode night auto
# Repartir du panneau disponible. Un déplacement du pointeur et un glissement
# hors du bouton doivent laisser le téléchargement inactif.
adb shell am start -W --activity-single-top -n "$component" --es scolia-validation-update available

for attempt in $(seq 1 16); do
  sleep 1
  dump_update maj-avant-clic && grep -q 'text="Télécharger"' "$output/maj-avant-clic.xml" && break
done
read -r button_x button_y <<< "$(python3 - "$output/maj-avant-clic.xml" <<'PY'
import re, sys, xml.etree.ElementTree as ET
button = next(node for node in ET.parse(sys.argv[1]).iter('node') if node.get('text') == 'Télécharger')
assert button.get('focusable') == 'true', button.attrib
x1, y1, x2, y2 = map(int, re.findall(r'\d+', button.get('bounds')))
print((x1 + x2) // 2, (y1 + y2) // 2)
PY
)"
adb shell input mouse motionevent MOVE "$button_x" "$button_y"
dump_update maj-survol
grep -q 'text="Télécharger"' "$output/maj-survol.xml"
# Rester dans la fenêtre : un glissement vertical depuis le bord inférieur
# peut être capté par la navigation gestuelle d’Android.
adb shell input swipe "$button_x" "$button_y" "$((button_x / 3))" "$button_y" 350
dump_update maj-geste-annule
grep -q 'text="Télécharger"' "$output/maj-geste-annule.xml"
adb shell input tap "$button_x" "$button_y"
for attempt in $(seq 1 12); do
  sleep 1
  dump_update maj-clic-confirme && grep -q 'content-desc="Progression de la mise à jour SCOLIA"' "$output/maj-clic-confirme.xml" && break
done
grep -q 'content-desc="Progression de la mise à jour SCOLIA"' "$output/maj-clic-confirme.xml"
adb exec-out screencap -p > "$output/maj-clic-confirme.png"
if grep -q 'content-desc="Barre de mise à jour SCOLIA"' "$output/maj-clic-confirme.xml"; then
  echo 'Une carte de décision recouvre la ligne de téléchargement.' >&2
  exit 1
fi
echo 'Un clic confirmé affiche la ligne hors carte. Un glissement hors du bouton ne lance rien.'
echo 'Mises à jour : téléchargement, attente, confirmation et échec validés en tailles et thèmes adaptés.'
# Refuser les captures tronquées ou corrompues, y compris celles des variantes de thème.
python3 - "$output" <<'PY'
import pathlib, struct, sys, zlib
files = list(pathlib.Path(sys.argv[1]).glob("*.png"))
assert len(files) >= 12, len(files)
for path in files:
    data = path.read_bytes()
    assert data[:8] == b"\x89PNG\r\n\x1a\n", path
    pos, ended = 8, False
    while pos + 12 <= len(data):
        length = struct.unpack_from(">I", data, pos)[0]
        end = pos + 12 + length
        assert end <= len(data), path
        body = data[pos + 4:end - 4]
        assert zlib.crc32(body) == struct.unpack_from(">I", data, end - 4)[0], path
        if body[:4] == b"IEND":
            ended = True
            assert end == len(data), path
            break
        pos = end
    assert ended, path
print(f"{len(files)} captures PNG intègres.")
PY

# Hébergement réel, sur le même paquet jetable uniquement. En plus de
# adb forward (dépannage), interroger l'adresse non-loopback du réseau
# émulé depuis un autre UID (shell), et la redirection NAT du routeur virtuel.
# Aucun de ces mécanismes ne reproduit la radio et la surcouche d'un téléphone.
# Ne pas accorder d'exemption préalablement : observer le dialogue système
# déclenché par l'application lors du choix serveur (émulateur jetable).
adb shell dumpsys deviceidle whitelist -"$package" >/dev/null
if adb shell dumpsys deviceidle whitelist | grep -Fq "user,$package,"; then
  echo 'Exemption batterie déjà accordée, demande impossible à tester.' >&2; exit 1
fi
adb shell am force-stop "$package"
adb shell am start -W -n "$component"
wait_for_connection serveur-choix
read -r host_x host_y <<< "$(python3 - "$output/serveur-choix.xml" <<'PYHOST'
import re, sys, xml.etree.ElementTree as ET
node = next(n for n in ET.parse(sys.argv[1]).iter('node')
            if n.get('text','').startswith('Configurer ce téléphone comme serveur'))
x1,y1,x2,y2=map(int,re.findall(r'\d+',node.get('bounds')))
print((x1+x2)//2,(y1+y2)//2)
PYHOST
)"
adb shell input tap "$host_x" "$host_y"

# La demande système doit réellement s'afficher avec un bouton positif. Ne pas
# la remplacer par une permission ADB. Le clic représente ici l'accord volontaire
# du testeur sur un émulateur CI neuf, jamais sur un téléphone d'établissement.
allowed=0
for attempt in $(seq 1 45); do
  adb shell dumpsys activity activities > "$output/serveur-batterie-activites.txt"
  if ! grep -E '(mResumedActivity|topResumedActivity)' "$output/serveur-batterie-activites.txt" | grep -Fq 'RequestIgnoreBatteryOptimizations'; then sleep 1; continue; fi
  adb shell uiautomator dump /sdcard/scolia-battery-dialog.xml >/dev/null 2>&1 || continue
  adb pull /sdcard/scolia-battery-dialog.xml "$output/serveur-batterie-dialogue.xml" >/dev/null 2>&1 || continue
  if coords="$(python3 - "$output/serveur-batterie-dialogue.xml" <<'PYBATTERY'
import re,sys,xml.etree.ElementTree as ET
node=next(n for n in ET.parse(sys.argv[1]).iter('node') if n.get('resource-id')=='android:id/button1'
          and n.get('package','').endswith('.settings') and n.get('enabled')=='true')
x1,y1,x2,y2=map(int,re.findall(r'\d+',node.get('bounds')))
print((x1+x2)//2,(y1+y2)//2)
PYBATTERY
)"; then
    adb exec-out screencap -p > "$output/serveur-batterie-dialogue.png"
    read -r allow_x allow_y <<< "$coords"
    adb shell input tap "$allow_x" "$allow_y"
    allowed=1; break
  fi
  sleep 1
done
test "$allowed" = 1
for attempt in $(seq 1 15); do
  adb shell dumpsys deviceidle whitelist > "$output/serveur-batterie-accordee.txt"
  if grep -Fq "user,$package," "$output/serveur-batterie-accordee.txt"; then break; fi
  sleep 1
done
grep -Fq "user,$package," "$output/serveur-batterie-accordee.txt"
adb forward tcp:15080 tcp:5080
# NAT de l'émulateur vers le port du guest, distinct d'adb forward.
# La commande est limitée au runner CI et à la VM jetable.
adb emu redir add tcp:15081:5080 | tee "$output/serveur-redir.txt"
grep -q '^OK' "$output/serveur-redir.txt"
guest_ip="$(adb shell ip -o -4 addr show up scope global | tr -d '\r' | awk '$2 ~ /^(wlan|eth)/ { sub(/\/.*/, "", $4); print $4; exit }')"
[[ "$guest_ip" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]
printf 'Interface réseau de recette : %s\n' "$guest_ip" > "$output/serveur-guest-ip.txt"
# L'UID shell et le routeur virtuel doivent joindre le port TCP réellement
# exposé. Conserver la réponse exacte par trajet et les infos réseau en cas
# d'échec : aucune sonde n'est remplacée par la redirection ADB de dépannage.
adb shell ip addr show > "$output/serveur-interfaces.txt"
adb shell ip route show table all > "$output/serveur-routes.txt"
adb shell toybox nc --help > "$output/serveur-nc-aide.txt" 2>&1 || true
health() {
  curl --noproxy '*' --max-time 4 -fsS http://127.0.0.1:15080/api/sante >/dev/null
}
virtual_health() {
  curl --noproxy '*' --max-time 4 -fsS http://127.0.0.1:15081/api/sante >/dev/null
}
guest_health() {
  # nc de Toybox s'arrête parfois dès EOF sur stdin. Garder le flux ouvert
  # pendant la réponse HTTP, sans demander d'autre requête ni de permission.
  # -T empêche toute conversion CR/LF d'un pseudo-terminal adb.
  local label="${1:-controle}" reply
  if ! reply="$({ printf 'GET /api/sante HTTP/1.1\r\nHost: %s:5080\r\nConnection: close\r\n\r\n' "$guest_ip"; sleep 1; } |
    timeout 8 adb shell -T "toybox nc -w 4 $guest_ip 5080" 2>>"$output/serveur-$label-guest-erreur.txt" | tr -d '\r')"; then
    printf '%s\n' "$reply" > "$output/serveur-$label-guest-reponse.txt"
    return 1
  fi
  printf '%s\n' "$reply" > "$output/serveur-$label-guest-reponse.txt"
  grep -Eq '^HTTP/1\.[01] 200' <<< "$reply"
}
healthy=0
for attempt in $(seq 1 60); do
  if health 2>/dev/null; then healthy=1; break; fi
  sleep 2
done
test "$healthy" = 1
assert_host() {
  local label="$1"
  adb shell dumpsys activity services "$package" > "$output/serveur-$label.txt"
  grep -q 'ServeurScolia' "$output/serveur-$label.txt"
  grep -q 'isForeground=true' "$output/serveur-$label.txt"
  for probe in $(seq 1 5); do
    if ! health 2>"$output/serveur-$label-adb-erreur.txt"; then
      echo "Échec sonde adb forward ($label/$probe)" >&2
      cat "$output/serveur-$label-adb-erreur.txt" >&2
      return 1
    fi
    if ! guest_health "$label-$probe"; then
      echo "Échec sonde IP guest $guest_ip ($label/$probe)" >&2
      cat "$output/serveur-$label-$probe-guest-erreur.txt" "$output/serveur-$label-$probe-guest-reponse.txt" >&2
      return 1
    fi
    if ! virtual_health 2>"$output/serveur-$label-nat-erreur.txt"; then
      echo "Échec sonde NAT émulé ($label/$probe)" >&2
      cat "$output/serveur-$label-nat-erreur.txt" >&2
      return 1
    fi
    sleep 2
  done
  echo "API accessible via ADB, IP non-loopback (UID shell) et NAT émulé : $label."
}
assert_host visible
adb shell input keyevent KEYCODE_HOME
sleep 2
adb shell dumpsys activity activities > "$output/serveur-home-activites.txt"
if grep -E '(mResumedActivity|topResumedActivity)' "$output/serveur-home-activites.txt" | grep -Fq "$package"; then
  echo 'La fenêtre SCOLIA est encore au premier plan.' >&2; exit 1
fi
assert_host accueil
adb shell input keyevent KEYCODE_SLEEP
sleep 3
adb shell dumpsys power > "$output/serveur-veille-power.txt"
grep -Eq 'mWakefulness=Asleep|mWakefulness=Dozing' "$output/serveur-veille-power.txt"
assert_host ecran-eteint
# Doze forcé après débranchement simulé : le simple écran éteint
# ne déclenche pas nécessairement les restrictions réseau d'Android.
adb shell dumpsys battery unplug
adb shell dumpsys deviceidle force-idle | tee "$output/serveur-doze.txt"
adb shell dumpsys deviceidle > "$output/serveur-doze-etat.txt"
grep -Eq 'mState=IDLE([[:space:]]|$)' "$output/serveur-doze-etat.txt"
assert_host doze-exemption
adb shell dumpsys deviceidle unforce
adb shell dumpsys battery reset
adb shell input keyevent KEYCODE_WAKEUP
adb shell wm dismiss-keyguard
adb shell am start -W -n "$component"
sleep 2
# Opération ActivityTaskManager équivalente au retrait de la tâche dans les récents.
# Vérifier le callback du service et l'accessibilité sans réouvrir SCOLIA.
adb shell dumpsys activity activities > "$output/serveur-avant-retrait.txt"
task="$(python3 - "$output/serveur-avant-retrait.txt" "$package" <<'PYTASK'
import re,sys
for line in open(sys.argv[1]):
    if 'Task{' in line and sys.argv[2] in line:
        m=re.search(r'#(\d+)',line)
        if m:
            print(m.group(1)); break
else: raise SystemExit('Tâche SCOLIA introuvable')
PYTASK
)"
test -n "$task"
adb shell am stack remove "$task"
sleep 3
adb logcat -d -s SCOLIA:I > "$output/serveur-retrait-logcat.txt"
grep -Fq 'Interface retirée : le serveur reste hébergé' "$output/serveur-retrait-logcat.txt"
assert_host tache-retiree
# Un arrêt explicite par Android doit rester un arrêt (jamais contourné).
adb shell am force-stop "$package"
sleep 3
if health 2>/dev/null || virtual_health 2>/dev/null || guest_health 2>/dev/null; then echo 'Le serveur a ignoré un arrêt explicite.' >&2; exit 1; fi
adb forward --remove tcp:15080
adb emu redir del tcp:15081
adb shell dumpsys deviceidle whitelist -"$package" >/dev/null
echo '{"visible":true,"home":true,"screenOff":true,"taskRemoved":true,"forceStopHonored":true,"nativeBatteryDialogAccepted":true,"dozeWithUserExemption":true,"guestNonLoopback":true,"virtualNat":true,"transport":"adb-forward+guest-nonloopback+emulator-redir-http"}' > "$output/serveur-resultat.json"

# Ne déclarer la réussite globale qu'après toutes les variantes et l'intégrité PNG.
printf '{"sdk":36,"package":"%s","startup":true,"swipeWithoutCrash":true,"resumeSameProcess":true,"resumeUsable":true,"systemAnimationsEnabled":true,"lightAndDark":true,"largeText":true,"confirmedFeatureClick":true,"updateStates":true,"confirmedUpdateClick":true,"standaloneProgressLine":true,"pngIntegrity":true,"serverBackground":true}\n' "$package" > "$output/resultat.json"
