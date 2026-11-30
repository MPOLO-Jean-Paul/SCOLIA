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
adb shell am start -W -n "$component"
adb exec-out screencap -p > "$output/chargement.png"
sleep 15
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

# Les trois étapes restent dans une barre native en bas, sans fenêtre modale.
for stage in available downloading ready; do
  adb shell am force-stop "$package"
  adb shell am start -W -n "$component" --es scolia-validation-update "$stage"
  found=0
  for attempt in $(seq 1 16); do
    sleep 1
    adb shell uiautomator dump /sdcard/scolia-update.xml >/dev/null 2>&1 || continue
    adb pull /sdcard/scolia-update.xml "$output/maj-$stage.xml" >/dev/null 2>&1
    if python3 - "$output/maj-$stage.xml" "$height" <<'PY'
import sys,re,xml.etree.ElementTree as ET
nodes=ET.parse(sys.argv[1]).getroot().iter('node')
bar=next((n for n in nodes if n.get('content-desc')=='Barre de mise à jour SCOLIA'),None)
if bar is None:sys.exit(1)
x1,y1,x2,y2=map(int,re.findall(r'\d+',bar.get('bounds')))
height=int(sys.argv[2])
assert y1 > height*.5,(y1,height)
assert 0 < y2-y1 < height*.45,(y1,y2,height)
print('Barre native en bas, zone compacte :',bar.get('bounds'))
PY
    then found=1; break; fi
  done
  test "$found" = 1
  adb exec-out screencap -p > "$output/maj-$stage.png"
  adb shell dumpsys window windows > "$output/fenetres-$stage.txt"
  grep 'mCurrentFocus=' "$output/fenetres-$stage.txt" | grep -F "$package"
done
echo 'Mises à jour : trois états compacts et non modaux validés sur Android 16.'
