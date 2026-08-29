# Local co-op — how to run it

Two people, one PC, one install folder. Silksong runs twice; [SSMP](https://thunderstore.io/c/hollow-knight-silksong/p/SSMP/SSMP/)
connects the two windows over `127.0.0.1`; Silksong Tweaks decides which input each window hears.

> **Status: built and unit-tested, not yet played.** The parts that can be verified without a
> second human are verified — the InControl behaviour is read out of the game's own IL, and the
> mode resolution has tests. The parts that need a sofa are marked **untested** below. Please
> read those before assuming this works.

---

## Requirements

- Silksong Tweaks installed (this mod)
- SSMP installed in `BepInEx/plugins`, and **run once in a single instance** so its settings file
  exists
- Git Bash (the launcher is a shell script) and Python on `PATH`

## Run it

```bash
./packaging/local-coop.sh --keyboard    # player 1 keyboard, player 2 pad
./packaging/local-coop.sh               # player 1 pad 1, player 2 pad 2
```

Then: **window 1** → Start Multiplayer → Host. **window 2** → Join `127.0.0.1` on the port
window 1 shows.

The launcher lifts Unity's `single-instance` guard, launches both windows, and restores
`boot.config` on the way out — including on Ctrl-C, via a trap. The install ends up
byte-identical to how it started.

---

## The two configurations

| | window 1 | window 2 | tested? |
|---|---|---|---|
| `--keyboard` | keyboard | pad 1 | mode resolution yes, play **no** |
| default | pad 1 | pad 2 | **no** — needs two pads, this machine has one |

Both windows read the same `BepInEx/config` file, so they cannot disagree through configuration.
They disagree through the environment: the launcher sets `SILKSONG_JOYSTICK` per process, and
`ControllerLock` prefers it over the config file. That is what makes one install folder enough
instead of a 7.7 GB copy.

```
SILKSONG_JOYSTICK=keyboard   (or -1)   mute every pad in this process
SILKSONG_JOYSTICK=0                    every pad, exactly like vanilla
SILKSONG_JOYSTICK=1                    only the first pad
SILKSONG_JOYSTICK=2                    only the second pad
```

An unrecognised value is **ignored, not clamped**, and the mod says so in the log. `=11` does not
become "pad 4"; it falls back to the config file. A pad index nobody occupies is not a way to
ask for silence — see below.

---

## Keep window 1 focused

In `--keyboard` mode this is not a nicety.

**The keyboard cannot be filtered per instance.** That is a fact about InControl, not a gap in
the mod. Gamepad bindings are `DeviceBindingSource` and read whichever device they are handed, so
restricting the device list works on them. Keyboard bindings are `KeyBindingSource`, and its
`GetState(device)` never reads its device argument — it goes straight to `KeyCombo.IsPressed`.
Verified in the IL of `Assembly-CSharp.dll`, build 1.0.30000.

So both windows hear the keyboard, and the only thing separating them is that **Unity delivers
key input to the focused window only**. Focus *is* the isolation. The launcher leaves window 1
focused for exactly that reason. Click window 2 and player 1's keys start driving player 2 as
well as the pad.

The pad is unaffected by focus, which is why the pad player is the one in the background window.

### Why the background window does not freeze

Unity stops calling `Update` on an unfocused window by default, which would freeze player 2 the
instant player 1 clicked their own window. The mod sets `Application.runInBackground` on startup
and re-asserts it every frame — `General / RunInBackground` in the config, on by default.

If window 2 still stalls when it loses focus, that is the game pausing *itself* rather than Unity
pausing it, which is a different problem needing a different hook. The log line tells the two
apart:

```
[Info: Silksong Tweaks] runInBackground was off; forcing it on so an unfocused window keeps simulating.
```

---

## Why keyboard-only is its own mode

The obvious way to say "this window hears no pad" is to point it at a pad that does not exist.
That does the **opposite**.

`InControl.PlayerActionSet.FindActiveDevice` returns `InputManager.ActiveDevice` — every pad —
whenever `IncludeDevices` and `ExcludeDevices` are *both empty*. An empty list fails **open**. So
asking for pad 4 on a one-pad machine finds no device, leaves the list empty, and hands the
window every pad on the system.

Keyboard-only therefore fills the list with `InputDevice.Null`, a device that is never attached.
The list is non-empty, so InControl honours it; nothing matches, so every gamepad action reads as
unpressed. It is the only way to express "no pad" in InControl's own API.

---

## When it goes wrong

**First, read the log.** Each instance states the mode it resolved to, with its process id:

```bash
grep ControllerLock "D:/SteamLibrary/steamapps/common/Hollow Knight Silksong/BepInEx/LogOutput.log"
```

```
[Info : Silksong Tweaks] [ControllerLock] pid 12345: keyboard only (from SILKSONG_JOYSTICK=keyboard)
[Info : Silksong Tweaks] [ControllerLock] pid 23456: pad 1 (from SILKSONG_JOYSTICK=1)
```

Two lines, two different modes, is what a working session looks like. One line, or two identical
modes, is the bug.

> ⚠️ Both instances share one install folder and therefore one `LogOutput.log`. BepInEx holds
> that file open, so the second instance may not reach it — if only one line appears, check the
> second window's own console before concluding the override was ignored.

| Symptom | Where to look |
|---|---|
| Both Hornets answer to one input | The two log lines above. Same mode twice = the override did not take |
| Player 2 kicks player 1 out of the session | SSMP auth key. The launcher blanks it between launches; if its settings file was missing, the launcher says so |
| Window 2 freezes when you click window 1 | `RunInBackground`, and the log line above |
| Keyboard drives both Hornets | Window 2 has focus. Click window 1 |
| A pad drives the wrong Hornet | Swap `1` and `2`; InControl orders devices by attach order, not by port |

---

## Known limits

- **Two pads have never been observed working.** This machine has one. The two-pad path is
  written and its mode resolution is tested, but "pad 2 drives window 2 and not window 1" has
  not been seen happening.
- **The SSMP auth-key blanking has not been exercised end to end.** It is written from a reading
  of SSMP's source — SSMP regenerates a key when the stored one fails validation — but a real
  two-window session has not confirmed it. If player 2 kicks player 1, this is the first suspect.
- **Focus is the keyboard's only isolation**, so window 2 cannot be given its own keyboard half.
  Splitting one keyboard between two windows would mean intercepting `KeyBindingSource` itself,
  which is a different piece of work.
- One save, one Steam account, one screen each. This is two windows, not split-screen — see
  [LOCAL-COOP-PLAN.md](LOCAL-COOP-PLAN.md) for why split-screen is not the route.
