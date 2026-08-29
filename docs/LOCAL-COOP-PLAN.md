# Local co-op for Silksong — plan

**Goal:** two people, one PC, one sofa, two controllers.

**Status:** two-window co-op is BUILT and unit-tested (playtest still owed). Same-screen was
ruled out here on a measurement that turned out to be wrong — re-measured 2026-08-29, it is
feasible. See "Same-screen spike" below.

---

## What already exists

| Mod | Licence | What it does |
|---|---|---|
| [SSMP](https://github.com/Extremelyd1/SSMP) v0.3.1 | **LGPL-2.1-or-later** | Networked co-op: Steam invites, matchmaking with NAT hole-punching, direct IP, LAN |
| [SilklessCoop](https://www.nexusmods.com/hollowknightsilksong/mods/73) | — | Networked co-op |

Neither does same-screen local play. SSMP's README states *"Playing on the same local network
works out of the box"*, which is the opening this plan walks through.

## Why true split-screen is not the plan — **CORRECTED 2026-08-29, the measurement was wrong**

> 🔴 **The number below was never HeroController-specific, and the conclusion drawn from it
> does not hold.** Re-measured on 2026-08-29 — see "Same-screen spike" below. Kept in place
> rather than deleted, because the *shape* of the mistake is the useful part.

What this section originally said:

```
HeroController.instance call sites : 1487
```

`tools/ApiInspector`'s `xref` matches on **member name** and does not print the declaring type.
`instance` is the property name of *every* singleton in the game — `GameManager`, `UIManager`,
and dozens more. Re-running the identical query returns 1,947 references / 1,487 `CALL` lines
across all of them. None of it was attributable to `HeroController`.

The number that actually decides the question is how often `HeroController` reads the singleton
**inside its own code**, and that is measurable without ambiguity because `_instance` is a field:

```
HeroController's own IL                          : 24,008 instructions
  calls to HeroController.instance                :  0
  reads/writes of HeroController._instance        : 19  — ALL singleton plumbing:
      get_SilentInstance 10 · Awake 5 · OnDestroy 2 · get_UnsafeInstance 1 · SceneInit 1
```

Zero in movement, combat, physics or state machines. **`HeroController` drives itself through
`this`.** The 1,487 external call sites are outsiders asking *where is the hero* — they resolve
to player 1, which is exactly what is wanted.

Two-window co-op remains the SHIPPED route and the safe one. Same-screen is no longer ruled out.

## Same-screen spike — **RUN 2026-08-29. Verdict: feasible, three obstacles, all outside HeroController**

Read-only, via `tools/ApiInspector` against build 1.0.30000. Constraint: ONE process, player 1
stays the singleton, player 2 is the secondary character.

**What makes it possible**

1. **Self-reference: zero** (above). A clone runs its own dash, wall-cling, pogo and silk arts
   with nothing reimplemented.
2. **Input is per-instance.** `HeroController::UpdateMoveInput` reads
   `this.inputHandler.inputActions.MoveVector` — instance field, instance field, instance field.
   `inputHandler` is written by `SetupGameRefs` via `GetComponent`. Give the clone its own
   `InputHandler`/`HeroActions` with `IncludeDevices` pinned to one pad and it has independent
   input — and `ControllerLockModule` already performs exactly that binding.
3. **Hornet is an Addressables prefab.** `GameManager::LoadHeroPrefab` does
   `Addressables.LoadAssetAsync("Hero_Hornet")`. Spawning a second is `Instantiate`, not surgery.

**The three obstacles**

1. **`Awake` destroys the second `HeroController`.** It must be intercepted there. Re-read the
   branch polarity before writing the patch — the first read of it was of a truncated excerpt.
2. **`get_SilentInstance` lazily re-caches, and this is the trap.** When `_instance` is null it
   calls `FindObjectOfType<HeroController>()`, **stores the result**, fires `OnHeroInstanceSet`
   and `DontDestroyOnLoad`s it. `FindObjectOfType` returns an arbitrary match, so any patch that
   nulls `_instance` even briefly can hand the singleton to the clone. A `lastUpdate` guard
   limits the re-search to once per FixedUpdate cycle, which narrows the window — it does not
   close it. **Swap `_instance` synchronously in a prefix + finalizer pair; never null it and
   hope.** `OnHeroInstanceSet` has no subscribers outside `HeroController` itself (4 references,
   all internal), so nothing else reacts to the swap.
3. **Everything external follows player 1.** That is the requirement, not a defect — but it
   defines what player 2 does *not* get: the camera, the save and `PlayerData`, the health/silk
   UI, respawn, scene transitions, `GameManager.hero_ctrl`.

**So player 2 is:** a real Hornet with real physics and combat, sharing player 1's camera and
screen edge. Not an SSMP-style puppet. No health bar of its own, and it cannot walk off-screen.

---

## Phase 0 — Feasibility spike — **RUN 2026-08-10. Verdict: proceed.**

Two of the three questions passed. The one that failed did so for a reason this plan had
half-right and half-wrong, and it does not block Phase 1.

### (a) Two instances at once — **YES**, after one config change

Not because of Steam. Steam is a non-issue: both processes ran `SteamAPI_Init` independently and
both logged in as the same user. The blocker was **Unity's Force Single Instance**, declared as
`single-instance=` in `Hollow Knight Silksong_Data/boot.config`. The second process put up a
`Fatal error` dialog reading *"Another instance is already running"* and exited 0 before Unity
started — with BepInEx disabled, so neither BepInEx nor Steam was involved.

Remove that one line from `boot.config` and both instances run: two processes, ~730 MB each,
both to the title screen, both with Steam and BepInEx live. On a 24-thread / 30 GB box that is
comfortable. **The launcher in Phase 2 must strip `single-instance=` from the second copy's
`boot.config`** — it is a file inside the copied folder, so the original install is untouched.

### (b) SSMP with two clients from one machine — **NO, and a separate game folder does not fix it**

Determined by reading SSMP's source, not by running it. Two corrections to what this plan assumed:

- **Random collision is not the risk.** `AuthUtil.GenerateAuthKey` makes a 56-character key from a
  CSPRNG. Two independent copies will never collide by chance.
- **The IP address is not the risk either.** `ReplaceExistingSessionIfPresent` matches an incoming
  client against existing players on `UniqueClientIdentifier` *or* `AuthKey`, and for UDP that
  identifier is `EndPoint.ToString()` — IP **and port**. Two loopback clients get different
  ephemeral ports, so that branch does not fire.
- **The shared config file is the risk.** `FileUtil.GetConfigPath()` returns
  `<save dir>/ssmp`, and the save dir is `%LOCALAPPDATA%Low/Team Cherry/Hollow Knight
  Silksong/<SteamUserId>/` — keyed on the Steam user, **not on the install folder**. Both
  instances therefore load the same `modsettings.json` and present the *same* `AuthKey`. The
  `AuthKey` branch fires, and player 2 connecting **kicks player 1** rather than joining them.

So copying the game folder — the mitigation this plan proposed — changes nothing, because the
auth key does not live in the game folder. Any fix has to give the second instance a different
`AuthKey`: a different Steam account, a different Windows user, or swapping the key in
`modsettings.json` between the two launches.

### (c) Do both instances grab all gamepads — **yes, no exclusivity. Phase 1 is needed.**

Both processes loaded `xinput1_3.dll` and `Windows.Gaming.Input.dll` at the same time, and
neither loaded `dinput8.dll` — so nothing is using DirectInput's exclusive mode. While both games
were running, a *third* process read `XInputGetState` slot 0 successfully. Three concurrent
readers of one pad: nothing is claiming it.

**Not verified:** only one controller is connected to this machine, so "pad 2 drives instance 2
and not instance 1" has not been observed. Confirming that needs two pads and a human.

## Phase 1 — Controller Lock (~1 day) — **BUILT 2026-08-29. Playtest still owed.**

The known snag: both instances read **all** connected gamepads, so each Hornet answers to both
controllers.

Scope: restrict one game instance to one joystick.

- Config: `JoystickIndex` (**-1 = keyboard only**, 0 = all, 1 = first pad, 2 = second pad),
  defaulting to 0 so installing it changes nothing for existing users
- **-1 had to be added as a MODE, not left as an unoccupied index.** The plan below says
  `FindActiveDevice` only considers `IncludeDevices` once that list is non-empty — the corollary
  went unnoticed: an **empty** list makes it return `InputManager.ActiveDevice`, every pad. So
  "lock to a pad that is not plugged in" fails OPEN and hands that instance everything. Silence
  has to be stated outright, by filling the list with `InputDevice.Null`, a device that is never
  attached.
- The environment override `SILKSONG_JOYSTICK` wins over the config file, which is what lets two
  instances disagree while sharing one install folder. An unrecognised value is **ignored, not
  clamped**, because clamping `11` to `4` would produce exactly the fail-open case above.
- **Not legacy Unity input.** Silksong does not read gamepads through `UnityEngine.Input`, so
  `KeyCode.Joystick1Button0` and `"Joystick1Axis1"` have nothing to filter. It uses **InControl**,
  compiled into `Assembly-CSharp` (namespace `InControl`; `SharpDX.DirectInput.dll` beside it is
  InControl's dependency). Measured, not assumed.
- The filter point is InControl's own API. `PlayerActionSet.Update` resolves one device per frame
  as `Device ?? FindActiveDevice()` and hands it to every action; `FindActiveDevice` only
  considers devices in `IncludeDevices` once that list is non-empty. A one-entry `IncludeDevices`
  is therefore a hard restriction — still **filtering existing input, not reimplementing it**.
- The game never writes `IncludeDevices` itself (zero IL references), so nothing fights us.
- Keyboard is unaffected **by construction**: gamepad bindings are `DeviceBindingSource`, which
  reads the device it is handed, while `KeyBindingSource.GetState` ignores the device argument
  entirely and reads the keyboard directly.
- One hook covers everything: `Update` is declared only on the base `PlayerActionSet` and no
  subclass overrides it, so the patch catches `HeroActions` (gameplay *and* menus) and
  `PreMenuInputModuleActions` alike.

**Where it lives:** build it as a fifth module inside Silksong Tweaks first. The module system,
config binding, status reporting and UI come free, so the marginal cost is one file. Extract it
to a standalone mod only if it proves useful to people who do not want the tweaks — *extract on
the second use, not the first*.

**Licence:** Controller Lock does not link SSMP or use any of its code — it only filters input
inside its own process. It therefore stays **MIT**, like the rest of this repo. Keep it that way:
the moment we link SSMP, LGPL obligations attach.

**Definition of done:** two instances, two controllers, each Hornet responds only to its own pad,
and both players can move at the same time without input bleed. ⚠️ **Not met yet** — the code is
written and the mode resolution is unit-tested, but no two-pad session has been observed. The
solo-testable substitute is keyboard + one pad, and that has not been played either.

## Phase 2 — Launcher polish (optional, ~1 day)

Only worth doing if Phase 1 lands and the experience is actually fun.

- ~~A script that clones the game folder~~ — **done without the clone.** `packaging/local-coop.sh`
  launches both windows from ONE install folder: the per-process `SILKSONG_JOYSTICK` removes the
  reason to copy 7.7 GB. It lifts the `single-instance` guard, restores `boot.config` through a
  trap, blanks the SSMP auth key between launches, and in `--keyboard` mode hands focus back to
  window 1.
- ~~Document the whole flow in `docs/LOCAL-COOP.md` for users~~ — **written**, including its
  untested parts.
- Still open: positioning the two windows side by side, and `RunInBackground` (shipped) proving
  sufficient for a window that has lost focus.

## Phase 3 — Upstream local support to SSMP (days–weeks)

Better UX than two windows, but a different kind of work: collaboration, not just code.

**Approach:**

1. Open an issue on [SSMP](https://github.com/Extremelyd1/SSMP/issues) describing local co-op
   and asking whether the maintainer wants it upstream **before writing anything**. A rejected
   PR after two weeks of work is the failure mode to avoid.
2. Read [CONTRIBUTING.md](https://github.com/Extremelyd1/SSMP/blob/main/CONTRIBUTING.md) and
   follow their conventions rather than ours.
3. Likely shape: a "local player" input source alongside the network one, so a second puppet is
   driven by a gamepad instead of by packets. SSMP already renders and animates remote players —
   the work is feeding that pipeline from local input, not building it.
4. Note the camera problem honestly: with both players on one screen, one camera must frame both,
   or player 2 is capped to the host's view. This is the part most likely to make the maintainer
   say no, so raise it in the issue rather than discovering it in review.

**Licence:** contributions to SSMP are **LGPL-2.1-or-later**, not MIT. That is fine and normal —
but it means code written for upstream cannot simply be copied back into this MIT repo. Decide
where a piece of work lives *before* writing it.

---

## Order and rationale

```
Phase 0  spike            1 hour     can kill everything
Phase 1  Controller Lock  ~1 day     playable local co-op
Phase 2  launcher         ~1 day     optional polish
Phase 3  upstream         weeks      better UX, needs buy-in
```

Phases 0–2 are entirely within our control and produce something playable. Phase 3 depends on
another maintainer, so it must never be on the critical path for having local co-op working.

## Open questions

1. ~~**Does SSMP tolerate two clients from one machine?**~~ **No** — both instances present the
   same `AuthKey` from a save-dir-scoped `modsettings.json`, and the second connection kicks the
   first. See Phase 0 (b). Copying the game folder does not help.
2. ~~**Does Silksong grab exclusive access to gamepads?**~~ **No** — nothing claims a pad
   exclusively, so the filtering in Phase 1 is required. See Phase 0 (c).
3. **What is SSMP's minimum viable topology for localhost?** Direct IP to `127.0.0.1:26960`,
   avoiding the matchmaking service entirely. Untested — blocked behind question 5.
4. **Is two-window co-op actually fun?** Worth an honest answer after Phase 1 before investing in
   Phase 2 or 3.
5. **How do we give instance 2 a different SSMP `AuthKey`?** The blocker from Phase 0 (b).
   **Implemented, still untested.** `local-coop.sh` blanks `AuthKey` in `modsettings.json`
   between the two launches and lets SSMP mint its own — it validates on startup and regenerates
   when the stored key is invalid, so no key is ever hand-crafted. Whether that survives a real
   two-window session has not been observed, and it is the first thing to suspect if player 2
   kicks player 1. The robust fix remains a per-instance config path upstream in SSMP.
6. **Does one pad really drive only one Hornet?** Phase 1's definition of done. **Still open** —
   needs two controllers and a human; this machine has one pad. The configuration that *is*
   testable solo is keyboard + pad (`--keyboard`), and it is the one to run first.
7. **Does the game pause itself when its window loses focus?** `Application.runInBackground` is
   forced on, which covers Unity pausing an unfocused window — but a game that pauses itself on
   `OnApplicationFocus` would need a different hook. Unknown until window 2 is watched while
   window 1 has focus.
