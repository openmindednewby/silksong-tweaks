# Same-screen co-op — test procedure and results

Run 2026-08-29 against Silksong **1.0.30000**, BepInEx 5, `SilksongTweaks.dll` (8/8 tweaks
hooked). Two questions were on the table, and they are answered separately below because they
turned out to have nothing to do with each other:

1. *"the bench is missing"* — is the mod deleting scenery?
2. *"the 2nd co-op player cannot move"* — why, and is it fixed?

Nothing here was inferred from the code. Every claim below has a screenshot or a log line behind
it, and the save files were hashed before and after every launch.

---

## Rule 0 — the save is never at risk, and that is checked, not assumed

Silksong writes the save **only when you rest at a bench**. Walking, spawning player 2 and quitting
write nothing. That is a claim, so it is verified rather than trusted: the three save files are
hashed before the first launch and after every kill.

```bash
md5sum "/c/Users/loizi/AppData/LocalLow/Team Cherry/Hollow Knight Silksong/390771347/"*.dat
```

Baseline, and the value after **every** run in this session:

| file | md5 |
|---|---|
| `user1.dat` | `6b9537fa68ec07131aab6ae506b27fb7` |
| `user2.dat` | `5c56523301f254b38dad07657e81a21b` |
| `shared.dat` | `309814eb55c3718c25898716c49b775f` |

Unchanged throughout.

> The saves live in the **Steam-ID subfolder** `.../Hollow Knight Silksong/390771347/`, not the
> folder above it. Backing up the parent copies nothing.

---

## Test 1 — the bench

### Why it needed three runs and not one

"The bench is missing with the mod on" is not testable on its own: it has no control. The mod could
be innocent and the bench genuinely absent from that save, and a single mod-on screenshot cannot
tell those apart. So the same save was loaded three ways.

| # | Mod | Save slot | Result |
|---|---|---|---|
| a | **OFF** (`SilksongTweaks.dll` renamed to `.dll.OFF`) | 1 | camp renders: rock, gold blanket, red bedroll, two pots, mat plank |
| b | **OFF** | 2 — a copy of slot 1 taken **before the mod ever ran** | Hornet loads **sitting on the bedroll**; a tap shows the **REST** prompt |
| c | **ON** | 1 | Hornet loads **at the same bedroll, fully visible**; 9 masks confirm the mod is live |

Run (b) is the one that settles it. Slot 2 is a pre-mod copy, so if the mod had ever removed
scenery this save could not know about it — and it shows the identical camp.

### The answer

**The bench is not missing, mod on or mod off.** What this save calls a bench is a **camp bedroll
and tarp**, not the classic stone bench sprite, which is why it does not look like one. It behaves
like one: it shows `REST` and it saves — exactly what you reported ("visually it is missing but can
save there").

### The bug that made me report it as missing (my tooling, not the game)

Every screenshot up to `67-*` was cut off at the bottom, and the floor — and therefore the bench —
was in the missing part.

`Screen.PrimaryScreen.Bounds` returns **logical** pixels to a DPI-unaware process: `1536x960`. The
real screen is `1920x1200`. `CopyFromScreen` over that rectangle grabs the **top-left 80% x 80%**
and silently reports success. The give-away was in the frames all along: the centred "SELECT
PROFILE" title sat at 0.63 of frame width, which is 0.5 / 0.8.

Fixed in `shot2.ps1`, which calls `SetProcessDPIAware()` and takes its size from
`GetSystemMetrics`:

```powershell
[void][Dpi]::SetProcessDPIAware()
$w = [Dpi]::GetSystemMetrics(0)   # 1920, not 1536
$h = [Dpi]::GetSystemMetrics(1)   # 1200, not 960
```

Worth writing down because the failure mode is invisible: nothing errors, the file is a valid PNG,
and it is 20% of the screen short.

---

## Test 2 — player 2's movement

### The original defect

One keypress moved **both** Hornets. The cause is in InControl: `KeyBindingSource.GetState` ignores
the device it is handed and reads the keyboard directly, so *filtering by device can never split a
keyboard*. Player 2's keyboard bindings have to be removed outright, and player 2 has to be on a
pad.

### Why "player 2 still cannot move" was a second, unrelated bug

The binding instrument said player 2 was healthy — 31 pad bindings, no dead action — while player 2
stood still. It was measuring the **supply** of input. The failure was on the **demand** side:

`HeroController.LookForInput` reads no axis until it passes `IsInputBlocked()` → `GameState == 4` →
`!isPaused` → `isGameplayScene` → `acceptingInput`. Only three writers ever set `acceptingInput`
true: `AcceptInput`, `UnPauseInput` and `SceneInit` — and `SceneInit` is called by GameManager on
`HeroController.instance` alone, which player 2 deliberately is not. **Nothing in `Awake` or
`Start` opens that gate for a clone.**

`CoopModule.OpenInputGates()` opens it one frame after the spawn (it has to be after `Start`, or
`isHeroInPosition` is still false and `AcceptInput` returns having done nothing), then **re-reads**
the field rather than trusting the call.

### Steps to reproduce the test

1. `md5sum` the three save files (above).
2. Launch the game from Steam, load slot 1.
3. **F8** → scroll to *Same-screen co-op (experimental)* → **Player 2 → Spawn / remove** → **F8**
   to close.
4. Hold **Right** ~1.2 s, screenshot. Hold **Left** ~1.2 s, screenshot.
5. `md5sum` again.

Focus is the awkward part — the game loses it to Chrome, and `SetForegroundWindow` on its own is
refused. `focus2.ps1` taps ALT first, which counts as user input and lifts Windows' foreground
lock:

```powershell
[Fg]::keybd_event(0x12,0,0,[UIntPtr]::Zero)   # ALT down
[Fg]::keybd_event(0x12,0,2,[UIntPtr]::Zero)   # ALT up  -> lock lifted
[void][Fg]::SetForegroundWindow($h)
```

Keystrokes go through `keybd_event`; `SendKeys` does not reach Unity. Gamepad input **cannot** be
injected, which is the one limit on this test — see "what is still unverified".

### Result — measured, not eyeballed

Positions were measured by colour-clustering Hornet's cloak and the camp NPC in each frame
(`clusters.ps1`), and stated **relative to the NPC**, which does not move. Raw screen x is
meaningless here because the camera pans with player 1.

| | player 2 (at camp) | player 1 |
|---|---|---|
| after spawn | −140 px | +94 px |
| hold **Right** | +35 px | +448 px |
| hold **Left** | **+34 px** | **+72 px** |

The **Left** row is the answer. Player 1 travelled 376 px back to the camp; player 2 moved **1 px**.

If the keyboard still drove both, the 413 px gap would have been carried across unchanged — two
Hornets on the same input move in lockstep. Instead the gap collapsed to nothing.

**The keyboard drives player 1 only. The original defect is fixed.**

The one time player 2 did shift (+175 px on the Right run) is the **leash** doing its job:
`LeashLoop` only touches player 2 once they pass the visible half-width minus the margin, and
player 1 had walked 448 px away. That is the camera design decision — player 2 is pulled along so
they can never be left off-screen — not shared input.

### What the log says

```
[Coop] player 2 is on controller 1 ('Xbox Controller'): 23 keyboard/mouse binding(s) removed
       so player 1's keys no longer reach them, 16 controller binding(s) kept.
[Warning] [Coop] ...but player 2 has NO pad control over: Jump, Attack, Dash. ...
[Coop] player 2 spawned; player 1 keeps the camera and the save.
[Coop] player 2's input gates are open; they can move.
```

Both new instruments fired, and they say different things on purpose. The gate line is the fix
reporting its own result. The warning is the per-action check, and it is why that check counts per
action rather than in total: "16 bindings kept" is equally true of a player 2 who can run and one
who kept sixteen menu bindings and cannot move.

---

## The one thing left to do, and it is on your side

> **SUPERSEDED 2026-08-30.** This section used to say Jump, Attack and Dash had no pad binding.
> That was true of an earlier settings state and is no longer the failure: the run of 2026-08-30
> logged `31 controller binding(s) kept` and *"player 2 drives movement, dash, jump and attack
> from the pad alone"* — no dead essential action — and the pad still did nothing. The real cause
> is below. Left in place rather than deleted, because a test doc that quietly rewrites its own
> history teaches you to distrust the parts that are still true.

**`Player2Controller` pointed at a pad that is not plugged in.** The config said pad **2**; one pad
is attached. `ResolvePlayer2Pad` fails closed by design — rather than hand player 2 the shared
input, it gives them `InputDevice.Null` — so player 2 became a statue.

The part that is easy to miss, and the reason this reads as a *second* bug: a player 2 who claims
no pad is exactly what leaves **every** attached pad on **player 1**. So the same state shows up
as two different complaints — *"player 2 cannot move"* and *"the keyboard and the controller both
drive the same Hornet"* — which are one fault seen from either end, not two.

Fix it in the panel, not the game:

> **F8** → *Same-screen co-op* → set **Player 2 pad** to **1**, then respawn player 2
> (**Player 2 → Spawn / remove**, twice).

Success reads:

```
[Coop] player 2 is on controller 1 ('<pad name>'): 23 keyboard/mouse binding(s) removed ...
[Coop] player 2 drives movement, dash, jump and attack from the pad alone.
```

The `ExcludeFromPlayer1` call that pins the pad away from player 1 runs **only** on that path —
which is why the muted state and the shared-control symptom always arrive together.

## What is still unverified

- **Player 2 actually moving from the pad.** Gamepad input cannot be synthesised, so this test can
  prove the keyboard no longer reaches player 2 and that the gates are open — it cannot press a
  pad. That last step needs a human with a controller.
- **Combat, damage and death for player 2.** Player 2 has no PlayerData, no health UI and no
  respawn; what happens when they are hit has not been tested.
