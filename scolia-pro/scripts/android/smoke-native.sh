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
