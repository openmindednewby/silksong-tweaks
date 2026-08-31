# Changelog

## Unreleased

- **Controller lock** — restrict one copy of the game to one input device: `-1` keyboard only,
  `0` every pad (the default, so nothing changes on upgrade), `1`/`2` a single pad. Set it per
  process with `SILKSONG_JOYSTICK` when two instances share one install folder.
- **Same-screen co-op (experimental)** — a second Hornet in the *same* window, sharing player 1's
  camera. Player 1 keeps the camera, the save and the HUD; player 2 is a second body on that
  screen, leashed so they can never be left off-screen. Player 2 must be on a pad: InControl's
  `KeyBindingSource` reads the keyboard regardless of the device it is handed, so a keyboard
  cannot be split between two heroes — player 2's keyboard bindings are removed outright, and the
  log names any essential action (movement, jump, dash, attack) left without a pad binding instead
  of reporting a healthy-looking total. Spawning also opens player 2's input gates: nothing in the
  game sets `acceptingInput` on a hero that is not `HeroController.instance`, which is why an
  earlier build produced a player 2 with perfect bindings who would not move. Verified end to end
  in [docs/SAME-SCREEN-COOP-TEST.md](docs/SAME-SCREEN-COOP-TEST.md); pad-driven movement itself is
  still unconfirmed, because gamepad input cannot be synthesised — so spawning now also starts a
  20-second **co-op probe** that samples the pad, the hero's input fields and player 2's position
  while someone holds the stick, and closes with a verdict naming the first dead layer (SUPPLY /
  DEMAND / PHYSICS / BODY) instead of a wall of green static checks.
- **Co-op: player 2 can jump, attack and dash.** They could always walk, which is what made
  this hard to see: movement is the only part of a pad the game binds unconditionally. Every
  button — jump, attack, dash, cast, the lot — is bound by `MapControllerButtons`, and
  `LoadSavedInputBindings` reaches that only `if (InputManager.ActiveDevice != null &&
  ActiveDevice.IsAttached)`. Player 2's bindings are built the moment you click *Spawn* in a panel
  you opened with the keyboard, so at that instant no controller had been *used* yet and the whole
  button half was skipped. The bindings were never missing; they were never applied. Player 2 now
  copies player 1's live pad bindings, and keeps trying for 30 seconds — because player 1 does not
  have them either until the pad is first touched, so the fix lands on your next button press.
  The old warning on this path advised rebinding in *Options > Controller*; that was a guess at a
  cause, and the wrong one — it sent you to re-enter settings that were already correct.
- **Co-op: player 2 stays controllable.** Opening player 2's input gate once at spawn never held.
  The gate is verified open one frame after spawn and read shut a fraction of a second later, with
  the pad still delivering `Left=1.00 Jump=1.00 Attack=1.00` into an action set the hero would not
  look at. The asymmetry is the bug: nine paths in the game reach `IgnoreInput`, and all three that
  re-open the gate -- `AcceptInput` from `GameManager` and `UIManager`, `UnPauseInput` from
  `HeroController.UnPause` -- run on `HeroController.instance`, which player 2 deliberately is not.
  Player 2 could be silenced by nine routes and revived by none. The gate is now *mirrored* from
  player 1 every frame instead of set once, so it also closes with player 1 for cutscenes, pauses
  and room transitions rather than leaving a second Hornet loose in them.
- **Co-op: player 2 is animated again.** They moved correctly while frozen in one animation,
  because `HeroAnimationController.Update` skips its *entire* body unless `controlEnabled` is set
  and `waitingToEnter` is clear -- so the animator was simply never being driven, and the sprite
  held whichever clip it was last playing. This is the third *inherited latch* after
  `acceptingInput` and `controlReqlinquished`: player 2 copies player 1's value at the instant of
  cloning and everything that would clear it runs on `HeroController.instance`. All three now
  mirror player 1 every frame, independently -- previously the control latch was mirrored only on
  a frame where the input gate also needed reopening, which was correct by luck rather than by
  construction. Note what this was *not*: the animation path never reads `HeroController.instance`
  at all, and resolves its hero with `GetComponent`, so player 2's animator was correctly wired
  from the start. The wiring was never the problem; the gate was.
- **Co-op: the leash no longer makes player 2 stick.** Player 2's dash looked short and they
  "stuck" when the two walked apart. Neither was a movement defect: measured side by side at the
  same instants, player 2 travels *exactly* as far per sample as player 1 (`stepped=2.06
  p1stepped=2.06`, four consecutive samples) — they are not slower, they are tethered. The leash
  re-writes player 2's position every frame while they are past the limit, but it left the
  rigidbody alone, so a dash kept applying velocity outward while the clamp yanked the position
  back sixty times a second. The hero was fighting itself: it read as *stuck* rather than
  *stopped*, and the rest of the dash was spent going nowhere. The leash now also cancels the
  velocity component heading further out — and only that one, because a dash back towards player 1
  has to keep working or the boundary becomes a trap instead of a wall.
- **Co-op: the two Hornets no longer shove each other.** `Instantiate` clones the hero complete
  with its colliders and `Rigidbody2D`, and nothing in a game that has only ever had one hero
  arranges for a second one to be intangible to the first. Two dynamic bodies on the same layer
  push each other, and in a corridor one wedges the other against the terrain -- which is why the
  player who got stuck kept changing. Applied per collider *pair* rather than by editing the layer
  collision matrix, which is global and shared with every enemy and hazard in the scene, and
  re-applied twice a second because `Physics2D.IgnoreCollision` is forgotten whenever either
  collider is disabled and re-enabled -- which Hornet does on every dash and hazard respawn.
- **Co-op: the leash now says when it engages, and what it really is.** Its setting promises to
  keep player 2 on screen, but it anchors on player 1, so it is a *tether between the two Hornets*:
  while it holds, player 2 stops dead with the stick still pushed. It now logs the first time it
  engages, with the offsets and limits, and the co-op probe samples player 1's step distance and
  the gap between the two heroes on the same tick as player 2's -- so "player 2 travels less
  distance" is a number to compare rather than an impression to argue about.
- **Co-op: player 2 can attack.** The same asymmetry as the input gate, one layer down.
  `controlReqlinquished` makes `CanAttackAction` refuse every swing, and `LookForInput` -- which
  drives movement -- never consults it, so a player 2 who inherited that latch from player 1 at
  the instant of cloning walks perfectly and cannot attack. It is set by `RelinquishControl` and
  `FinishedEnteringScene` and cleared only by code the game runs on `HeroController.instance`,
  which player 2 is not. It is now mirrored from player 1 alongside the input gate. The co-op
  probe also reports every gate `CanAttackAction` and `CanDash` read -- `attacking`, `dashing`,
  `controlReqlinquished`, `hero_state`, both cooldowns and `airDashed` -- so a stuck flag is
  named by one run instead of guessed at across several.
- **Co-op: quitting no longer throws.** Leaving gameplay removes player 2, but that removal is
  graced by a second so a door between two rooms cannot delete them -- and that same second was a
  second of player 2 running `FixedUpdate` through a scene whose managers had already been
  destroyed. Measured: exactly one `NullReferenceException` per quit, from
  `HeroController.GetMaxFallVelocity` reaching `ToolItemManager.IsToolEquipped`. Player 2 now stops
  simulating the moment the managers are gone, which is a different question from whether they
  should be removed and is answered without any grace at all.
- **Co-op: a pad that is not attached no longer looks like two bugs.** Pointing `Player2Controller`
  at a missing pad correctly muted player 2, but the warning claimed *"Player 1 is unaffected"* —
  false in exactly that branch, because a player 2 who claims no device is what leaves every pad on
  player 1. It now says so, and names the pad range to choose from.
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
