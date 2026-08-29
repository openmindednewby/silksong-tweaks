#!/usr/bin/env bash
# Launch two Silksong instances side by side for local co-op.
#
#   ./packaging/local-coop.sh                  # two controllers: window 1 -> pad 1, window 2 -> pad 2
#   ./packaging/local-coop.sh --keyboard       # window 1 -> KEYBOARD, window 2 -> pad 1
#   ./packaging/local-coop.sh --game "D:/SteamLibrary/steamapps/common/Hollow Knight Silksong"
#
# What it does and why each step is needed:
#
#   1. Unity refuses a second instance because of `single-instance=` in boot.config. That line is
#      removed, both games are launched, and it is RESTORED IMMEDIATELY — the game only reads
#      boot.config at startup, so the install ends up byte-identical to how it started.
#
#   2. Both instances share one install folder, so they share BepInEx's config and would lock
#      onto the SAME pad. SILKSONG_JOYSTICK is a per-PROCESS override read by ControllerLock, so
#      each window gets its own input without copying 7.7 GB of game.
#
#   3. SSMP stores its auth key under the SAVE directory, keyed on Steam user rather than install
#      folder, so both instances would present the SAME key — and SSMP treats that as a
#      reconnect, kicking player 1 when player 2 joins. Between the two launches the key is
#      blanked, and SSMP regenerates a fresh one on the second start entirely by itself:
#          if (!AuthUtil.IsValidAuthKey(_modSettings.AuthKey)) { ...GenerateAuthKey(); }
#      So no key is ever hand-crafted here; the game's own generator does it.
#
# --keyboard, and why FOCUS is load-bearing in that mode
#
#   With one pad on the machine, the testable pairing is keyboard + pad. Window 1 runs with
#   SILKSONG_JOYSTICK=keyboard, which mutes every controller for that process; window 2 takes
#   pad 1.
#
#   The asymmetry to know about: ControllerLock CANNOT filter the keyboard, and this is a fact
#   about InControl rather than a gap in the mod. Gamepad bindings are DeviceBindingSource and
#   read whichever device they are handed; keyboard bindings are KeyBindingSource, whose GetState
#   ignores its device argument entirely and reads the keyboard directly (verified in the IL of
#   build 1.0.30000). Device filtering therefore cannot reach the keyboard in either direction.
#
#   So window 2 still hears the keyboard — WHEN IT HAS FOCUS. Unity only delivers key input to
#   the focused window, which makes focus the keyboard's isolation, and the only one available.
#   This script leaves window 1 focused for that reason. Click window 2 and the keyboard starts
#   driving player 2 as well as the pad.
#
#   That also makes RunInBackground (on by default in the mod) non-optional here: Unity stops
#   calling Update on an unfocused window, so without it window 2 would freeze the moment
#   window 1 took focus back.
#
# Then: in window 1 host via SSMP, in window 2 join 127.0.0.1 on the port shown.
set -euo pipefail

GAME="D:/SteamLibrary/steamapps/common/Hollow Knight Silksong"
SETTLE_SECONDS=25
KEYBOARD_MODE=0

while [ $# -gt 0 ]; do
  case "$1" in
    --game) GAME="$2"; shift 2 ;;
    --settle) SETTLE_SECONDS="$2"; shift 2 ;;
    --keyboard|--kb) KEYBOARD_MODE=1; shift ;;
    *) echo "unknown argument: $1" >&2; exit 1 ;;
  esac
done

# Window 1 is always the one launched FIRST, because the auth-key blanking has to happen between
# the two launches. In keyboard mode it is also the window that must end up focused, so "first"
# and "keyboard" deliberately name the same window.
if [ "$KEYBOARD_MODE" -eq 1 ]; then
  WINDOW1_INPUT="keyboard"; WINDOW1_LABEL="keyboard only"
  WINDOW2_INPUT="1";        WINDOW2_LABEL="pad 1"
else
  WINDOW1_INPUT="1";        WINDOW1_LABEL="pad 1"
  WINDOW2_INPUT="2";        WINDOW2_LABEL="pad 2"
fi

EXE="$GAME/Hollow Knight Silksong.exe"
BOOT="$GAME/Hollow Knight Silksong_Data/boot.config"

[ -f "$EXE" ]  || { echo "game exe not found: $EXE" >&2; exit 1; }
[ -f "$BOOT" ] || { echo "boot.config not found: $BOOT" >&2; exit 1; }

if tasklist 2>/dev/null | grep -qi "Hollow Knight Silksong"; then
  echo "Silksong is already running. Close it first." >&2
  exit 1
fi

# --- SSMP presence -------------------------------------------------------------------------
if ! find "$GAME/BepInEx/plugins" -iname "*ssmp*" -print -quit 2>/dev/null | grep -q .; then
  echo "WARNING: SSMP does not appear to be installed in BepInEx/plugins."
  echo "         Both windows will still launch, but they cannot connect to each other."
  echo "         Install it from https://thunderstore.io/c/hollow-knight-silksong/p/SSMP/SSMP/"
  echo
fi

# --- locate SSMP's settings (save dir is keyed on Steam user, NOT the install folder) --------
SAVE_ROOT="$USERPROFILE/AppData/LocalLow/Team Cherry/Hollow Knight Silksong"
SETTINGS=""
if [ -d "$SAVE_ROOT" ]; then
  SETTINGS="$(find "$SAVE_ROOT" -name modsettings.json -path "*ssmp*" -print -quit 2>/dev/null || true)"
fi

# --- boot.config: remove the single-instance guard, ALWAYS restore ---------------------------
BOOT_BACKUP="$(mktemp)"
cp "$BOOT" "$BOOT_BACKUP"

restore_boot() {
  if [ -f "$BOOT_BACKUP" ]; then
    cp "$BOOT_BACKUP" "$BOOT"
    rm -f "$BOOT_BACKUP"
    echo "boot.config restored"
  fi
}
# A trap, so an interrupt or an error cannot leave the guard removed.
trap restore_boot EXIT INT TERM

grep -v '^single-instance=' "$BOOT_BACKUP" > "$BOOT"
echo "single-instance guard lifted (temporarily)"

# --- launch player 1 -------------------------------------------------------------------------
echo "launching window 1 ($WINDOW1_LABEL)..."
( cd "$GAME" && SILKSONG_JOYSTICK="$WINDOW1_INPUT" "./Hollow Knight Silksong.exe" >/dev/null 2>&1 & )

echo "waiting ${SETTLE_SECONDS}s for it to read its auth key..."
sleep "$SETTLE_SECONDS"

# --- give player 2 a different auth key ------------------------------------------------------
if [ -n "$SETTINGS" ] && [ -f "$SETTINGS" ]; then
  python - "$SETTINGS" <<'PY'
import json, sys
path = sys.argv[1]
with open(path, encoding="utf-8") as f:
    data = json.load(f)
# Blanking it is enough: SSMP validates on startup and regenerates when invalid, so the second
# instance mints its own key with the game's own CSPRNG. We never invent a key here.
data["AuthKey"] = None
with open(path, "w", encoding="utf-8") as f:
    json.dump(data, f, indent=4)
print("auth key cleared; instance 2 will generate its own")
PY
else
  echo "NOTE: SSMP settings not found, so the auth key was not cleared."
  echo "      If player 2 kicks player 1 off, that is why — run SSMP once in a single instance"
  echo "      first so its settings file exists, then re-run this script."
fi

# --- launch player 2 -------------------------------------------------------------------------
echo "launching window 2 ($WINDOW2_LABEL)..."
( cd "$GAME" && SILKSONG_JOYSTICK="$WINDOW2_INPUT" "./Hollow Knight Silksong.exe" >/dev/null 2>&1 & )

sleep 8

# --- hand focus back to window 1 -------------------------------------------------------------
# Only in keyboard mode, and only because focus IS the keyboard's isolation there (see the
# header). Window 1 is the oldest Silksong process with a window, which is why StartTime is what
# is sorted on rather than anything the launcher tries to remember.
if [ "$KEYBOARD_MODE" -eq 1 ]; then
  powershell.exe -NoProfile -NonInteractive -Command '
    $p = Get-Process -Name "Hollow Knight Silksong" -ErrorAction SilentlyContinue |
         Where-Object { $_.MainWindowHandle -ne 0 } |
         Sort-Object StartTime | Select-Object -First 1
    if ($p) {
      $null = (New-Object -ComObject WScript.Shell).AppActivate($p.Id)
      "focused window 1 (pid $($p.Id))"
    } else {
      "no Silksong window found to focus - click window 1 yourself"
    }
  ' 2>/dev/null || echo "could not focus window 1 automatically - click it yourself"
fi

echo
echo "running instances: $(tasklist 2>/dev/null | grep -ci "Hollow Knight Silksong" || echo 0)"
echo
echo "NEXT:"
echo "  window 1  -> Start Multiplayer -> Host"
echo "  window 2  -> Start Multiplayer -> Join 127.0.0.1 on the port window 1 shows"
echo
if [ "$KEYBOARD_MODE" -eq 1 ]; then
  echo "INPUT: window 1 = keyboard, window 2 = pad 1."
  echo "  KEEP WINDOW 1 FOCUSED. The keyboard cannot be filtered per instance — it goes to"
  echo "  whichever window has focus — so clicking window 2 hands it player 1's keys as well"
  echo "  as the pad. The pad is unaffected by focus, and RunInBackground keeps window 2"
  echo "  simulating while window 1 is in front."
else
  echo "INPUT: window 1 = pad 1, window 2 = pad 2, via SILKSONG_JOYSTICK."
fi
echo "  Check the F8 panel's Controller lock row if input drives the wrong Hornet."
echo "  Each instance logs the mode it resolved to at startup: grep ControllerLock in"
echo "  BepInEx/LogOutput.log."
