using System.Collections.Generic;

namespace SilksongTweaks
{
    /// <summary>What kind of member a hook target is, so the verifier knows how to look it up.</summary>
    public enum HookKind
    {
        Method,
        PropertyGetter,
        Field,
    }

    /// <summary>A single member of the game we depend on.</summary>
    public sealed class HookTarget
    {
        public HookTarget(string declaringType, string member, HookKind kind, string usedBy)
        {
            DeclaringType = declaringType;
            Member = member;
            Kind = kind;
            UsedBy = usedBy;
        }

        public string DeclaringType { get; }
        public string Member { get; }
        public HookKind Kind { get; }

        /// <summary>Which module needs it — makes a failing verification test self-explanatory.</summary>
        public string UsedBy { get; }

        public override string ToString() => $"{DeclaringType}.{Member} ({Kind}, for {UsedBy})";
    }

    /// <summary>
    /// THE single source of truth for every game member this mod depends on.
    ///
    /// Both the runtime modules and the hook-verification test read this list. It deliberately
    /// has no Unity or BepInEx dependency so the test project can compile it directly — a test
    /// that kept its own copy would verify a duplicate and pass while the real thing broke.
    ///
    /// Every entry below was confirmed present in Assembly-CSharp.dll of Silksong build
    /// 1.0.30000 on 2026-08-09 by reading the assembly, not by guessing from strings.
    ///
    /// NOTE ON COMPILER-GENERATED MEMBERS: nothing here targets an iterator state machine such
    /// as HeroController/&lt;Die&gt;d__1101. Those numeric suffixes are emitted by the compiler and
    /// change on every rebuild of the game, so patching them breaks silently on any update.
    /// Where the logic we care about lives inside a coroutine, we hook the enclosing method.
    /// </summary>
    public static class HookTargets
    {
        // --- Return to death location -------------------------------------------------------
        public static readonly HookTarget HeroRespawned =
            new HookTarget("HeroController", "HeroRespawned", HookKind.Method, "ReturnToDeath");

        public static readonly HookTarget Die =
            new HookTarget("HeroController", "Die", HookKind.Method, "ReturnToDeath, KeepRosaries");

        public static readonly HookTarget BeginSceneTransition =
            new HookTarget("GameManager", "BeginSceneTransition", HookKind.Method, "ReturnToDeath");

        public static readonly HookTarget SetHazardRespawn =
            new HookTarget("HeroController", "SetHazardRespawn", HookKind.Method, "ReturnToDeath");

        // --- Keep rosaries ------------------------------------------------------------------
        public static readonly HookTarget CocoonBroken =
            new HookTarget("HeroController", "CocoonBroken", HookKind.Method, "KeepRosaries");

        public static readonly HookTarget CorpseMoneyPool =
            new HookTarget("PlayerData", "HeroCorpseMoneyPool", HookKind.Field, "KeepRosaries");

        // --- Max health ---------------------------------------------------------------------
        public static readonly HookTarget CurrentMaxHealth =
            new HookTarget("PlayerData", "CurrentMaxHealth", HookKind.PropertyGetter, "MaxHealth");

        public static readonly HookTarget GetInt =
            new HookTarget("PlayerData", "GetInt", HookKind.Method, "MaxHealth");

        public static readonly HookTarget MaxHealthField =
            new HookTarget("PlayerData", "maxHealth", HookKind.Field, "MaxHealth");

        // Transpiled to restore the CurrentMaxHealth == maxHealth invariant. AddToMaxHealth is
        // deliberately absent: it is the mask-shard upgrade path and writes both members.
        public static readonly HookTarget PlayerDataAddHealth =
            new HookTarget("PlayerData", "AddHealth", HookKind.Method, "MaxHealth");

        public static readonly HookTarget PlayerDataTakeHealth =
            new HookTarget("PlayerData", "TakeHealth", HookKind.Method, "MaxHealth");

        public static readonly HookTarget PlayerDataMaxHealth =
            new HookTarget("PlayerData", "MaxHealth", HookKind.Method, "MaxHealth");

        // --- Damage taken -------------------------------------------------------------------
        public static readonly HookTarget TakeDamage =
            new HookTarget("HeroController", "TakeDamage", HookKind.Method, "DamageTaken");

        // --- Rosary multiplier ---------------------------------------------------------------
        // GeoControl is the physical rosary pickup. Its Collected() is the ONLY currency path
        // that means "the player walked over a dropped rosary", which is what we want to
        // multiply. CurrencyManager.AddGeo is shared: CocoonBroken reaches it via AddCurrency ->
        // ProcessAddCurrency, so multiplying AddGeo unconditionally would also inflate the death
        // cocoon and double-dip with KeepRosaries.
        public static readonly HookTarget GeoControlCollected =
            new HookTarget("GeoControl", "Collected", HookKind.Method, "RosaryMultiplier");

        public static readonly HookTarget CurrencyManagerAddGeo =
            new HookTarget("CurrencyManager", "AddGeo", HookKind.Method, "RosaryMultiplier");

        // --- Map pins -------------------------------------------------------------------------
        // The pin flags have NO direct IL readers except get_HasAnyPin, so the map UI reads them
        // through PlayerData.GetBool(name) — the PlayMaker string path. Postfixing GetBool is
        // therefore read-side only and never writes the save. HasAnyPin reads the FIELDS though,
        // so it needs its own postfix or the map's pin legend stays hidden.
        // MapPin.IsActive is the gate. CanBeActive checks it FIRST and only then checks
        // parentScene.IsMapped / IsVisited, so forcing it can never reveal a room you have not
        // been to — the discovery test still runs afterwards.
        public static readonly HookTarget MapPinIsActive =
            new HookTarget("MapPin", "IsActive", HookKind.PropertyGetter, "MapPins");

        // What actually sets IsActive on each pin, and therefore the only place a re-activation
        // makes the map redraw. Forcing the getter alone changed the answer without ever
        // prompting the question again.
        public static readonly HookTarget EnableUnlockedAreas =
            new HookTarget("GameMap", "EnableUnlockedAreas", HookKind.Method, "MapPins");

        public static readonly HookTarget HasAnyPin =
            new HookTarget("PlayerData", "HasAnyPin", HookKind.PropertyGetter, "MapPins");

        public static readonly HookTarget PinBenchField =
            new HookTarget("PlayerData", "hasPinBench", HookKind.Field, "MapPins");

        // --- Controller lock ----------------------------------------------------------------
        // Silksong reads gamepads through InControl, which is compiled into Assembly-CSharp
        // rather than shipped as its own assembly, so these resolve out of the same DLL as the
        // targets above. Update is declared only on the base PlayerActionSet — no subclass
        // overrides it — so one hook there covers every action set the game creates.
        public static readonly HookTarget PlayerActionSetUpdate =
            new HookTarget("InControl.PlayerActionSet", "Update", HookKind.Method, "ControllerLock");

        public static readonly HookTarget PlayerActionSetIncludeDevices =
            new HookTarget("InControl.PlayerActionSet", "IncludeDevices",
                HookKind.PropertyGetter, "ControllerLock");

        // The DIRECT device assignment, and the reason player 2 gets both this and IncludeDevices.
        // Measured in InControl's IL: FindActiveDevice walks InputManager.Devices and keeps the
        // one with the most RECENT input that survives the include/exclude filters -- so an
        // IncludeDevices of exactly one pad still resolves to InputDevice.Null until that pad is
        // touched, and resolves per frame from activity thereafter. Device short-circuits the
        // search entirely: ActiveDevice returns it verbatim. Filtering describes which pads are
        // ELIGIBLE; this states which pad player 2 IS, which is the claim being made.
        public static readonly HookTarget PlayerActionSetDevice =
            new HookTarget("InControl.PlayerActionSet", "Device",
                HookKind.PropertyGetter, "Coop");

        public static readonly HookTarget InputManagerDevices =
            new HookTarget("InControl.InputManager", "Devices", HookKind.Field, "ControllerLock");

        // The device the mute path points an action set at. It is never attached, so every
        // gamepad action reads as unpressed. Load-bearing for keyboard-only mode
        // specifically: an EMPTY IncludeDevices fails OPEN (FindActiveDevice returns
        // InputManager.ActiveDevice when both lists are empty), so this is the only way to
        // say "no pad" in InControl's own API. Verified a static FIELD, not a property, in
        // build 1.0.30000.
        public static readonly HookTarget InputDeviceNull =
            new HookTarget("InControl.InputDevice", "Null", HookKind.Field, "ControllerLock");

        // --- Same-screen co-op ---------------------------------------------------------------
        // NOTHING BELOW IS PATCHED. These three are listed because the co-op module depends on
        // their BEHAVIOUR - a dependency that is invisible in the module's own code, since it
        // installs no hook at all, and which the verification test can still check for existence.
        //
        // Read out of the game's IL rather than assumed (build 1.0.30000):
        //
        //   Awake       if (_instance == null) { _instance = this; OnHeroInstanceSet?.Invoke(..);
        //                                        DontDestroyOnLoad(this); HeroUtility.Reset(); }
        //               else if (this != _instance) { Destroy(gameObject); return; }
        //               ... full initialisation ...
        //
        //   OnDestroy   if (_instance == this) _instance = null;
        //
        // The first is player 2's way in: null _instance for one synchronous Instantiate and the
        // clone claims the singleton and runs its full initialisation instead of destroying
        // itself. The second is what makes REMOVING player 2 safe - the clone cannot null the
        // singleton once the field has been handed back to player 1.
        //
        // MEASURED, so the risk is bounded: in HeroController's own 24,008 IL instructions there
        // are ZERO calls to HeroController.instance and 19 touches of _instance, all singleton
        // plumbing (get_SilentInstance 10, Awake 5, OnDestroy 2, get_UnsafeInstance 1,
        // SceneInit 1). None in movement, combat or physics — a HeroController drives itself
        // through `this`, so a second one runs its own dash, wall-cling and pogo unaided.
        //
        // THE TRAP: get_SilentInstance lazily re-caches. When _instance is null it calls
        // FindObjectOfType<HeroController>(), STORES the result, fires OnHeroInstanceSet and
        // DontDestroyOnLoads it. FindObjectOfType returns an arbitrary match, so a null window
        // that outlives one call can hand the singleton to player 2 permanently. The adoption
        // therefore closes the window inside one synchronous Instantiate call, in a finally.
        public static readonly HookTarget HeroControllerAwake =
            new HookTarget("HeroController", "Awake", HookKind.Method, "Coop");

        public static readonly HookTarget HeroControllerInstanceField =
            new HookTarget("HeroController", "_instance", HookKind.Field, "Coop");

        public static readonly HookTarget HeroControllerOnDestroy =
            new HookTarget("HeroController", "OnDestroy", HookKind.Method, "Coop");

        // GIVING PLAYER 2 THEIR OWN INPUT. Also not patched, and also load-bearing.
        //
        // The reason "movement and dash drive both Hornets at once" is a one-field problem rather
        // than an architectural one was MEASURED, not assumed. Every input path in HeroController
        // reads the INSTANCE field `inputHandler` - 21 methods, including UpdateMoveInput, Update,
        // FixedUpdate, IsPressingOnlyDown and LookForInput for movement; Dash, HeroDash,
        // HeroDashPressed and CanWallScramble for the dash; DoAttack and CanAttackAction for the
        // needle - and NOT ONE of them calls a singleton getter. UpdateMoveInput's entire body is
        // `this.move_input = this.inputHandler.inputActions.MoveVector.Vector.x`.
        //
        // So player 2 mirrors player 1 for one reason: the clone copied the field, and both point
        // at the same InputHandler. Point player 2's somewhere else and they drive themselves,
        // with no Harmony patch and nothing to stop matching on a game update.
        //
        // The second handler is built with the SAME singleton adoption as the spawn, because
        // InputHandler is a ManagerSingleton too (its Awake is literally
        // `ManagerSingleton<InputHandler>.Awake(); OnAwake();`). It must be added to the handler's
        // OWN GameObject, because OnAwake does GetComponent<GameManager>() and null-refs anywhere
        // else.
        public static readonly HookTarget HeroControllerInputHandlerField =
            new HookTarget("HeroController", "inputHandler", HookKind.Field, "Coop");

        public static readonly HookTarget InputHandlerInputActions =
            new HookTarget("InputHandler", "inputActions", HookKind.Field, "Coop");

        // The gates HeroController.LookForInput passes BEFORE it reads a single movement axis.
        // Measured in IL, in order: IsInputBlocked(), GameState, isPaused, isGameplayScene,
        // acceptingInput. The middle two live on GameManager and are shared -- if those were shut
        // player 1 could not move either -- so only these three can single out player 2.
        //
        // They are per-hero state that GameManager opens during scene entry, for the ONE hero it
        // knows about: SceneInit is only ever called on HeroController.instance. A clone is never
        // told, which is how player 2 can hold a fully populated action set, report every binding
        // healthy, and stand perfectly still.
        public static readonly HookTarget HeroControllerIsInputBlocked =
            new HookTarget("HeroController", "IsInputBlocked", HookKind.Method, "Coop");

        public static readonly HookTarget HeroControllerIsGameplayScene =
            new HookTarget("HeroController", "isGameplayScene", HookKind.Field, "Coop");

        public static readonly HookTarget HeroControllerAcceptingInput =
            new HookTarget("HeroController", "acceptingInput", HookKind.Field, "Coop");

        // The only writer of acceptingInput that is safe to call on a hero the game is not
        // managing. Measured in IL it is `if (!isHeroInPosition) return; if (cState.transitioning)
        // return; if (cState.hazardRespawning) return; acceptingInput = true;` -- three guards and
        // one write, all of them on the hero it is called on. SceneInit would also open the gate
        // and is NOT usable here: it re-enters the whole scene, through the shared GameManager.
        public static readonly HookTarget HeroControllerAcceptInput =
            new HookTarget("HeroController", "AcceptInput", HookKind.Method, "Coop");

        // Takes a binding OUT of the list an action reads each frame, which is how player 2's
        // keyboard bindings are removed so one keypress stops driving two Hornets.
        //
        // The public RemoveBinding is NOT a milder version of this - it is the wrong method.
        // Measured in IL: RemoveBinding sets BoundTo to null and stops, leaving the entry in
        // regularBindings; HardRemoveBinding sets BoundTo to null AND calls
        // regularBindings.RemoveAt. Only the second one strips anything. It is non-public, which
        // is a reason to reach it by reflection, not a reason to call the one that does not work.
        public static readonly HookTarget PlayerActionHardRemoveBinding =
            new HookTarget("InControl.PlayerAction", "HardRemoveBinding", HookKind.Method, "Coop");

        // Fills an action set with the game's real bindings. Player 2's set is EMPTY when it is
        // built: measured in IL, InputHandler.OnAwake does `inputActions = new HeroActions()` and
        // HeroActions' constructor only calls CreatePlayerAction -- not one AddDefaultBinding
        // between them. Every binding arrives through here, via SetupNonMappableBindings and the
        // keyboard mapping.
        public static readonly HookTarget InputHandlerLoadSavedInputBindings =
            new HookTarget("InputHandler", "LoadSavedInputBindings", HookKind.Method, "Coop");

        // The gate on the method above: it returns immediately unless this is set, which normally
        // happens in the Start() player 2's handler is deliberately never allowed to run.
        public static readonly HookTarget InputHandlerHasSetup =
            new HookTarget("InputHandler", "hasSetup", HookKind.Field, "Coop");

        // A STATIC broadcast that LoadSavedInputBindings fires with whatever set it just built.
        // Silenced across player 2's population so the whole game is not handed player 2's
        // actions; see CoopModule.AttachOwnInput.
        public static readonly HookTarget InputHandlerOnUpdateHeroActions =
            new HookTarget("InputHandler", "OnUpdateHeroActions", HookKind.Field, "Coop");

        /// <summary>Every target, for the verification test.</summary>
        public static IReadOnlyList<HookTarget> All { get; } = BuildAll();

        /// <summary>
        /// The actions player 2 cannot play without, one target apiece, so the names in
        /// <see cref="Rules.CoopRules.EssentialActions"/> are VERIFIED against the shipped
        /// assembly rather than trusted.
        ///
        /// Built from that list rather than repeating it. A second copy of seven strings is
        /// exactly the kind of duplicate that drifts and then passes: the test would confirm
        /// the copy while the runtime read the original.
        /// </summary>
        private static HookTarget[] BuildEssentialActionTargets()
        {
            var names = Rules.CoopRules.EssentialActions;
            var targets = new HookTarget[names.Length];

            for (var i = 0; i < names.Length; i++)
            {
                targets[i] = new HookTarget("HeroActions", names[i], HookKind.Field, "Coop");
            }

            return targets;
        }

        private static List<HookTarget> BuildAll()
        {
            var all = new List<HookTarget>
            {
                HeroRespawned,
                Die,
                BeginSceneTransition,
                SetHazardRespawn,
                CocoonBroken,
                CorpseMoneyPool,
                CurrentMaxHealth,
                GetInt,
                MaxHealthField,
                PlayerDataAddHealth,
                PlayerDataTakeHealth,
                PlayerDataMaxHealth,
                TakeDamage,
                GeoControlCollected,
                CurrencyManagerAddGeo,
                MapPinIsActive,
                EnableUnlockedAreas,
                HasAnyPin,
                PinBenchField,
                PlayerActionSetUpdate,
                PlayerActionSetIncludeDevices,
                PlayerActionSetDevice,
                InputManagerDevices,
                InputDeviceNull,
                HeroControllerAwake,
                HeroControllerInstanceField,
                HeroControllerOnDestroy,
                HeroControllerInputHandlerField,
                InputHandlerInputActions,
                HeroControllerIsInputBlocked,
                HeroControllerIsGameplayScene,
                HeroControllerAcceptingInput,
                HeroControllerAcceptInput,
                PlayerActionHardRemoveBinding,
                InputHandlerLoadSavedInputBindings,
                InputHandlerHasSetup,
                InputHandlerOnUpdateHeroActions,
            };

            all.AddRange(BuildEssentialActionTargets());

            return all;
        }
    }
}
