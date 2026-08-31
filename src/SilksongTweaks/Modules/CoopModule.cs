using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using InControl;
using SilksongTweaks.Rules;
using UnityEngine;

namespace SilksongTweaks.Modules
{
    /// <summary>
    /// Same-screen local co-op: a second Hornet in the SAME window, sharing one camera.
    ///
    /// WHY THIS IS POSSIBLE AT ALL. The obvious objection is that HeroController is a singleton,
    /// so a second one cannot work. That was measured rather than assumed, and it is false: in
    /// HeroController's own 24,008 IL instructions there are ZERO calls to HeroController.instance
    /// and 19 touches of the _instance field, every one of them singleton plumbing
    /// (get_SilentInstance 10, Awake 5, OnDestroy 2, get_UnsafeInstance 1, SceneInit 1). Movement,
    /// combat, dashing, wall-clinging and pogo all reach their own state through <c>this</c>. A
    /// second HeroController therefore drives itself, and only the plumbing has to be negotiated.
    ///
    /// HOW PLAYER 2 SURVIVES ITS OWN Awake. Read out of the game's IL:
    ///
    ///     if (_instance == null) { _instance = this; OnHeroInstanceSet?.Invoke(_instance);
    ///                              DontDestroyOnLoad(this); HeroUtility.Reset(); }
    ///     else if (this != _instance) { Destroy(gameObject); return; }
    ///     ... full initialisation: SetupGameRefs, SetupPools, ...
    ///
    /// The clone dies in the second branch, but only because _instance is occupied. Null the
    /// field for the duration of one Instantiate and the clone takes the FIRST branch instead:
    /// it claims the singleton, runs its complete initialisation, and we hand the field straight
    /// back to player 1. No Harmony patch is involved, which is the whole point — there is no
    /// prefix to silently stop matching when the game updates.
    ///
    /// WHY THE WINDOW IS CLOSED SYNCHRONOUSLY, IN A finally. get_SilentInstance lazily RE-CACHES:
    /// when _instance is null it calls FindObjectOfType&lt;HeroController&gt;(), stores whatever
    /// arbitrary hero it finds, fires OnHeroInstanceSet and DontDestroyOnLoads it. So a null
    /// _instance that outlives our call by even one frame can hand the singleton to player 2
    /// permanently. Object.Instantiate runs Awake synchronously before it returns, so the window
    /// is exactly one call long, and the finally means an exception cannot leave it open.
    ///
    /// WHAT PLAYER 2 IS NOT. Roughly 1,487 call sites across the game read HeroController.instance,
    /// and every one of them keeps following player 1 — which is the REQUIREMENT here ("player 1
    /// is the main"), not a defect. Player 2 gets no camera of their own, no PlayerData, no health
    /// UI and no respawn. They are a second body on player 1's screen.
    ///
    /// HOW PLAYER 2 STOPS MIRRORING PLAYER 1. A clone copies fields, so player 2's HeroController
    /// inherited player 1's <c>inputHandler</c> reference and both read the same sticks — one
    /// press, two Hornets. Every input path in HeroController goes through that INSTANCE field
    /// (21 methods, measured: UpdateMoveInput, Update, FixedUpdate, IsPressingOnlyDown and
    /// LookForInput for movement; Dash, HeroDash, HeroDashPressed and CanWallScramble for the
    /// dash; DoAttack and CanAttackAction for the needle — and ZERO singleton getters among
    /// them). So the separation is a field assignment, not a patch: build a second InputHandler
    /// and hand it to player 2. That handler is created with the SAME adoption window as the
    /// spawn, because InputHandler is a ManagerSingleton too.
    ///
    /// THE PART THAT IS NOT OBVIOUS. Giving that second handler a pad is NOT sufficient.
    /// InControl resolves one device per action set and hands it to each binding, but a
    /// KeyBindingSource ignores the device entirely and reads the keyboard directly — so player
    /// 2 would still answer to WASD, which is the original defect exactly, now wearing the fix's
    /// clothes. The keyboard cannot be filtered, so player 2's keyboard and mouse bindings are
    /// REMOVED, and player 1's set is told to exclude player 2's pad. Two players, two devices,
    /// one window.
    /// </summary>
    public sealed class CoopModule : ModuleBase
    {
        /// <summary>
        /// Used only when the camera cannot be read. Silksong's gameplay camera is orthographic
        /// and never re-zooms, so this stands in for a measurement, not for a preference.
        /// </summary>
        private const float FallbackHalfHeight = 8f;

        private const float FallbackAspect = 16f / 9f;

        private ConfigEntry<bool> _leash;
        private ConfigEntry<float> _margin;
        private ConfigEntry<int> _pad;

        private FieldInfo _instanceField;
        private FieldInfo _heroInputHandlerField;
        private FieldInfo _inputActionsField;
        private MethodInfo _setSingletonInstance;
        private MethodInfo _hardRemoveBinding;
        private MethodInfo _loadSavedBindings;
        private FieldInfo _hasSetupField;
        private FieldInfo _heroActionsBroadcast;
        private FieldInfo _acceptingInputField;
        private FieldInfo _isGameplaySceneField;
        private MethodInfo _acceptInput;
        private MethodInfo _isInputBlocked;
        private MethodInfo _setActionSetDevice;

        private GameObject _player2;

        /// <summary>
        /// Player 2's Rigidbody2D, resolved lazily by the leash rather than at spawn: the
        /// spawn runs inside the singleton adoption window, and nothing that is not required
        /// to be in there goes in there.
        /// </summary>
        private Rigidbody2D _player2Body;
        private Coroutine _leashLoop;
        private Coroutine _probeLoop;
        private Coroutine _sceneWatch;
        private Coroutine _padAdoptLoop;
        private int _gateReopens;
        private int _latchClears;
        private int _leashClamps;
        private int _collisionPairs;
        private int _animGateFixes;
        private FieldInfo _animControlEnabled;
        private FieldInfo _animWaitingToEnter;
        private FieldInfo _relinquishedField;

        /// <summary>Player 2's own handler. Null while they are still sharing player 1's.</summary>
        private InputHandler _player2Input;

        /// <summary>Player 1's action set, remembered only so the exclusion can be undone.</summary>
        private PlayerActionSet _player1Actions;

        /// <summary>The pad taken away from player 1 and given to player 2.</summary>
        private InputDevice _player2Device;

        public override string Id => "Coop";

        public override string DisplayName => "Same-screen co-op (experimental)";

        public override string Description =>
            "Spawns a second Hornet in this window, sharing player 1's camera. Player 1 stays " +
            "the real hero: the save, the health bar and the camera all follow them.";

        protected override void BindSettings(ConfigFile config)
        {
            _leash = config.Bind(Id, "KeepPlayer2OnScreen", true,
                "Stop player 2 walking off the edge of the shared camera.");

            _margin = config.Bind(Id, "EdgeMargin", CoopRules.DefaultMargin,
                "How far inside the screen edge player 2 is held, as a fraction of the view.");

            AddRow(new ButtonRow("Player 2",
                "Adds or removes the second Hornet. Nothing spawns until you press this.",
                "Spawn / remove", TogglePlayer2));

            AddRow(new BoolRow("Keep on screen",
                "Player 2 cannot leave the shared camera. Off means they can walk out of view "
                + "and you will not be able to see them.", _leash));

            AddRow(new FloatRow("Edge margin",
                "How far inside the screen edge player 2 is stopped. Higher keeps them further in.",
                _margin, CoopRules.MinMargin, CoopRules.MaxMargin, "0.00"));

            // There is no keyboard option here, and that is a finding rather than an omission.
            // Player 2 on the keyboard is impossible in ONE window: InControl's keyboard bindings
            // ignore the device they are handed, so both Hornets would read the same keys. Player
            // 1 keeps the keyboard; player 2 needs a pad.
            _pad = config.Bind(Id, "Player2Controller", CoopRules.Player2PadDefault,
                new ConfigDescription(
                    "Which controller drives player 2. 1 = the first pad attached, 2 = the "
                    + "second. Player 2 never reads the keyboard - that stays player 1's - so "
                    + "with no controller plugged in, player 2 spawns but cannot move.",
                    new AcceptableValueRange<int>(1, ControllerRules.MaxIndex)));

            AddRow(new IntRow("Player 2 pad",
                "The controller player 2 answers to. Player 1 keeps the keyboard and every other "
                + "pad. Takes effect the next time player 2 is spawned.",
                _pad, 1, ControllerRules.MaxIndex, DescribePad));
        }

        /// <summary>
        /// Nothing is patched. This only resolves the singleton field the adoption swaps, so a
        /// game update that renames it greys the row out with a reason instead of spawning a
        /// hero the game deletes on the next frame.
        /// </summary>
        protected override TweakStatus Apply(Harmony harmony)
        {
            var type = AccessTools.TypeByName(HookTargets.HeroControllerAwake.DeclaringType);
            if (type == null)
                return TweakStatus.Unavailable("HeroController not found");

            _instanceField = AccessTools.DeclaredField(
                type, HookTargets.HeroControllerInstanceField.Member);

            if (_instanceField == null)
                return TweakStatus.Unavailable("HeroController._instance not found");

            if (AccessTools.DeclaredMethod(type, HookTargets.HeroControllerAwake.Member) == null)
                return TweakStatus.Unavailable("HeroController.Awake not found");

            _heroInputHandlerField = AccessTools.DeclaredField(
                type, HookTargets.HeroControllerInputHandlerField.Member);

            if (_heroInputHandlerField == null)
                return TweakStatus.Unavailable("HeroController.inputHandler not found");

            // The demand side. Giving player 2 their own input is only half the job -- the hero
            // also has to be willing to READ it, and these four are how that is checked and,
            // where it is safe to, corrected. See OpenInputGates.
            _acceptingInputField = AccessTools.DeclaredField(
                type, HookTargets.HeroControllerAcceptingInput.Member);

            if (_acceptingInputField == null)
                return TweakStatus.Unavailable("HeroController.acceptingInput not found");

            // Resolved leniently, unlike the gate above: this is a repair for a latch that may or
            // may not be the one sticking, and a rename of it must not be able to fail a spawn.
            _relinquishedField = AccessTools.DeclaredField(type, "controlReqlinquished");

            // The two flags that gate the ENTIRE animation update, read out of
            // HeroAnimationController::Update:
            //
            //     if (controlEnabled && !waitingToEnter) UpdateAnimation();
            //
            // controlEnabled is an auto-property with no IL callers of its setter, so the backing
            // field is the storage rather than a shortcut past behaviour.
            var anim = typeof(HeroAnimationController);
            _animControlEnabled = AccessTools.DeclaredField(
                anim, "<controlEnabled>k__BackingField");
            _animWaitingToEnter = AccessTools.DeclaredField(anim, "waitingToEnter");

            _isGameplaySceneField = AccessTools.DeclaredField(
                type, HookTargets.HeroControllerIsGameplayScene.Member);

            if (_isGameplaySceneField == null)
                return TweakStatus.Unavailable("HeroController.isGameplayScene not found");

            _acceptInput = AccessTools.Method(type, HookTargets.HeroControllerAcceptInput.Member);

            if (_acceptInput == null)
                return TweakStatus.Unavailable("HeroController.AcceptInput not found");

            _isInputBlocked = AccessTools.Method(
                type, HookTargets.HeroControllerIsInputBlocked.Member);

            if (_isInputBlocked == null)
                return TweakStatus.Unavailable("HeroController.IsInputBlocked not found");

            var handlerType = AccessTools.TypeByName(
                HookTargets.InputHandlerInputActions.DeclaringType);

            if (handlerType == null)
                return TweakStatus.Unavailable("InputHandler not found");

            _inputActionsField = AccessTools.DeclaredField(
                handlerType, HookTargets.InputHandlerInputActions.Member);

            if (_inputActionsField == null)
                return TweakStatus.Unavailable("InputHandler.inputActions not found");

            // Resolved here rather than through HookTargets because neither fits that model: one
            // is a property SETTER (HookTarget expresses methods, getters and fields) and the
            // other is on a CLOSED GENERIC type, which AccessTools.TypeByName cannot name. The
            // point of HookTargets is a greyed-out row with a reason instead of a silent no-op,
            // and these two produce exactly that below.
            _setSingletonInstance = AccessTools.PropertySetter(
                typeof(ManagerSingleton<InputHandler>), "UnsafeInstance");

            if (_setSingletonInstance == null)
                return TweakStatus.Unavailable("ManagerSingleton<InputHandler>.UnsafeInstance not settable");

            // Optional on purpose, and the ONLY optional target in this module. Everything
            // else here is load-bearing: without it player 2 either shares player 1's keys or is
            // a hero the game deletes. This one is a sharper way to say something IncludeDevices
            // already says, so a rename should cost precision, not the feature.
            _setActionSetDevice = AccessTools.PropertySetter(
                AccessTools.TypeByName(HookTargets.PlayerActionSetDevice.DeclaringType),
                HookTargets.PlayerActionSetDevice.Member);

            if (_setActionSetDevice == null)
            {
                Log.LogWarning(
                    "[Coop] PlayerActionSet.Device is not settable in this build; player 2 falls "
                    + "back to IncludeDevices alone. They will read the pad from the first press "
                    + "rather than from spawn.");
            }

            _hardRemoveBinding = AccessTools.Method(
                AccessTools.TypeByName(HookTargets.PlayerActionHardRemoveBinding.DeclaringType),
                HookTargets.PlayerActionHardRemoveBinding.Member);

            if (_hardRemoveBinding == null)
                return TweakStatus.Unavailable("PlayerAction.HardRemoveBinding not found");

            // Reflection rather than a direct call for all three, including the one that LOOKS
            // public. The API dump reports accessor presence, not accessibility -- a distinction
            // this module has already been caught by once, on UnsafeInstance.
            _loadSavedBindings = AccessTools.Method(
                handlerType, HookTargets.InputHandlerLoadSavedInputBindings.Member);

            if (_loadSavedBindings == null)
                return TweakStatus.Unavailable("InputHandler.LoadSavedInputBindings not found");

            _hasSetupField = AccessTools.DeclaredField(
                handlerType, HookTargets.InputHandlerHasSetup.Member);

            if (_hasSetupField == null)
                return TweakStatus.Unavailable("InputHandler.hasSetup not found");

            _heroActionsBroadcast = AccessTools.DeclaredField(
                handlerType, HookTargets.InputHandlerOnUpdateHeroActions.Member);

            if (_heroActionsBroadcast == null)
                return TweakStatus.Unavailable("InputHandler.OnUpdateHeroActions not found");

            return TweakStatus.Active;
        }

        private void TogglePlayer2()
        {
            if (_player2 != null)
            {
                Despawn();
                return;
            }

            Spawn();
        }

        private void Spawn()
        {
            if (!IsOn)
            {
                Log.LogWarning("[Coop] switched off, or hooks unavailable, so nothing spawned.");
                return;
            }

            var player1 = HeroController.instance;
            if (player1 == null)
            {
                Log.LogWarning("[Coop] no hero in the scene yet. Load a save first.");
                return;
            }

            var previous = _instanceField.GetValue(null);

            try
            {
                // The window opens and closes inside this try. Instantiate runs the clone's Awake
                // synchronously, so nothing else observes a null singleton.
                _instanceField.SetValue(null, null);
                _player2 = Object.Instantiate(player1.gameObject);
            }
            finally
            {
                _instanceField.SetValue(null, previous);
            }

            if (_player2 == null)
            {
                Log.LogError("[Coop] Instantiate returned nothing; player 2 was not created.");
                return;
            }

            _player2.name = "Hornet (player 2)";
            _player2.transform.position =
                player1.transform.position + new Vector3(CoopRules.SpawnOffsetX, 0f, 0f);

            IgnoreHeroCollisions();

            AttachOwnInput();

            // After the input is attached, before the leash, so the log reads in the order the
            // failures actually happen: supply of input, then willingness to read it, then camera.
            Plugin.Instance.Run(OpenInputGates());

            // Every check above measures a fact at spawn time, and all of them can be green while
            // player 2 stands still -- that is exactly what happened. The probe is the only one
            // that samples a stick being PUSHED, so it is the only one that can name which layer
            // is dead rather than confirming the layers it can see.
            _probeLoop = Plugin.Instance.Run(new CoopProbe(Log).Watch(_player2, _player2Input));

            _leashLoop = Plugin.Instance.Run(LeashLoop());

            // Not optional, and not a tidy-up: without it player 2 is a PERMANENT leak. The clone
            // survives its own Awake by taking the branch that claims the singleton, and that
            // branch's body ends in DontDestroyOnLoad(this) -- so the very trick that makes co-op
            // possible is what marks player 2 to outlive every scene load.
            _sceneWatch = Plugin.Instance.Run(SceneWatchdog());
            MarkFired();
            Log.LogInfo("[Coop] player 2 spawned; player 1 keeps the camera and the save.");
        }

        /// <summary>
        /// Opens the input gates the game opens for the hero it knows about, and NAMES any it
        /// could not.
        ///
        /// This is the half that was missing. AttachOwnInput fixes the SUPPLY of input, and it
        /// reported 31 healthy pad bindings and no dead essential action while player 2 stood
        /// still -- because every gate below is downstream of it. A binding count cannot see them:
        /// it measures whether input arrives, and these decide whether the hero reads it.
        ///
        /// Nothing in Awake or Start ever sets acceptingInput TRUE. Measured in IL, its only
        /// writers are AcceptInput, UnPauseInput and SceneInit, and SceneInit is called by
        /// GameManager on HeroController.instance alone -- which player 2 deliberately is not.
        /// </summary>
        private IEnumerator OpenInputGates()
        {
            // One frame, and it has to be after Start rather than after Awake. Start is what calls
            // SendHeroInPosition, which sets isHeroInPosition -- and AcceptInput returns without
            // doing anything at all unless that is already true. Run this a frame earlier and it
            // silently no-ops, which in a log is indistinguishable from having worked.
            yield return null;

            var hero2 = _player2 != null ? _player2.GetComponent<HeroController>() : null;
            if (hero2 == null) yield break;

            var shut = new List<string>();

            if (!(bool)_acceptingInputField.GetValue(hero2))
            {
                _acceptInput.Invoke(hero2, null);

                // Re-read rather than assume. AcceptInput has three guard clauses and returns
                // silently through every one of them, so "I called it" is not evidence that it
                // did anything -- and a mod that reports its own intent instead of the result is
                // the exact defect this one keeps catching in the game.
                if (!(bool)_acceptingInputField.GetValue(hero2)) shut.Add("acceptingInput");
            }

            // Reported, not corrected. isGameplayScene is set by Start from gm.IsGameplayScene(),
            // so a false here means the scene genuinely is not gameplay and forcing it would set
            // player 2 loose in a menu. IsInputBlocked is true while the cheat console is open or
            // something holds a blocker -- both legitimate, both temporary, neither ours to clear.
            if (!(bool)_isGameplaySceneField.GetValue(hero2)) shut.Add("isGameplayScene");
            if ((bool)_isInputBlocked.Invoke(hero2, null)) shut.Add("IsInputBlocked");

            if (shut.Count == 0)
            {
                Log.LogInfo("[Coop] player 2's input gates are open; they can move.");
                yield break;
            }

            Log.LogWarning(
                $"[Coop] player 2 CANNOT MOVE: {string.Join(", ", shut)} still shut. Their "
                + "bindings are fine - this is the hero refusing to read input, not the pad "
                + "failing to deliver it. Player 1 is unaffected.");
        }

        private void Despawn()
        {
            // Safe because HeroController.OnDestroy nulls _instance only when _instance == this,
            // and the singleton was handed back to player 1 the moment the clone was created.
            if (_leashLoop != null)
            {
                Plugin.Instance.StopCoroutine(_leashLoop);
                _leashLoop = null;
            }

            if (_probeLoop != null)
            {
                Plugin.Instance.StopCoroutine(_probeLoop);
                _probeLoop = null;
            }

            if (_padAdoptLoop != null)
            {
                Plugin.Instance.StopCoroutine(_padAdoptLoop);
                _padAdoptLoop = null;
            }

            // So the next spawn reports its own first re-open rather than inheriting a count that
            // makes the diagnostic line disappear for the rest of the session.
            _gateReopens = 0;
            _leashClamps = 0;
            _collisionPairs = 0;
            _animGateFixes = 0;

            // _sceneWatch is deliberately NOT stopped here. Despawn is reachable FROM that
            // coroutine, and a coroutine that stops itself mid-body is the kind of thing that
            // works until the day it does not. It ends on its own next frame, because its only
            // loop condition is that player 2 exists -- which the two lines below make false.
            DetachOwnInput();

            Object.Destroy(_player2);
            _player2 = null;
            _player2Body = null;
            Log.LogInfo("[Coop] player 2 removed.");
        }

        /// <summary>
        /// Gives player 2 an input pipeline of their own. This is the difference between a second
        /// Hornet and a mirror of the first.
        ///
        /// Everything here is undone by <see cref="DetachOwnInput"/>, and it is written to be
        /// SURVIVABLE rather than atomic: each step that can fail leaves player 2 spawned and
        /// says so in the log. A second body that shares player 1's controls is a worse outcome
        /// than a spawn that refuses, but it is a far better one than an exception halfway
        /// through leaving a half-built handler attached to a live hero.
        /// </summary>
        private void AttachOwnInput()
        {
            var hero2 = _player2.GetComponent<HeroController>();
            if (hero2 == null)
            {
                Log.LogError("[Coop] the clone has no HeroController; input stays shared.");
                return;
            }

            var shared = InputHandler.Instance;
            if (shared == null)
            {
                Log.LogWarning("[Coop] no InputHandler in the scene; input stays shared.");
                return;
            }

            // NOT a reason to give up and leave player 2 on player 1's handler. Returning here
            // would make this method fail OPEN on top of a rule that fails closed: player 2 would
            // quietly go back to mirroring player 1 while the log claimed to have warned about it,
            // which is this mod's own worst defect class -- green, and doing nothing. A missing
            // pad changes only which DEVICE player 2 reads, never whether they get their own
            // handler.
            var pad = ResolvePad();

            // The same window as the spawn, for the same reason and with the same finally.
            // InputHandler.Awake is `ManagerSingleton<InputHandler>.Awake(); OnAwake();`, so a
            // second handler destroys itself unless the singleton looks unclaimed. It goes on the
            // SHARED handler's own GameObject because OnAwake calls GetComponent<GameManager>()
            // and would null-ref on any other object.
            var previous = InputHandler.UnsafeInstance;

            try
            {
                SetSingleton(null);
                _player2Input = shared.gameObject.AddComponent<InputHandler>();
            }
            finally
            {
                SetSingleton(previous);
            }

            var actions = _inputActionsField.GetValue(_player2Input) as PlayerActionSet;
            if (actions == null)
            {
                Log.LogError("[Coop] player 2's handler built no action set; input stays shared.");
                Object.Destroy(_player2Input);
                _player2Input = null;
                return;
            }

            // Why this exists, and why it is not just "AddComponent and go": that set is EMPTY.
            // Unity runs Awake synchronously inside AddComponent but defers Start to the end of
            // the frame, and OnAwake only news up a HeroActions -- measured in IL, neither it nor
            // the HeroActions constructor adds a single binding. The first version of this method
            // stripped and bound right here and reported "0 keyboard/mouse binding(s) removed",
            // because the keys had not arrived yet. They arrived a frame later, still shared.
            var muted = PopulateBindings();

            if (pad == null)
            {
                var attached = InputManager.Devices != null ? InputManager.Devices.Count : 0;
                // The number the player has to act on, not just the one they set. "controller 2
                // is not attached" is true and leaves them to work out that their single pad is
                // number 1 -- and while they work it out, that pad keeps driving player 1.
                var remedy = attached > 0
                    ? $"; set Player 2 pad to 1-{attached} in the panel"
                    : "; no controller is attached at all";

                muted = muted ?? $"controller {PadIndex} is not attached ({attached} found){remedy}";
            }

            // Unconditional, and the load-bearing half of the split. Player 2's set now holds
            // player 1's KEY bindings, and InControl reads those regardless of device -- so
            // without this, a pad would separate nothing that anyone could see.
            var stripped = StripSharedBindings(actions);

            // InputDevice.Null is never attached, so an action set pointed at it reads as
            // unpressed forever. It is how "no input" is STATED, in an API where an empty
            // IncludeDevices means "every device" -- the same fail-closed move Controller lock
            // makes for keyboard-only mode.
            BindToPad(actions, muted == null ? pad : InputDevice.Null);

            // Tell Controller lock to keep its hands off this set. Both modules write
            // IncludeDevices, so without this they overwrite each other every frame.
            ControllerLockModule.TakeCoopOwnership(actions);

            _heroInputHandlerField.SetValue(hero2, _player2Input);

            if (muted != null)
            {
                // "Player 1 is unaffected" is what this used to claim, and in THIS branch it was
                // false -- an assertion about a guarantee the code never made. Player 2 claiming
                // no device is exactly what leaves every attached pad on player 1, so the muted
                // state and "the keyboard and the pad drive the same Hornet" are one state seen
                // from two sides, not two bugs. Saying so here is what stops the next reader
                // hunting a second defect that does not exist.
                Log.LogWarning(
                    $"[Coop] player 2 CANNOT MOVE: {muted}. Player 2 is silent rather than "
                    + $"sharing player 1's keys ({stripped} binding(s) stripped), but because "
                    + "player 2 claimed NO pad, every attached pad still reaches PLAYER 1 - so "
                    + "the keyboard and the controller will drive the same Hornet until the pad "
                    + "number is right. Player 2 can never use the keyboard: InControl reads it "
                    + "regardless of device, so sharing it would drive both Hornets at once, "
                    + "which is the problem this exists to fix.");
                return;
            }

            // The other half of the split. Restricting player 2 to a pad does not stop that pad
            // ALSO reaching player 1, whose set reads every device by default -- which would read
            // as "player 2 works, but moves player 1 too".
            _player1Actions = _inputActionsField.GetValue(shared) as PlayerActionSet;
            ExcludeFromPlayer1(pad);
            _player2Device = pad;

            // Before the count below, not after, because the count is what gets REPORTED. A fix
            // applied after the measurement produces a log describing a state that no longer
            // exists, which is worse than no log at all.
            AdoptPadButtons(actions);

            // BOTH numbers, because each one alone is misleading. The stripped count says player
            // 1's keys can no longer reach player 2; only the kept count says player 2 has any
            // controls left to use. A strip that removed everything would report a triumphant 23
            // and leave a Hornet that cannot move -- indistinguishable, in the log, from success.
            var dead = new List<string>();
            var kept = CountDeviceBindings(actions, dead);

            Log.LogInfo(
                $"[Coop] player 2 is on controller {PadIndex} ('{pad.Name}'): {stripped} "
                + $"keyboard/mouse binding(s) removed so player 1's keys no longer reach them, "
                + $"{kept} controller binding(s) kept.");

            if (dead.Count > 0)
            {
                // Named, not counted. This is the only line that distinguishes "player 2 works"
                // from "player 2 kept sixteen menu bindings", and it can only say so per action.
                // The advice here used to be "bind them in Options > Controller", which was a
                // GUESS at a cause and the wrong one: those bindings already exist, in
                // gs.controllerMapping. They are simply not APPLIED until a controller has been
                // used once -- so the old text sent the player off to re-enter settings that were
                // already correct, to fix something that was about to fix itself.
                Log.LogWarning(
                    $"[Coop] ...player 2 has no pad control over {string.Join(", ", dead)} YET. "
                    + $"PRESS ANY BUTTON ON CONTROLLER {PadIndex} NOW - player 2 picks those "
                    + "bindings up within a few seconds of the pad being used. The game applies a "
                    + "pad's button mapping only once a controller has actually been touched, and "
                    + "player 2 was built from a panel you opened with the keyboard, so that had "
                    + "not happened yet. Nothing needs rebinding in Options.");

                _padAdoptLoop = Plugin.Instance.Run(AdoptPadButtonsLoop(actions));
                return;
            }

            Log.LogInfo(
                "[Coop] player 2 drives movement, dash, jump and attack from the pad alone.");
        }

        /// <summary>
        /// Loads the game's real bindings into player 2's set, WITHOUT letting the handler start.
        /// Returns null on success, or the reason player 2 must be muted.
        /// </summary>
        private string PopulateBindings()
        {
            // Disabled first, and this is not an optimisation -- it is the fix for a defect that
            // would otherwise appear hours later. Start() subscribes the handler to
            // Platform.OnSaveStoreStateChanged, whose handler re-runs LoadSavedInputBindings; an
            // enabled second handler would therefore silently re-add player 2's keyboard bindings
            // the next time the save store mounts, long after any test had passed.
            //
            // Nothing is lost by it. PlayerActionSet attaches ITSELF to InputManager in its
            // constructor, so player 2's input is read whether or not this component ticks, and
            // HeroController calls WasButtonQueued exactly zero times (measured), so the queueing
            // this Update() would do is unused by the only consumer player 2 has.
            _player2Input.enabled = false;

            // The gate. LoadSavedInputBindings returns immediately unless this is set, which
            // normally happens inside the Start() just prevented. Setting it is what makes the
            // population synchronous, and therefore strippable in the same breath rather than a
            // frame later when the damage is already done.
            _hasSetupField.SetValue(_player2Input, true);

            // OnUpdateHeroActions is a STATIC event, and LoadSavedInputBindings fires it with the
            // set it just built -- which would hand player 2's actions to every listener in the
            // game. Silenced across the call and restored in a finally: the same adoption window
            // used for the two singletons above, for the same reason.
            var broadcast = _heroActionsBroadcast.GetValue(null);

            try
            {
                _heroActionsBroadcast.SetValue(null, null);
                _loadSavedBindings.Invoke(_player2Input, null);
                return null;
            }
            catch (System.Exception ex)
            {
                // Fail CLOSED, like a missing pad. A half-populated set still holds player 1's
                // keys, so the safe outcome is a player 2 who cannot move -- never one who
                // mirrors player 1, which is indistinguishable from having done nothing at all.
                return "their bindings could not be loaded (" + ex.Message + ")";
            }
            finally
            {
                _heroActionsBroadcast.SetValue(null, broadcast);
            }
        }

        /// <summary>
        /// Writes the InputHandler singleton, which the game exposes with a PRIVATE setter.
        ///
        /// Reflection is the whole reason this is a method rather than an assignment: the
        /// property reads as public because its getter is, and the compiler is what caught that
        /// the setter is not. Wrapping it keeps the adoption window in AttachOwnInput readable as
        /// the three lines it actually is.
        /// </summary>
        private void SetSingleton(InputHandler value) =>
            _setSingletonInstance.Invoke(null, new object[] { value });

        /// <summary>
        /// Returns player 2 to sharing player 1's input, leaving nothing of ours behind.
        ///
        /// Order matters: player 1 gets their pad back BEFORE the handler is destroyed, so an
        /// exception while tearing down cannot leave player 1 permanently excluded from a
        /// controller by a player 2 who no longer exists.
        /// </summary>
        private void DetachOwnInput()
        {
            if (_player1Actions != null && _player2Device != null
                && _player1Actions.ExcludeDevices != null)
            {
                _player1Actions.ExcludeDevices.Remove(_player2Device);
            }

            _player1Actions = null;
            _player2Device = null;

            if (_player2Input == null) return;

            var actions = _inputActionsField.GetValue(_player2Input) as PlayerActionSet;
            if (actions != null) ControllerLockModule.ReleaseCoopOwnership(actions);

            Object.Destroy(_player2Input);
            _player2Input = null;
        }

        /// <summary>
        /// Removes every binding from player 2's set that would read a shared input source, and
        /// returns how many went.
        ///
        /// The count is logged rather than discarded because "player 2 does not respond" and
        /// "player 2 responds to player 1's keyboard" are different failures with the same
        /// appearance from the sofa, and this number separates them: a zero here means the strip
        /// found nothing and the keys are still shared.
        ///
        /// The list is copied before removing. Bindings is a read-only VIEW over the list that
        /// HardRemoveBinding mutates, so removing while enumerating it throws.
        /// </summary>
        private int StripSharedBindings(PlayerActionSet actions)
        {
            if (actions.Actions == null) return 0;

            var removed = 0;

            foreach (var action in actions.Actions)
            {
                if (action == null || action.Bindings == null) continue;

                var doomed = new List<BindingSource>();

                foreach (var binding in action.Bindings)
                {
                    if (binding == null) continue;
                    if (CoopRules.BelongsToPlayer2(KindOf(binding))) continue;
                    doomed.Add(binding);
                }

                foreach (var binding in doomed)
                {
                    // HardRemoveBinding, not the public RemoveBinding. Measured in IL: the public
                    // one nulls BoundTo and leaves the entry in regularBindings, which is the list
                    // the action reads - so it would strip nothing while appearing to work.
                    _hardRemoveBinding.Invoke(action, new object[] { binding });
                    removed++;
                }
            }

            return removed;
        }

        /// <summary>
        /// How many bindings player 2 has left that a controller can actually drive, and - into
        /// <paramref name="dead"/> - the name of every ESSENTIAL action that has none.
        ///
        /// Two outputs because the total answers the wrong question. A set can hold sixteen
        /// device bindings and still leave Hornet unable to walk, if all sixteen are on menus;
        /// the total looks healthy in exactly the case the player would call broken. Only the
        /// per-action list can say "movement and dash survived", which is the claim being made.
        /// </summary>
        private static int CountDeviceBindings(PlayerActionSet actions, List<string> dead)
        {
            if (actions.Actions == null) return 0;

            var kept = 0;

            foreach (var action in actions.Actions)
            {
                if (action == null) continue;

                var mine = 0;

                if (action.Bindings != null)
                {
                    foreach (var binding in action.Bindings)
                    {
                        if (binding != null && CoopRules.BelongsToPlayer2(KindOf(binding))) mine++;
                    }
                }

                kept += mine;

                // Counted per ACTION, which is the whole point of the second parameter. A total
                // cannot be zero for Dash and healthy overall, and the total is what a strip
                // leaves looking fine: menu actions keep their pad bindings whatever happens to
                // movement.
                if (mine == 0 && CoopRules.IsEssentialAction(action.Name)) dead.Add(action.Name);
            }

            return kept;
        }

        /// <summary>
        /// Gives player 2 the pad buttons the game never bound, by copying player 1's, and
        /// returns how many bindings were adopted.
        ///
        /// This is why player 2 could walk but not jump. Measured in InputHandler's IL, only
        /// SetupNonMappableBindings is unconditional -- that is where movement comes from, which
        /// is exactly the half that worked. Every mappable button is bound by MapControllerButtons,
        /// and LoadSavedInputBindings reaches it only through:
        ///
        ///     if (InputManager.ActiveDevice != null AND ActiveDevice.IsAttached)
        ///         ControllerActivated(ActiveDevice);  // -> SetActiveGamepadType -> MapControllerButtons
        ///
        /// So a set built while no controller has yet been TOUCHED gets movement and no buttons at
        /// all. Player 2's set is built when the player clicks Spawn in a panel they opened with
        /// the keyboard, so that gate is shut nearly every time. The bindings were never missing;
        /// they were never applied.
        ///
        /// Copying player 1's live bindings rather than calling MapControllerButtons ourselves is
        /// deliberate, and not squeamishness. That method opens with inputActions.Reset() and
        /// re-adds the KEYBOARD -- undoing the split this module exists to make -- and when
        /// gs.LoadGamepadSettings fails it calls gs.ResetGamepadSettings, which overwrites the
        /// player's own controller remaps in shared GameSettings. A feature may not repair itself
        /// by discarding the player's settings.
        /// </summary>
        private int AdoptPadButtons(PlayerActionSet actions)
        {
            if (actions == null || actions.Actions == null) return 0;
            if (_player1Actions == null || _player1Actions.Actions == null) return 0;

            var adopted = 0;

            foreach (var action in actions.Actions)
            {
                if (action == null || HasDeviceBinding(action)) continue;

                var source = FindAction(_player1Actions, action.Name);
                if (source == null || source.Bindings == null) continue;

                foreach (var binding in source.Bindings)
                {
                    var device = binding as DeviceBindingSource;
                    if (device == null) continue;

                    // A NEW source, never player 1's instance. A BindingSource is stored by
                    // reference in both sets and carries per-binding state, so handing the same
                    // object to two action sets is the shared-mutable-state defect this whole
                    // module exists to prevent, in miniature.
                    if (action.AddBinding(new DeviceBindingSource(device.Control))) adopted++;
                }
            }

            return adopted;
        }

        /// <summary>
        /// Keeps trying to adopt those buttons for as long as it is worth trying.
        ///
        /// The first attempt legitimately finds nothing to copy, because the gate above closes on
        /// PLAYER 1 too: until the pad is touched, neither set has the buttons. Vanilla opens it
        /// from its own Update the moment a device goes active, so the fix arrives one press
        /// later -- which is precisely what the player is about to do anyway.
        ///
        /// Polling rather than hooking InControl's device-active event keeps this outside the
        /// game's own control flow. A retry of this kind must never be able to break a spawn, and
        /// the cost is two list walks twice a second for at most half a minute.
        /// </summary>
        private IEnumerator AdoptPadButtonsLoop(PlayerActionSet actions)
        {
            var elapsed = 0f;

            while (CoopRules.ShouldKeepAdoptingPadButtons(elapsed, DeadEssentialCount(actions)))
            {
                yield return new WaitForSeconds(CoopRules.PadAdoptionPollSeconds);
                elapsed += CoopRules.PadAdoptionPollSeconds;

                // Not tidiness: Despawn stops this coroutine, but a scene change can destroy
                // player 2 between two yields, and an action set read off a destroyed handler is
                // the kind of null that surfaces later as "co-op randomly stops working".
                if (_player2 == null) break;

                if (AdoptPadButtons(actions) <= 0) continue;
                if (DeadEssentialCount(actions) > 0) continue;

                Log.LogInfo(
                    "[Coop] player 2 has the pad's buttons now - jump, attack and dash included. "
                    + "They were missing at spawn only because the game had not yet seen a "
                    + "controller being used.");

                _padAdoptLoop = null;
                yield break;
            }

            var stillDead = new List<string>();

            if (_player2 != null) CountDeviceBindings(actions, stillDead);

            if (stillDead.Count > 0)
            {
                Log.LogWarning(
                    $"[Coop] player 2 still has no pad control over {string.Join(", ", stillDead)} "
                    + $"after {CoopRules.PadAdoptionWatchSeconds:0}s. Player 1 has no controller "
                    + "binding for those actions either, so there was nothing to copy across - "
                    + "THIS is the case where Options > Controller is the right place to look.");
            }

            _padAdoptLoop = null;
        }

        /// <summary>
        /// How many essential actions player 2 still cannot drive from the pad.
        /// </summary>
        private static int DeadEssentialCount(PlayerActionSet actions)
        {
            var dead = new List<string>();
            CountDeviceBindings(actions, dead);
            return dead.Count;
        }

        private static bool HasDeviceBinding(PlayerAction action)
        {
            if (action.Bindings == null) return false;

            foreach (var binding in action.Bindings)
            {
                if (binding is DeviceBindingSource) return true;
            }

            return false;
        }

        private static PlayerAction FindAction(PlayerActionSet set, string name)
        {
            foreach (var action in set.Actions)
            {
                if (action != null && action.Name == name) return action;
            }

            return null;
        }

        /// <summary>
        /// Classifies a binding by what it actually reads. Anything unrecognised is reported as
        /// <see cref="CoopBindingKind.Unknown"/> and therefore stripped, because a source we
        /// cannot account for is exactly the one that might be shared.
        /// </summary>
        private static CoopBindingKind KindOf(BindingSource binding)
        {
            if (binding is DeviceBindingSource) return CoopBindingKind.Device;
            if (binding is KeyBindingSource) return CoopBindingKind.Keyboard;
            if (binding is MouseBindingSource) return CoopBindingKind.Mouse;
            return CoopBindingKind.Unknown;
        }

        /// <summary>
        /// Pins an action set to exactly one pad, both ways InControl offers, because they answer
        /// different questions and only one of them is a statement.
        ///
        /// IncludeDevices is a FILTER. Measured in FindActiveDevice's IL, the set walks every
        /// attached device each frame and keeps the one whose input is most recent among those
        /// the filter admits -- so a set restricted to one pad still reports InputDevice.Null
        /// until that pad is physically touched, and re-derives its device from activity forever
        /// after. Device is an ASSIGNMENT: ActiveDevice returns it verbatim and the search is
        /// skipped. Player 2 IS that pad from the frame they spawn, which is what makes the
        /// probe's first sample meaningful instead of merely early.
        ///
        /// Both are written. Device alone would leave IncludeDevices empty, which InControl reads
        /// as "every device" for any code path that consults the filter directly -- including
        /// Controller lock, which shares this property.
        /// </summary>
        private void BindToPad(PlayerActionSet actions, InputDevice pad)
        {
            var include = actions.IncludeDevices;
            if (include != null)
            {
                include.Clear();
                include.Add(pad);
            }

            // Reflection, not `actions.Device = pad`, for the same reason as UnsafeInstance: the
            // property reads as public because its getter is, and a game update that narrows the
            // setter would break the build rather than the player -- which is the wrong end.
            _setActionSetDevice?.Invoke(actions, new object[] { pad });
        }

        private void ExcludeFromPlayer1(InputDevice pad)
        {
            if (_player1Actions == null) return;

            var exclude = _player1Actions.ExcludeDevices;
            if (exclude == null || exclude.Contains(pad)) return;

            // ExcludeDevices rather than IncludeDevices on purpose: Controller lock rewrites
            // IncludeDevices every frame, so anything written there would be gone by the next
            // one. The two modules use different levers so they cannot fight.
            exclude.Add(pad);
        }

        /// <summary>The configured pad index, or the default when settings are not bound yet.</summary>
        private int PadIndex => _pad != null ? _pad.Value : CoopRules.Player2PadDefault;

        /// <summary>
        /// The attached device player 2 should read, or null when that pad is not plugged in.
        /// InputManager.Devices is attach-ordered, so index 1 is the pad that connected first --
        /// the same order the player thinks in.
        /// </summary>
        private InputDevice ResolvePad()
        {
            var devices = InputManager.Devices;
            var attached = devices != null ? devices.Count : 0;
            var index = CoopRules.ResolvePlayer2Pad(PadIndex, attached);

            return index == CoopRules.NoPad ? null : devices[index - 1];
        }

        private static string DescribePad(int index) =>
            index == CoopRules.Player2PadDefault ? "1 (first pad)" : index + " (pad " + index + ")";

        /// <summary>
        /// Removes player 2 when the game leaves gameplay, and is the reason player 2 is not a
        /// permanent leak.
        ///
        /// HeroController.Awake's claim branch ends in DontDestroyOnLoad(this), and the clone is
        /// forced down that branch on purpose -- so player 2 survives every scene load, walks
        /// into the main menu and keeps running FixedUpdate there. That is not a theory: it is
        /// the NullReferenceException in ToolItemManager.IsToolEquipped seen once per quit, fired
        /// by a hero still simulating after the manager it reads was destroyed.
        ///
        /// The quieter half is worse. Nothing else calls Despawn, so DetachOwnInput never ran on
        /// a quit either -- and that is what removes player 2's pad from player 1's
        /// ExcludeDevices. InputHandler is a ManagerSingleton that also survives scene loads, so
        /// player 1 would lose that controller for the REST OF THE SESSION, with no message and
        /// nothing on screen to connect it to co-op.
        ///
        /// Polled rather than hooked to SceneManager.activeSceneChanged, because the decision
        /// needs a DURATION and an event only offers an instant: see the grace period in
        /// CoopRules.NonGameplayGraceSeconds.
        /// </summary>
        private IEnumerator SceneWatchdog()
        {
            var held = 0f;
            var alive = 0f;

            while (_player2 != null)
            {
                yield return null;
                if (_player2 == null) break;

                alive += Time.unscaledDeltaTime;

                var nonGameplay = InNonGameplayScene();

                // Only while the game is actually playing. Outside gameplay the gate is shut for
                // reasons that apply to player 2 as much as to player 1, and a mirror that argued
                // with a cutscene would be a worse bug than the one it fixes.
                if (!nonGameplay) MaintainInputGate(alive);

                // Before the grace period is spent, not after it. The grace is what stops a door
                // deleting player 2 -- and it is also a full second in which player 2 keeps
                // running FixedUpdate through a scene whose managers have been destroyed.
                // Measured: exactly one NullReferenceException per quit, thrown from
                // HeroController.FixedUpdate in that gap, AFTER the removal rule was already
                // correct. A bounded leak is still a leak.
                if (CoopRules.ShouldStopSimulating(nonGameplay, ManagersAreGone()))
                {
                    StopPlayer2Simulating();
                }

                held = CoopRules.AccumulateNonGameplay(
                    held, nonGameplay, Time.unscaledDeltaTime);

                if (!CoopRules.ShouldRemovePlayer2(held)) continue;

                Log.LogInfo(
                    "[Coop] the game left gameplay, so player 2 was removed and player 1's "
                    + "controller was handed back. Press Spawn again after loading a save.");

                Despawn();
                break;
            }

            _sceneWatch = null;
        }

        /// <summary>
        /// Re-opens player 2's input gate whenever the game shuts it behind their back.
        ///
        /// Measured, not inferred. OpenInputGates verifies acceptingInput is TRUE one frame after
        /// spawn -- it re-reads the field rather than trusting the call -- and the co-op probe
        /// then read it as FALSE 0.3s later while the pad was delivering Left=1.00, Jump=1.00 and
        /// Attack=1.00 into an action set the hero would not look at. So the gate was not failing
        /// to open. It was being closed again, and nothing was ever going to re-open it: every
        /// re-opener in the game (AcceptInput from GameManager and UIManager, UnPauseInput from
        /// HeroController.UnPause) is invoked on HeroController.instance, which player 2
        /// deliberately is not, while nine paths reach IgnoreInput.
        ///
        /// A hero the game does not know about needs its gate MAINTAINED, not set.
        /// </summary>
        private void MaintainInputGate(float aliveSeconds)
        {
            var hero2 = _player2 != null ? _player2.GetComponent<HeroController>() : null;
            if (hero2 == null || !hero2.enabled) return;

            var hero1 = HeroController.UnsafeInstance;
            if (hero1 == null) return;

            // Each of these mirrors an INDEPENDENT latch, so each is checked on its own every
            // frame. They used to hang off the input gate's own branch, which meant the control
            // latch was mirrored once ever, on whichever frame the input gate happened to need
            // reopening -- correct only by luck, and only because that latch was stuck at spawn.
            MirrorControlLatch(hero1, hero2);
            MirrorAnimationGates(hero1, hero2);

            var player1Accepting = (bool)_acceptingInputField.GetValue(hero1);
            var player2Accepting = (bool)_acceptingInputField.GetValue(hero2);

            if (!CoopRules.ShouldReopenInputGate(player1Accepting, player2Accepting)) return;

            _acceptInput.Invoke(hero2, null);

            // Re-read. AcceptInput returns silently through three guard clauses, so having called
            // it is not evidence that anything changed -- and a count of attempts logged as a
            // count of successes is how the last version of this claimed to work while player 2
            // stood still.
            if (!(bool)_acceptingInputField.GetValue(hero2)) return;

            _gateReopens++;

            // Once, not every frame. The first time carries the diagnosis; the rest are noise.
            if (_gateReopens > 1) return;

            Log.LogInfo(
                $"[Coop] player 2's input gate was shut by the game {aliveSeconds:0.00}s after "
                + "spawn, and has been re-opened. It now mirrors player 1 for as long as player 2 "
                + "exists: the game re-opens that gate only on HeroController.instance, which "
                + "player 2 is not, so setting it once at spawn could never survive the first "
                + "thing that closed it.");
        }

        /// <summary>
        /// Mirrors the two flags that decide whether player 2 is animated at all.
        ///
        /// HeroAnimationController::Update reduces to:
        ///
        ///     if (controlEnabled AND NOT waitingToEnter) UpdateAnimation();
        ///     else                                       (only tracks which way we face)
        ///
        /// so either flag being wrong stops the animator being driven entirely, and the sprite
        /// holds whichever clip it was last playing. That is the "player 2 is stuck in the walk
        /// animation" report: not a missing animation, an animator nobody is updating.
        ///
        /// This is the THIRD inherited latch, after acceptingInput and controlReqlinquished, and
        /// it fails for the same reason: player 2 copies player 1's value at the instant of
        /// cloning, and everything that would clear it runs on HeroController.instance.
        ///
        /// Worth being precise about what this is NOT: the animation path never reads
        /// HeroController.instance at all -- xref finds zero callers -- and HeroAnimationController
        /// resolves its hero with GetComponent in Awake, so player 2's animator was correctly
        /// wired to player 2 from the start. The wiring was never the problem; the gate was.
        /// </summary>
        private void MirrorAnimationGates(HeroController hero1, HeroController hero2)
        {
            if (_animControlEnabled == null || _animWaitingToEnter == null) return;

            var anim1 = hero1.GetComponent<HeroAnimationController>();
            var anim2 = hero2.GetComponent<HeroAnimationController>();
            if (anim1 == null || anim2 == null) return;

            var fixedSomething = false;

            // The same predicate as the input gate, deliberately reused: player 1 has it, player 2
            // does not, so player 2 gets it -- and when the game takes it from player 1 for a
            // cutscene, this reopens nothing.
            if (CoopRules.ShouldReopenInputGate(
                    (bool)_animControlEnabled.GetValue(anim1),
                    (bool)_animControlEnabled.GetValue(anim2)))
            {
                _animControlEnabled.SetValue(anim2, true);
                fixedSomething = true;
            }

            // Inverted, because this flag reads the other way round: waiting is the SHUT state.
            if (CoopRules.ShouldReopenInputGate(
                    !(bool)_animWaitingToEnter.GetValue(anim1),
                    !(bool)_animWaitingToEnter.GetValue(anim2)))
            {
                _animWaitingToEnter.SetValue(anim2, false);
                fixedSomething = true;
            }

            if (!fixedSomething) return;

            _animGateFixes++;

            if (_animGateFixes > 1) return;

            Log.LogInfo(
                "[Coop] player 2's animator was not being updated at all - HeroAnimationController "
                + "skips its entire update unless controlEnabled is set and waitingToEnter is "
                + "clear, which is why they were frozen in one animation while moving correctly. "
                + "Both now mirror player 1.");
        }

        /// <summary>
        /// Clears the control latch on player 2 when player 1 does not have it set.
        ///
        /// controlReqlinquished is the same shape of defect as the input gate, one layer down.
        /// CanAttackAction refuses every swing while it is true; LookForInput, which drives
        /// movement, never looks at it -- so a stuck latch reads as a Hornet who walks perfectly
        /// and cannot attack. It is set by RelinquishControl and by FinishedEnteringScene, and it
        /// is cleared by code the game runs on HeroController.instance alone, which player 2 is
        /// not. Player 2 inherits whatever player 1 happened to have at the instant of cloning
        /// and can never shed it.
        ///
        /// Mirrored, not forced, for the same reason the gate is: while the game legitimately
        /// holds control away from player 1, player 2 must be held too.
        ///
        /// PROVISIONAL. The probe now prints this latch alongside the other attack gates, so the
        /// next run says whether it was ever the one stuck. If it is not, this clears a flag that
        /// was already clear and the real culprit is named in the same log line.
        /// </summary>
        private void MirrorControlLatch(HeroController hero1, HeroController hero2)
        {
            if (_relinquishedField == null) return;
            if ((bool)_relinquishedField.GetValue(hero1)) return;
            if (!(bool)_relinquishedField.GetValue(hero2)) return;

            _relinquishedField.SetValue(hero2, false);
            _latchClears++;

            Log.LogInfo(
                "[Coop] player 2 had controlReqlinquished set while player 1 did not, so every "
                + "attack was being refused by CanAttackAction while movement carried on working. "
                + "Cleared.");
        }

        /// <summary>
        /// Whether the managers player 2 depends on have been torn down.
        ///
        /// ToolItemManager specifically, because that is the one measured throwing: it is what
        /// GetMaxFallVelocity reaches on every FixedUpdate. UnsafeInstance is the raw static
        /// field -- Instance logs and SilentInstance lazily re-caches through FindObjectOfType,
        /// and asking a dying scene to go looking for a manager is how a guard becomes the second
        /// bug.
        /// </summary>
        private static bool ManagersAreGone()
        {
            return ManagerSingleton<ToolItemManager>.UnsafeInstance == null;
        }

        /// <summary>
        /// Stops player 2 ticking, without destroying them.
        ///
        /// Disabling rather than destroying keeps this reversible and keeps it OFF the removal
        /// path: removal hands player 1's controller back and is graced for a reason, and a guard
        /// against an exception must not be able to short-circuit that. Idempotent, because this
        /// runs once a frame for as long as the grace lasts.
        /// </summary>
        private void StopPlayer2Simulating()
        {
            var hero = _player2 != null ? _player2.GetComponent<HeroController>() : null;
            if (hero == null || !hero.enabled) return;

            hero.enabled = false;

            Log.LogInfo(
                "[Coop] player 2 stopped simulating: the scene's managers are gone, and a hero "
                + "that keeps running FixedUpdate through a teardown throws once a frame. "
                + "Removal follows.");
        }

        /// <summary>
        /// Whether the game is currently outside a playable scene.
        ///
        /// UnsafeInstance, not instance: this runs during teardown, and `instance` lazily
        /// re-caches through FindObjectOfType. Asking a dying scene to go looking for a
        /// GameManager is how a diagnostic becomes a second bug. A missing GameManager counts as
        /// non-gameplay, which is the safe direction -- it removes player 2.
        /// </summary>
        private static bool InNonGameplayScene()
        {
            var gm = GameManager.UnsafeInstance;
            return gm == null || gm.IsNonGameplayScene();
        }

        /// <summary>
        /// Holds player 2 inside the shared view, every frame, for as long as they exist.
        ///
        /// A coroutine rather than a Harmony patch on Update: the leash is this mod's own
        /// behaviour and depends on no game method, so hooking one would add a breakage surface
        /// for nothing. It ends by itself when player 2 is gone, including when whatever
        /// destroyed them was not us.
        /// </summary>
        /// <summary>
        /// Stops the two Hornets shoving each other around.
        ///
        /// Instantiate clones the whole hero, colliders and Rigidbody2D included, and nothing in
        /// the game has ever had to consider a second one. Two dynamic bodies on the same layer
        /// push each other, and in a corridor one wedges the other against the terrain -- which
        /// presents as "one of them gets stuck", with the victim alternating, because which body
        /// loses the argument depends only on which way each happened to be moving.
        ///
        /// Per collider PAIR rather than by editing the layer collision matrix. That matrix is
        /// global and shared with every enemy, hazard and piece of terrain in the game; a co-op
        /// toggle may not quietly change the physics of the whole scene to accommodate its clone.
        /// </summary>
        private void IgnoreHeroCollisions()
        {
            var player1 = HeroController.UnsafeInstance;
            if (player1 == null || _player2 == null) return;

            var mine = player1.GetComponentsInChildren<Collider2D>(true);
            var theirs = _player2.GetComponentsInChildren<Collider2D>(true);
            var pairs = 0;

            foreach (var one in mine)
            {
                if (one == null) continue;

                foreach (var two in theirs)
                {
                    if (two == null) continue;

                    Physics2D.IgnoreCollision(one, two, true);
                    pairs++;
                }
            }

            // Only when the count CHANGES. Re-applying is the point, but re-announcing it twice a
            // second would bury every other line in the log under a fact that never varies.
            if (_collisionPairs == pairs) return;

            _collisionPairs = pairs;

            Log.LogInfo(
                $"[Coop] the two Hornets now pass through each other ({pairs} collider pairs). "
                + "Without this they shove one another, and in a corridor one wedges the other "
                + "against the terrain.");
        }

        private IEnumerator LeashLoop()
        {
            var sinceRefresh = 0f;

            while (_player2 != null)
            {
                yield return null;

                if (_player2 == null) break;

                // Outside the leash check on purpose: two heroes must not collide whether or not
                // player 2 is being kept on screen. Tying a physics fix to a camera option is how
                // a fix disappears the first time someone turns the camera option off.
                sinceRefresh += Time.unscaledDeltaTime;

                if (CoopRules.ShouldRefreshCollisionIgnores(sinceRefresh))
                {
                    sinceRefresh = 0f;
                    IgnoreHeroCollisions();
                }

                if (!IsOn || !_leash.Value) continue;

                var player1 = HeroController.instance;
                if (player1 == null) continue;

                var camera = Camera.main;
                var halfHeight = camera != null && camera.orthographic
                    ? camera.orthographicSize
                    : FallbackHalfHeight;
                var aspect = camera != null && camera.aspect > 0f ? camera.aspect : FallbackAspect;

                var limitX = CoopRules.LeashLimit(
                    CoopRules.VisibleHalfWidth(halfHeight, aspect), _margin.Value);
                var limitY = CoopRules.LeashLimit(halfHeight, _margin.Value);

                var anchor = player1.transform.position;
                var offset = _player2.transform.position - anchor;

                if (!CoopRules.IsOutside(offset.x, limitX) && !CoopRules.IsOutside(offset.y, limitY))
                    continue;

                _player2.transform.position = anchor + new Vector3(
                    CoopRules.ClampOffset(offset.x, limitX),
                    CoopRules.ClampOffset(offset.y, limitY),
                    offset.z);

                // Clamping the position alone left the hero fighting itself. The dash kept
                // applying velocity outward while the line above yanked the position back, every
                // frame, so player 2 read as STUCK at the boundary rather than stopped at it --
                // and the remainder of the dash was spent going nowhere, which is what "player
                // 2's dash is short" actually was. Only the outward component is cancelled;
                // dashing back towards player 1 has to keep working or the wall becomes a trap.
                if (_player2Body == null) _player2Body = _player2.GetComponent<Rigidbody2D>();

                if (_player2Body != null)
                {
                    var velocity = _player2Body.linearVelocity;
                    _player2Body.linearVelocity = new Vector2(
                        CoopRules.ClampVelocity(offset.x, velocity.x, limitX),
                        CoopRules.ClampVelocity(offset.y, velocity.y, limitY));
                }

                _leashClamps++;

                // Once. This exists to answer one question -- does the leash ever engage during
                // normal play -- and the answer is worthless if it arrives sixty times a second.
                if (_leashClamps > 1) continue;

                Log.LogInfo(
                    $"[Coop] the leash engaged for the first time at {offset.x:0.0} across and "
                    + $"{offset.y:0.0} up from player 1 (limits {limitX:0.0} / {limitY:0.0}). "
                    + "Note it anchors on PLAYER 1, not the camera, so it is really a tether "
                    + "between the two Hornets: while it holds, player 2 stops dead with the "
                    + "stick still pushed. If player 2 feels short of distance, this is why.");
            }

            _leashLoop = null;
        }
    }
}
