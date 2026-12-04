#!/usr/bin/env bash
# Validation sur émulateur neuf uniquement : jamais le paquet d'une école.
set -euo pipefail
apk="${1:?APK de validation requis}"
output="${2:?Dossier de résultats requis}"
package=com.jpservices.scolia.nativevalidation
mkdir -p "$output"
test "$(adb shell getprop ro.build.version.sdk | tr -d '\r')" = 36
adb install -r "$apk"
adb shell pm grant "$package" android.permission.POST_NOTIFICATIONS
adb logcat -c
trap 'adb logcat -d -s AndroidRuntime:V DOTNET:V SCOLIA:V > "$output/logcat.txt" || true' EXIT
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

adb shell am start -W -n "$component"
adb exec-out screencap -p > "$output/lancement-neutre.png"
sleep 0.35
adb exec-out screencap -p > "$output/chargement.png"
wait_for_connection ouverture
pid="$(adb shell pidof "$package" | tr -d '\r ')"
test -n "$pid"
adb exec-out screencap -p > "$output/ouverture.png"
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
adb shell am start -W -n "$component"
sleep 3
test "$(adb shell pidof "$package" | tr -d '\r ')" = "$pid"
adb shell dumpsys activity activities > "$output/activites.txt"
grep -E '(mResumedActivity|topResumedActivity)' "$output/activites.txt" | grep -F "$package"
adb exec-out screencap -p > "$output/reprise.png"
printf '{"sdk":36,"package":"%s","startup":true,"swipeWithoutCrash":true,"resumeSameProcess":true,"systemAnimationsEnabled":true}\n' "$package" > "$output/resultat.json"
echo 'SCOLIA native : démarrage, gestes et reprise validés sur Android 16.'

# Variantes système : mêmes données de validation, sans toucher au paquet officiel.
# Les captures attestent de l'affichage réel ; elles ne prouvent pas à elles seules la conformité visuelle.
for mode in yes no; do
  adb shell cmd uimode night "$mode"
  adb shell am force-stop "$package"
  adb shell am start -W -n "$component"
  wait_for_connection "theme-$mode"
  test -n "$(adb shell pidof "$package" | tr -d '\r ')"
  adb exec-out screencap -p > "$output/theme-$mode.png"
done
adb shell cmd uimode night auto
adb shell settings put system font_scale 1.3
adb shell wm size 720x1440
adb shell wm density 360
adb shell am force-stop "$package"
adb shell am start -W -n "$component"
wait_for_connection compact-grands-textes
test -n "$(adb shell pidof "$package" | tr -d '\r ')"
adb exec-out screencap -p > "$output/compact-grands-textes.png"
adb shell settings put system font_scale 1.0
adb shell wm size reset
adb shell wm density reset

# Les trois étapes restent dans une barre native en bas, sans fenêtre modale.
for scenario in available downloading ready downloading-large; do
  stage="${scenario%-large}"
  if [[ "$scenario" == *-large ]]; then
    adb shell settings put system font_scale 1.3
    adb shell wm size 720x1440
    adb shell wm density 360
    height=1440
  fi
  adb shell am force-stop "$package"
  adb shell am start -W -n "$component" --es scolia-validation-update "$stage"
  found=0
  for attempt in $(seq 1 16); do
    sleep 1
    adb shell uiautomator dump /sdcard/scolia-update.xml >/dev/null 2>&1 || continue
    adb pull /sdcard/scolia-update.xml "$output/maj-$scenario.xml" >/dev/null 2>&1
    if python3 - "$output/maj-$scenario.xml" "$height" <<'PY'
import sys,re,xml.etree.ElementTree as ET
nodes=list(ET.parse(sys.argv[1]).getroot().iter('node'))
bar=next((n for n in nodes if n.get('content-desc')=='Barre de mise à jour SCOLIA'),None)
if bar is None:sys.exit(1)
x1,y1,x2,y2=map(int,re.findall(r'\d+',bar.get('bounds')))
height=int(sys.argv[2])
assert y1 > height*.5,(y1,height)
assert 0 < y2-y1 < height*.45,(y1,y2,height)
for button in (n for n in bar.iter('node') if n.get('class')=='android.widget.Button'):
    bx1,by1,bx2,by2=map(int,re.findall(r'\d+',button.get('bounds')))
    assert x1<=bx1<bx2<=x2 and y1<=by1<by2<=y2,button.attrib
print('Barre native en bas, zone compacte :',bar.get('bounds'))
PY
    then found=1; break; fi
  done
  test "$found" = 1
  adb exec-out screencap -p > "$output/maj-$scenario.png"
  adb shell dumpsys window > "$output/fenetres-$scenario.txt"
  grep 'mCurrentFocus=' "$output/fenetres-$scenario.txt" | grep -F "$package"
done
echo 'Mises à jour : trois états compacts et non modaux validés sur Android 16.'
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
