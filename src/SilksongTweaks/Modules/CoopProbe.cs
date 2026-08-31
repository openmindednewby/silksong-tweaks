using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using InControl;
using SilksongTweaks.Rules;
using UnityEngine;

namespace SilksongTweaks.Modules
{
    /// <summary>
    /// Watches player 2 for a few seconds after they spawn and says WHICH LAYER is dead.
    ///
    /// This exists because "the second player cannot move, the gamepad does nothing" has four
    /// completely different causes that are indistinguishable from the sofa, and the log we had
    /// could not separate them. It reported 31 healthy pad bindings, no dead essential action and
    /// three open input gates -- every instrument green -- next to a Hornet that stood still.
    /// Every one of those instruments measures a STATIC fact at spawn time; none of them watches
    /// a stick actually being pushed.
    ///
    /// The four layers, in the order input travels:
    ///
    ///   SUPPLY      the pad reaches player 2's action set        (PlayerAction.Value changes)
    ///   DEMAND      the hero agrees to read the action set       (HeroController.move_input)
    ///   PHYSICS     the read input reaches the rigidbody         (transform.position)
    ///   BODY        player 2 still exists and is enabled         (the clone, HeroController)
    ///
    /// Only a sample taken WHILE someone holds the stick can tell those apart, and I cannot hold
    /// a stick: gamepad input cannot be synthesised on Windows, which is the one gap the rest of
    /// the co-op test could not close. So the mod holds the instrument instead and prints a
    /// verdict a human can read back without knowing any of this.
    ///
    /// Nothing here changes behaviour. Every access is wrapped, because a diagnostic that throws
    /// inside a coroutine would take the leash down with it -- a probe must never be able to
    /// break the thing it is watching.
    /// </summary>
    internal sealed class CoopProbe
    {
        /// <summary>How long to watch. Long enough to pick up a pad, short enough not to spam.</summary>
        private const float WatchSeconds = 20f;

        private const float SampleSeconds = 0.25f;

        /// <summary>A heartbeat even when nothing changed, so silence is never ambiguous.</summary>
        private const float HeartbeatSeconds = 4f;

        /// <summary>Below this a stick reading is noise, not a push.</summary>
        private const float AxisDeadZone = 0.2f;

        /// <summary>Below this a position change is drift or the leash, not walking.</summary>
        private const float MovedEpsilon = 0.05f;

        private readonly ManualLogSource _log;

        private FieldInfo _moveInput;
        private FieldInfo _verticalInput;
        private FieldInfo _acceptingInput;
        private FieldInfo _cState;
        private FieldInfo _stateAttacking;
        private FieldInfo _stateDashing;
        private FieldInfo _relinquished;
        private FieldInfo _heroState;
        private FieldInfo _attackCooldown;
        private FieldInfo _dashCooldown;
        private FieldInfo _airDashed;
        private FieldInfo _animControlEnabled;
        private FieldInfo _animWaitingToEnter;
        private FieldInfo _animActorState;
        private FieldInfo _isGameplayScene;
        private MethodInfo _isInputBlocked;
        private bool _resolved;
        private bool _usable;

        public CoopProbe(ManualLogSource log) => _log = log;

        /// <summary>
        /// Samples player 2 for <see cref="WatchSeconds"/> and closes with a one-line verdict
        /// naming the first layer that never came alive.
        /// </summary>
        public IEnumerator Watch(GameObject player2, InputHandler handler)
        {
            if (!Resolve()) yield break;

            var hero2 = player2 != null ? player2.GetComponent<HeroController>() : null;
            if (hero2 == null) yield break;

            var actions = handler != null
                ? AccessTools.DeclaredField(typeof(InputHandler), "inputActions")
                    ?.GetValue(handler) as PlayerActionSet
                : null;

            _log.LogInfo(
                "[Coop probe] watching player 2 for 20s. PUSH THE STICK NOW - this is the only "
                + "test that can tell a pad that never arrives from a hero that will not read it.");

            var padSeen = false;
            var demandSeen = false;
            var movedSeen = false;
            var bodyLost = false;

            var elapsed = 0f;
            var sinceHeartbeat = HeartbeatSeconds;
            var previousLine = string.Empty;
            var previousPos = player2.transform.position;
            var previousP1 = previousPos;

            while (elapsed < WatchSeconds)
            {
                yield return new WaitForSeconds(SampleSeconds);
                elapsed += SampleSeconds;
                sinceHeartbeat += SampleSeconds;

                if (player2 == null || hero2 == null)
                {
                    bodyLost = true;
                    _log.LogWarning(
                        $"[Coop probe] t={elapsed:0.0}s player 2 NO LONGER EXISTS. Something "
                        + "destroyed the clone; that is the failure, not the pad.");
                    break;
                }

                var pad = ReadPad(actions);
                var moved = Vector3.Distance(player2.transform.position, previousPos);
                previousPos = player2.transform.position;

                // Player 1 measured at the SAME instants, because "player 2 travels less
                // distance" is a comparison and there was nothing here to compare against. Same
                // tick, so the two numbers need no assumption about frame rate to be read
                // side by side.
                var hero1 = HeroController.UnsafeInstance;
                var p1Moved = 0f;
                var gap = 0f;

                if (hero1 != null)
                {
                    p1Moved = Vector3.Distance(hero1.transform.position, previousP1);
                    previousP1 = hero1.transform.position;
                    gap = hero1.transform.position.x - player2.transform.position.x;
                }

                if (pad.Peak >= AxisDeadZone) padSeen = true;
                if (Mathf.Abs(ReadFloat(_moveInput, hero2)) >= AxisDeadZone) demandSeen = true;
                if (moved >= MovedEpsilon) movedSeen = true;

                var line =
                    $"body={(player2.activeInHierarchy ? "alive" : "INACTIVE")} "
                    + $"hero={(hero2.enabled ? "on" : "OFF")} "
                    + $"handler={(ReferenceEquals(HeroInputHandler(hero2), handler) ? "own" : "SHARED")} "
                    + $"| pad dev='{DescribeDevice(actions)}' {pad.Text} "
                    + $"| gates accept={Flag(_acceptingInput, hero2)} "
                    + $"gameplay={Flag(_isGameplayScene, hero2)} "
                    + $"blocked={Blocked(hero2)} "
                    + $"| {AttackGates(hero2)} "
                    + $"| {AnimationGates(hero2)} "
                    + $"| hero move={ReadFloat(_moveInput, hero2):0.00} "
                    + $"vert={ReadFloat(_verticalInput, hero2):0.00} "
                    + $"| stepped={moved:0.00} p1stepped={p1Moved:0.00} gap={gap:0.0}";

                if (line == previousLine && sinceHeartbeat < HeartbeatSeconds) continue;

                previousLine = line;
                sinceHeartbeat = 0f;
                _log.LogInfo($"[Coop probe] t={elapsed:0.0}s {line}");
            }

            Verdict(bodyLost, padSeen, demandSeen, movedSeen);
        }

        /// <summary>
        /// Names the FIRST layer that never came alive, in the order input travels, and says what
        /// to do about it.
        ///
        /// Ordered on purpose: a hero that never read input and a body that never moved look
        /// identical from the sofa, and reporting both would leave the reader to guess which one
        /// is the cause. The first dead layer is the cause; everything after it is a symptom.
        /// </summary>
        private void Verdict(bool bodyLost, bool padSeen, bool demandSeen, bool movedSeen)
        {
            if (bodyLost)
            {
                _log.LogWarning(
                    "[Coop probe] VERDICT: BODY. Player 2 was destroyed while being watched, so "
                    + "no amount of input would have shown. Report this line.");
                return;
            }

            if (!padSeen)
            {
                _log.LogWarning(
                    "[Coop probe] VERDICT: SUPPLY. No pad axis ever left its dead zone. Either "
                    + "the stick was not pushed during the 20s, or player 2's action set is not "
                    + "reading that controller. If you DID push it: the pad number is wrong "
                    + "(Player 2 pad in the panel), or the pad is the one player 1 is using.");
                return;
            }

            if (!demandSeen)
            {
                _log.LogWarning(
                    "[Coop probe] VERDICT: DEMAND. The pad reached player 2's action set, but the "
                    + "hero never turned it into movement. The input is arriving and being "
                    + "ignored - this is HeroController refusing to read, not the controller.");
                return;
            }

            if (!movedSeen)
            {
                _log.LogWarning(
                    "[Coop probe] VERDICT: PHYSICS. Player 2 read the stick (move_input changed) "
                    + "and did not move. Their FixedUpdate is being cut short - look for a "
                    + "NullReferenceException in HeroController.FixedUpdate above this line.");
                return;
            }

            _log.LogInfo(
                "[Coop probe] VERDICT: player 2 read the pad and moved. Same-screen co-op works.");
        }

        /// <summary>
        /// Resolves the fields the probe reads, once, and DISABLES itself if any is missing.
        ///
        /// Separate from the module's own resolution rather than shared with it: this is
        /// diagnostic-only, and a rename of an internal field must grey out the probe, never the
        /// spawn. The module fails closed on its own targets; the probe fails silent on these.
        /// </summary>
        private bool Resolve()
        {
            if (_resolved) return _usable;

            _resolved = true;

            var hero = typeof(HeroController);
            _moveInput = AccessTools.DeclaredField(hero, "move_input");
            _verticalInput = AccessTools.DeclaredField(hero, "vertical_input");
            _acceptingInput = AccessTools.DeclaredField(
                hero, HookTargets.HeroControllerAcceptingInput.Member);
            _isGameplayScene = AccessTools.DeclaredField(
                hero, HookTargets.HeroControllerIsGameplayScene.Member);
            _isInputBlocked = AccessTools.Method(
                hero, HookTargets.HeroControllerIsInputBlocked.Member);

            // The attack/dash gates, resolved LENIENTLY. Movement and attack are read through
            // different gates -- LookForInput checks none of what CanAttackAction checks -- which
            // is how player 2 ends up walking normally and never swinging. Missing ones print '?'
            // rather than switching the probe off: a half-readable diagnostic still names a layer.
            var anim = typeof(HeroAnimationController);
            _animControlEnabled = AccessTools.DeclaredField(
                anim, "<controlEnabled>k__BackingField");
            _animWaitingToEnter = AccessTools.DeclaredField(anim, "waitingToEnter");
            _animActorState = AccessTools.DeclaredField(anim, "<actorState>k__BackingField");

            _cState = AccessTools.DeclaredField(hero, "cState");
            _relinquished = AccessTools.DeclaredField(hero, "controlReqlinquished");
            _heroState = AccessTools.DeclaredField(hero, "hero_state");
            _attackCooldown = AccessTools.DeclaredField(hero, "attack_cooldown");
            _dashCooldown = AccessTools.DeclaredField(hero, "dashCooldownTimer");
            _airDashed = AccessTools.DeclaredField(hero, "airDashed");

            var states = _cState != null ? _cState.FieldType : null;

            if (states != null)
            {
                _stateAttacking = AccessTools.DeclaredField(states, "attacking");
                _stateDashing = AccessTools.DeclaredField(states, "dashing");
            }

            _usable = _moveInput != null && _verticalInput != null && _acceptingInput != null
                && _isGameplayScene != null && _isInputBlocked != null;

            if (!_usable)
            {
                _log.LogWarning(
                    "[Coop probe] not available: HeroController's input fields were renamed by a "
                    + "game update. Co-op itself is unaffected; only the diagnostic is off.");
            }

            return _usable;
        }

        /// <summary>
        /// Reads every essential action's live value, and the largest of them.
        ///
        /// The peak is what decides SUPPLY, and it is a maximum rather than a sum because a stick
        /// pushed fully left reads 1.00 on Left and 0.00 on Right: a sum would be identical for
        /// "one axis pushed hard" and "four axes twitching", and only the first means the pad is
        /// connected to this player.
        /// </summary>
        private static PadReading ReadPad(PlayerActionSet actions)
        {
            if (actions == null || actions.Actions == null)
                return new PadReading("no action set", 0f);

            var parts = new List<string>();
            var peak = 0f;

            foreach (var action in actions.Actions)
            {
                if (action == null || !CoopRules.IsEssentialAction(action.Name)) continue;

                var value = Mathf.Abs(action.Value);
                if (value > peak) peak = value;

                parts.Add($"{action.Name}={value:0.00}");
            }

            return parts.Count == 0
                ? new PadReading("no essential actions", 0f)
                : new PadReading(string.Join(" ", parts.ToArray()), peak);
        }

        private static string DescribeDevice(PlayerActionSet actions)
        {
            if (actions == null) return "none";

            var device = actions.Device ?? actions.ActiveDevice;
            return device == null || device == InputDevice.Null ? "NONE" : device.Name;
        }

        private static InputHandler HeroInputHandler(HeroController hero) =>
            AccessTools.DeclaredField(
                typeof(HeroController), HookTargets.HeroControllerInputHandlerField.Member)
                ?.GetValue(hero) as InputHandler;

        private float ReadFloat(FieldInfo field, HeroController hero)
        {
            var value = field.GetValue(hero);
            return value is float number ? number : 0f;
        }

        /// <summary>
        /// The gates CanAttackAction and CanDash read, which movement does not.
        ///
        /// Every one of these is inherited by player 2 from the live hero they were cloned from,
        /// and every one is cleared by code the game runs on HeroController.instance alone. A
        /// latch that arrives stuck therefore stays stuck, and it presents as a Hornet who walks
        /// perfectly and cannot attack.
        /// </summary>
        private string AttackGates(HeroController hero)
        {
            var states = _cState != null ? _cState.GetValue(hero) : null;

            return $"atk={Bit(_stateAttacking, states)} dashing={Bit(_stateDashing, states)} "
                + $"relinq={Bit(_relinquished, hero)} state={Num(_heroState, hero)} "
                + $"atkCd={Num(_attackCooldown, hero)} dashCd={Num(_dashCooldown, hero)} "
                + $"airDashed={Bit(_airDashed, hero)}";
        }

        /// <summary>
        /// The two flags that gate HeroAnimationController::Update, plus what it thinks it is
        /// playing. An animator that is never updated reports a state that never changes.
        /// </summary>
        private string AnimationGates(HeroController hero)
        {
            var anim = hero != null ? hero.GetComponent<HeroAnimationController>() : null;

            return $"animOn={Bit(_animControlEnabled, anim)} "
                + $"animWait={Bit(_animWaitingToEnter, anim)} "
                + $"animState={Num(_animActorState, anim)}";
        }

        private static string Bit(FieldInfo field, object target)
        {
            if (field == null || target == null) return "?";
            return (bool)field.GetValue(target) ? "1" : "0";
        }

        private static string Num(FieldInfo field, object target)
        {
            if (field == null || target == null) return "?";

            var value = field.GetValue(target);
            return value is float number ? number.ToString("0.00") : value.ToString();
        }

        private static int Flag(FieldInfo field, HeroController hero) =>
            field.GetValue(hero) is bool flag && flag ? 1 : 0;

        private int Blocked(HeroController hero) =>
            _isInputBlocked.Invoke(hero, null) is bool flag && flag ? 1 : 0;

        private readonly struct PadReading
        {
            public PadReading(string text, float peak)
            {
                Text = text;
                Peak = peak;
            }

            public string Text { get; }

            public float Peak { get; }
        }
    }
}
