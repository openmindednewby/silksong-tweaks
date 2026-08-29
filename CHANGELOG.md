# Changelog

## Unreleased

- **Controller lock** — restrict one copy of the game to one input device: `-1` keyboard only,
  `0` every pad (the default, so nothing changes on upgrade), `1`/`2` a single pad. Set it per
  process with `SILKSONG_JOYSTICK` when two instances share one install folder.
- **Local co-op** — `packaging/local-coop.sh --keyboard` launches two windows, player 1 on the
  keyboard and player 2 on a pad, and leaves window 1 focused. See
  [docs/LOCAL-COOP.md](docs/LOCAL-COOP.md), including what is still untested.
- **Run in background** — the game keeps simulating while its window is not focused, which is
  what stops the second co-op window freezing. On by default; `General / RunInBackground` turns
  it off.
- **Rosary multiplier** — multiplies rosaries picked up off the ground. Your own death cocoon
  is left alone.
- **Map pins** — shows pins without buying them from the cartographer, without revealing the
  map. Hooks cleanly; pins appearing is *not yet confirmed*.

## 1.0.0

First release. Four tweaks in one panel, opened with `F8` or the Back/View button on a controller.

- **Return to death spot** — travel back to where you died after respawning, on a cancellable
  countdown
- **Keep rosaries** — dying twice no longer destroys your first cocoon
- **Max masks** — raise maximum health from 1 to 20
- **Damage taken** — scale incoming damage, from invulnerable to harder than vanilla

Every tweak reports whether it actually hooked the game and when it last did something, so a
tweak that silently stopped working after a game update is visible rather than invisible.

Your save file is never written to. Max health works by intercepting the game's reads, so
uninstalling leaves a vanilla save with nothing to undo.
