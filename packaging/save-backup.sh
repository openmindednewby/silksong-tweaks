#!/usr/bin/env bash
# Back up (or restore) the Silksong save folder.
#
#   ./packaging/save-backup.sh              # take a verified backup
#   ./packaging/save-backup.sh --list       # show backups, newest first
#   ./packaging/save-backup.sh --restore <dir>
#
# WHY THIS EXISTS
#
#   Co-op work runs the game with a modified HeroController and, in the two-window mode, two
#   processes writing to one save directory. Silksong autosaves on benches and scene changes, so
#   a mod that corrupts PlayerData corrupts it INTO the save with no prompt and no undo.
#
#   Two rules follow, and the second is the one that is easy to forget:
#     1. Take a backup before any session that loads a save.
#     2. TEST IN AN EMPTY SLOT. A backup only helps if you notice the damage; a wrecked slot 1
#        that still loads is worse than one that does not, because you may keep playing it.
#
#   Backups live OUTSIDE the repo and outside the game folder, so neither a git clean nor a
#   Steam "verify integrity of game files" can take them with it.
set -euo pipefail

SAVE_ROOT="$USERPROFILE/AppData/LocalLow/Team Cherry/Hollow Knight Silksong"
BACKUP_ROOT="/c/desktopContents/backups/silksong-saves"
MODE="backup"
RESTORE_FROM=""

while [ $# -gt 0 ]; do
  case "$1" in
    --list) MODE="list"; shift ;;
    --restore) MODE="restore"; RESTORE_FROM="${2:-}"; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 1 ;;
  esac
done

[ -d "$SAVE_ROOT" ] || { echo "save root not found: $SAVE_ROOT" >&2; exit 1; }

# The Steam-user-id folder. Numeric, and there is normally exactly one.
USER_DIR="$(find "$SAVE_ROOT" -maxdepth 1 -type d -regextype posix-extended -regex '.*/[0-9]+$' -print -quit)"
[ -n "$USER_DIR" ] || { echo "no numeric save folder under $SAVE_ROOT" >&2; exit 1; }
USER_ID="$(basename "$USER_DIR")"

# md5 every file under a directory, paths relative to it, so two trees compare cleanly.
tree_md5() { ( cd "$1" && find . -type f -exec md5sum {} \; | sort ); }

case "$MODE" in
  list)
    [ -d "$BACKUP_ROOT" ] || { echo "no backups yet"; exit 0; }
    ls -1t "$BACKUP_ROOT" | while read -r d; do
      echo "$BACKUP_ROOT/$d   ($(find "$BACKUP_ROOT/$d" -type f | wc -l) files)"
    done
    ;;

  backup)
    if tasklist 2>/dev/null | grep -qi "Hollow Knight Silksong"; then
      echo "WARNING: Silksong is RUNNING. It may write the save while this copies."
      echo "         Close it and re-run, or treat this backup as unreliable."
    fi
    DEST="$BACKUP_ROOT/$(date +%Y-%m-%d_%H%M%S)"
    mkdir -p "$DEST"
    cp -r "$USER_DIR" "$DEST/"
    # Verified, not assumed: an unverified backup is a belief, not a backup.
    if diff -q <(tree_md5 "$USER_DIR") <(tree_md5 "$DEST/$USER_ID") >/dev/null; then
      echo "backup OK  ->  $DEST"
      echo "  $(find "$DEST" -type f | wc -l) files, md5-identical to the live save"
    else
      echo "BACKUP VERIFY FAILED - contents differ. Do NOT rely on $DEST" >&2
      exit 1
    fi
    echo
    echo "occupied slots (test in an EMPTY one, never these):"
    for n in 1 2 3 4; do
      f="$USER_DIR/user$n.dat"
      if [ -f "$f" ]; then echo "  slot $n: OCCUPIED  $(stat -c%s "$f") bytes  last written $(stat -c%y "$f" | cut -d' ' -f1)"
      else echo "  slot $n: empty"; fi
    done
    ;;

  restore)
    [ -n "$RESTORE_FROM" ] || { echo "--restore needs a backup directory (see --list)" >&2; exit 1; }
    [ -d "$RESTORE_FROM/$USER_ID" ] || { echo "not a backup of user $USER_ID: $RESTORE_FROM" >&2; exit 1; }
    if tasklist 2>/dev/null | grep -qi "Hollow Knight Silksong"; then
      echo "Silksong is running. Close it first - it would overwrite the restore on exit." >&2
      exit 1
    fi
    # The live save is itself backed up first: restoring the wrong snapshot must be undoable.
    SAFETY="$BACKUP_ROOT/pre-restore-$(date +%Y-%m-%d_%H%M%S)"
    mkdir -p "$SAFETY" && cp -r "$USER_DIR" "$SAFETY/"
    echo "current save parked at $SAFETY"
    rm -rf "$USER_DIR" && cp -r "$RESTORE_FROM/$USER_ID" "$SAVE_ROOT/"
    if diff -q <(tree_md5 "$RESTORE_FROM/$USER_ID") <(tree_md5 "$USER_DIR") >/dev/null; then
      echo "restored from $RESTORE_FROM - verified"
    else
      echo "RESTORE VERIFY FAILED. Your previous save is intact at $SAFETY" >&2
      exit 1
    fi
    ;;
esac
