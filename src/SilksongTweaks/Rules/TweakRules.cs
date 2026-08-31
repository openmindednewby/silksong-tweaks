namespace SilksongTweaks.Rules
{
    /// <summary>
    /// Every decision this mod makes, as pure functions over primitives.
    ///
    /// Deliberately free of Unity and BepInEx types so they run in a normal xUnit project in
    /// milliseconds. The Harmony patches are thin shims: read game state, call a rule here,
    /// write the result back. The bugs live in this file, so this is what gets tested.
    /// </summary>
    public static class DamageRules
    {
        /// <summary>
        /// Scale incoming damage. Never turns a real hit into zero unless the player explicitly
        /// asked for invulnerability (multiplier 0), because a hit that deals no damage but still
        /// triggers knockback and i-frames reads as a broken game rather than a merciful one.
        /// </summary>
        public static int Scale(int incoming, float multiplier)
        {
            if (incoming <= 0) return incoming;
            if (multiplier <= 0f) return 0;

            var scaled = (int)System.Math.Round(incoming * (double)multiplier);
            if (scaled < 1) scaled = 1;
            return scaled;
        }
    }

    public static class HealthRules
    {
        public const int MinMasks = 1;
        public const int MaxMasks = 20;

        /// <summary>
        /// Resolve the max health the game should see.
        ///
        /// The configured value replaces the vanilla base rather than adding to it, so the slider
        /// reads as an absolute "how many masks do I have". Mask shards already collected are
        /// still honoured on top, so upgrading never makes you weaker than the slider promises.
        /// </summary>
        public static int Resolve(int vanillaMax, int configuredMasks, bool enabled)
        {
            if (!enabled) return vanillaMax;

            var target = Clamp(configuredMasks, MinMasks, MaxMasks);
            return vanillaMax > target ? vanillaMax : target;
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }

    public static class MoneyRules
    {
        public const float MinMultiplier = 1f;
        public const float MaxMultiplier = 10f;

        /// <summary>
        /// Scale a rosary pickup.
        ///
        /// Rounds rather than truncates, so a 1.5x multiplier on a single rosary yields 2 instead
        /// of 1 — truncation makes small drops feel like the setting is ignored. A pickup worth
        /// something never scales to nothing.
        /// </summary>
        public static int Scale(int amount, float multiplier)
        {
            if (amount <= 0) return amount;
            if (multiplier <= MinMultiplier) return amount;

            var capped = multiplier > MaxMultiplier ? MaxMultiplier : multiplier;

            // AwayFromZero, NOT the default. .NET rounds halves to EVEN, so 3 x 1.5 would pay 4
            // while 5 x 1.5 pays 8 — the same multiplier rounding in different directions, which
            // reads as the setting being unreliable rather than as a rounding rule.
            var scaled = System.Math.Round(
                amount * (double)capped, System.MidpointRounding.AwayFromZero);

            if (scaled < amount) return amount;
            return scaled > int.MaxValue ? int.MaxValue : (int)scaled;
        }
    }

    public static class DeathPurseRules
    {
        /// <summary>
        /// How many of the rosaries you were carrying stay in your hand when you die.
        ///
        /// Vanilla is 0% — everything drops. 100% means death costs nothing. Truncates rather
        /// than rounds up, so a percentage can never hand back more than you were carrying.
        /// </summary>
        public static int KeepOnDeath(int carried, int percent)
        {
            if (carried <= 0) return 0;
            if (percent <= 0) return 0;
            if (percent >= 100) return carried;

            return (int)(carried * (percent / 100.0));
        }
    }

    public static class CocoonRules
    {
        /// <summary>
        /// How many rosaries the new death cocoon should hold.
        ///
        /// Vanilla replaces the pool, so dying twice destroys the first cocoon's contents. Here
        /// the surviving fraction of the previous pool is carried into the new one. A fraction of
        /// 1 loses nothing; 0 reproduces vanilla exactly, which is what makes the setting a
        /// genuine dial rather than an on/off cheat.
        /// </summary>
        public static int Merge(int previousPool, int carriedThisDeath, float keepFraction)
        {
            if (previousPool < 0) previousPool = 0;
            if (carriedThisDeath < 0) carriedThisDeath = 0;

            if (keepFraction <= 0f) return carriedThisDeath;
            if (keepFraction > 1f) keepFraction = 1f;

            var kept = (int)(previousPool * (double)keepFraction);
            var total = (long)kept + carriedThisDeath;

            return total > int.MaxValue ? int.MaxValue : (int)total;
        }
    }

    /// <summary>
    /// Which input devices one game INSTANCE is allowed to hear.
    ///
    /// Local co-op runs Silksong twice out of one install folder, so this has to be decided per
    /// PROCESS rather than per config file — hence the environment variable. The parsing lives
    /// here, free of Unity and BepInEx, because "the launcher set the variable and the game
    /// ignored it" is a silent failure, and a silent failure deserves a test.
    ///
    /// MEASURED, from the IL of InControl.PlayerActionSet.FindActiveDevice in Silksong
    /// 1.0.30000: when IncludeDevices and ExcludeDevices are BOTH empty the method returns
    /// InputManager.ActiveDevice — every pad. An EMPTY list therefore fails OPEN, which means
    /// "hear no pad at all" cannot be expressed by leaving the list empty, and an out-of-range
    /// joystick index quietly reverts to hearing everything. Keyboard-only has to be its own
    /// mode, filling the list with a device that is never attached.
    /// </summary>
    public static class ControllerRules
    {
        /// <summary>Mute every pad. The keyboard is untouched — it cannot be filtered at all.</summary>
        public const int KeyboardOnly = -1;

        /// <summary>Vanilla: every attached pad drives this instance. The default.</summary>
        public const int AllDevices = 0;

        public const int MinIndex = KeyboardOnly;

        /// <summary>InControl's practical device count; local co-op only ever needs two.</summary>
        public const int MaxIndex = 4;

        /// <summary>The variable the launcher sets, one value per process.</summary>
        public const string EnvironmentVariable = "SILKSONG_JOYSTICK";

        /// <summary>
        /// The mode this process should run in: the environment variable when it holds something
        /// we understand, otherwise the configured value.
        ///
        /// An UNRECOGNISED variable is ignored rather than clamped. Clamping would turn a typo
        /// such as 11 into "lock to pad 4" — a pad that is almost certainly not plugged in, which
        /// the runtime then treats as "no pad" and falls back to every pad. Doing something
        /// plausible but wrong, silently, is the exact failure this module exists to prevent.
        /// </summary>
        public static int Resolve(string environmentValue, int configuredIndex)
        {
            if (TryParseOverride(environmentValue, out var overridden)) return overridden;

            if (configuredIndex < MinIndex) return MinIndex;
            return configuredIndex > MaxIndex ? MaxIndex : configuredIndex;
        }

        /// <summary>
        /// True when the value names a mode, with the index written to <paramref name="index"/>.
        ///
        /// Words are accepted alongside the numbers because a launcher line reading
        /// SILKSONG_JOYSTICK=keyboard explains itself to whoever reads the script next, and -1
        /// does not.
        /// </summary>
        public static bool TryParseOverride(string environmentValue, out int index)
        {
            index = AllDevices;
            if (string.IsNullOrEmpty(environmentValue)) return false;

            var trimmed = environmentValue.Trim();

            if (trimmed.Equals("keyboard", System.StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("none", System.StringComparison.OrdinalIgnoreCase))
            {
                index = KeyboardOnly;
                return true;
            }

            int parsed;
            if (!int.TryParse(trimmed, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
            {
                return false;
            }

            if (parsed < MinIndex || parsed > MaxIndex) return false;

            index = parsed;
            return true;
        }

        public static bool IsKeyboardOnly(int index) => index == KeyboardOnly;

        /// <summary>Human wording, for the panel readout and the startup log line.</summary>
        public static string Describe(int index)
        {
            if (index == KeyboardOnly) return "keyboard only";
            if (index == AllDevices) return "all pads";
            return "pad " + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Same-screen co-op: where player 2 spawns, and how far they may stray.
    ///
    /// THE LEASH IS DERIVED FROM THE CAMERA, NOT CONFIGURED AS A DISTANCE. Silksong's gameplay
    /// camera never changes its zoom — measured: the only five writers of orthographicSize are a
    /// render-to-texture rig, aspect-ratio letterboxing, a PlayMaker cutscene action, a reflection
    /// probe and a water effect, none of them gameplay. So the view is a fixed size in world
    /// units, and "how far can player 2 go" has an exact answer: to the edge of it. A hardcoded
    /// distance would be wrong on every aspect ratio but the one it was tuned on.
    ///
    /// Zooming the camera out to frame both players was the alternative, and it was rejected
    /// rather than deferred: every room is authored assuming one screenful, so pulling back shows
    /// the unpainted void past the room's edge — a content problem, unfixable in code.
    /// </summary>
    public static class CoopRules
    {
        /// <summary>Fraction of the half-view kept as a margin, so player 2 never straddles the edge.</summary>
        public const float MinMargin = 0f;

        public const float MaxMargin = 0.45f;

        /// <summary>Roughly one Hornet-width in from the edge at 16:9.</summary>
        public const float DefaultMargin = 0.15f;

        /// <summary>
        /// Never let the usable box collapse to nothing, whatever the margin and aspect say.
        /// A zero-width leash would pin player 2 exactly on player 1 and read as "player 2 is
        /// stuck inside me", which looks like a spawn bug rather than a boundary.
        /// </summary>
        /// <summary>How often the two heroes are told again to ignore each other.</summary>
        public const float CollisionRefreshSeconds = 0.5f;

        /// <summary>
        /// Whether the collision exemption between the two heroes is due to be re-applied.
        ///
        /// Re-applied rather than set once, because Physics2D.IgnoreCollision is stored per
        /// COLLIDER PAIR and is forgotten the moment either collider is disabled and re-enabled.
        /// Hornet does exactly that during dashes, hazard respawns and transitions -- so a
        /// one-shot call is the same defect as opening the input gate once at spawn: correct at
        /// the instant it runs, and quietly gone by the time it matters.
        /// </summary>
        public static bool ShouldRefreshCollisionIgnores(float secondsSinceLast)
        {
            return secondsSinceLast >= CollisionRefreshSeconds;
        }

        public const float MinLeashLimit = 1f;

        /// <summary>
        /// Player 2 appears beside player 1, not on top of them: two Hornets at the same point
        /// look like one Hornet, and the first question a co-op spawn has to answer is "did it
        /// work". Positive X so the offset is visible without moving the camera.
        /// </summary>
        public const float SpawnOffsetX = 1.5f;

        /// <summary>The pad player 2 gets unless told otherwise: the first one attached.</summary>
        public const int Player2PadDefault = 1;

        /// <summary>No controller is available for player 2. Not an index - an outcome.</summary>
        public const int NoPad = 0;

        /// <summary>
        /// How long the game must CONTINUOUSLY report a non-gameplay scene before player 2 is
        /// removed.
        ///
        /// A grace period rather than an immediate check, and the grace is the whole point: a
        /// door between two rooms is also a scene load, and the game reports non-gameplay for a
        /// few frames in the middle of one. Removing on the first such frame would delete player
        /// 2 every time the pair walked through a door -- a far more visible fault than the one
        /// being fixed. A quit to the menu stays non-gameplay indefinitely, so a threshold
        /// separates the two without needing to know a single scene name.
        /// </summary>
        public const float NonGameplayGraceSeconds = 1f;

        /// <summary>
        /// Runs the grace timer: accumulates while the scene is non-gameplay, and RESETS the
        /// moment gameplay returns. The reset is what makes a room transition survivable.
        /// </summary>
        public static float AccumulateNonGameplay(float held, bool nonGameplay, float delta)
        {
            if (!nonGameplay) return 0f;
            return delta <= 0f ? held : held + delta;
        }

        /// <summary>True once the non-gameplay state has lasted long enough to be a real exit.</summary>
        public static bool ShouldRemovePlayer2(float heldSeconds) =>
            heldSeconds >= NonGameplayGraceSeconds;

        /// <summary>
        /// True when a binding of this kind belongs to PLAYER 2's action set.
        ///
        /// Only device bindings do, and the reason is the whole reason this rule exists rather
        /// than being assumed. InControl resolves ONE device per action set per frame and hands
        /// it to every binding, so restricting a set to a single pad is enough to separate two
        /// GAMEPADS. It is NOT enough to separate a gamepad from the keyboard: a KeyBindingSource
        /// ignores the device it is handed and reads the keyboard directly.
        ///
        /// Left alone, player 2's cloned action set therefore still answers to WASD - which is
        /// indistinguishable from the defect this exists to fix: one keypress, two Hornets. The
        /// keyboard cannot be filtered, so those bindings have to be REMOVED instead.
        /// </summary>
        public static bool BelongsToPlayer2(CoopBindingKind kind) => kind == CoopBindingKind.Device;

        /// <summary>
        /// The actions player 2 is not worth having without, spelled exactly as HeroActions
        /// spells them.
        ///
        /// This list is what turns a BINDING COUNT into an answer. "16 controller bindings kept"
        /// proves player 2 kept something; it cannot tell a player 2 who can run and dash from
        /// one who kept sixteen menu bindings and cannot move, and those two are identical in a
        /// log and opposite on the sofa. Movement and dash are named here because they are the
        /// controls whose sharing started this: one keypress, two Hornets.
        ///
        /// Attack is included even though sharing it was acceptable - "fine to share" is not the
        /// same as "fine to lose".
        ///
        /// The names are checked against the shipped assembly by HookTargets, not trusted. On
        /// their own they are seven strings nobody verifies, and a single typo would quietly make
        /// every action non-essential: the warning below would never fire and the check would
        /// pass forever having tested nothing.
        /// </summary>
        public static readonly string[] EssentialActions =
        {
            "Left", "Right", "Up", "Down", "Jump", "Dash", "Attack",
        };

        /// <summary>
        /// True when losing this action leaves player 2 unable to PLAY, as opposed to merely
        /// unable to open a menu.
        /// </summary>
        /// <summary>
        /// Whether player 2's input gate has to be re-opened this frame.
        ///
        /// Mirroring player 1 rather than forcing the gate open. The game closes acceptingInput
        /// through nine paths and re-opens it through three, and all three run on
        /// HeroController.instance -- which player 2 deliberately is not. Player 2 can therefore
        /// be silenced by nine routes and revived by none, which is why opening the gate once at
        /// spawn does not hold.
        ///
        /// Keyed on player 1 so the mirror stays honest in both directions: when the game takes
        /// input away from player 1 for a cutscene, a pause or a room transition, this reopens
        /// nothing and player 2 goes quiet with them. Forcing the gate unconditionally would let
        /// player 2 run around during a cutscene.
        /// </summary>
        public static bool ShouldReopenInputGate(bool player1Accepting, bool player2Accepting)
        {
            return player1Accepting && !player2Accepting;
        }

        /// <summary>
        /// Whether player 2 must stop simulating THIS FRAME, ahead of being removed.
        ///
        /// Two separate questions, deliberately not merged. Leaving gameplay decides whether
        /// player 2 should eventually go, and that decision is graced by a second so a door
        /// between two rooms cannot delete them. The managers being gone decides whether player 2
        /// is safe to keep TICKING meanwhile, and it admits no grace at all:
        /// HeroController.FixedUpdate reaches GetMaxFallVelocity, which reaches
        /// ToolItemManager.IsToolEquipped, which dereferences its singleton without checking it.
        ///
        /// Gated on the managers rather than on the scene because every door reports non-gameplay
        /// for a few frames while the managers stay alive. Stopping the hero on the scene alone
        /// would disable and re-enable player 2 at every doorway to silence a line that only ever
        /// appears on quit.
        /// </summary>
        public static bool ShouldStopSimulating(bool nonGameplay, bool managersGone)
        {
            return nonGameplay && managersGone;
        }

        /// <summary>How long to keep waiting for the pad's buttons to become copyable.</summary>
        public const float PadAdoptionWatchSeconds = 30f;

        public const float PadAdoptionPollSeconds = 0.5f;

        /// <summary>
        /// Whether it is still worth trying to give player 2 the pad's buttons.
        ///
        /// Bounded rather than endless because the two reasons this fails are different: the pad
        /// has not been TOUCHED yet (fixed by the next press, well inside the window) or player 1
        /// genuinely has no pad binding for that action (never fixed by waiting). An unbounded
        /// loop would make those two look identical and would poll for the rest of the session.
        /// </summary>
        public static bool ShouldKeepAdoptingPadButtons(float elapsedSeconds, int deadEssentials)
        {
            if (deadEssentials <= 0) return false;
            return elapsedSeconds < PadAdoptionWatchSeconds;
        }

        public static bool IsEssentialAction(string actionName)
        {
            if (string.IsNullOrEmpty(actionName)) return false;

            foreach (var essential in EssentialActions)
            {
                if (essential == actionName) return true;
            }

            return false;
        }

        /// <summary>
        /// Which attached pad drives player 2, or <see cref="NoPad"/> when the chosen one is not
        /// plugged in.
        ///
        /// FAILS CLOSED, and deliberately the opposite way round to <see cref="ControllerRules"/>.
        /// There, a missing pad falls back to every pad, because deadening the controls mid-fight
        /// reads to a player as the game freezing. Here that same fallback would hand player 2
        /// the SHARED input - which is precisely the defect being fixed, and would look like the
        /// feature quietly not working while reporting success. A player 2 who cannot move is a
        /// visible, explicable state; a player 2 who mirrors player 1 is the bug wearing the
        /// fix's clothes.
        /// </summary>
        public static int ResolvePlayer2Pad(int configured, int attachedPadCount)
        {
            if (configured < 1) return NoPad;
            return configured > attachedPadCount ? NoPad : configured;
        }

        /// <summary>
        /// Half the visible width in world units. Unity's orthographicSize is the half-HEIGHT,
        /// so width follows from the aspect ratio — which is why an ultrawide monitor gets a
        /// longer leash for free rather than needing a different setting.
        /// </summary>
        public static float VisibleHalfWidth(float orthographicSize, float aspect)
        {
            if (orthographicSize <= 0f || aspect <= 0f) return 0f;
            return orthographicSize * aspect;
        }

        /// <summary>
        /// The half-extent player 2 may reach on one axis, pulled in by the margin and floored
        /// so it can never become degenerate.
        /// </summary>
        public static float LeashLimit(float halfExtent, float marginFraction)
        {
            var margin = Clamp(marginFraction, MinMargin, MaxMargin);
            var limit = halfExtent * (1f - margin);
            return limit < MinLeashLimit ? MinLeashLimit : limit;
        }

        /// <summary>
        /// Player 2's offset from player 1 on one axis, clamped to the leash.
        ///
        /// Returns the offset rather than a position so the caller stays responsible for the
        /// coordinate space, and so this can be tested without a Transform.
        /// </summary>
        public static float ClampOffset(float offset, float limit)
        {
            if (limit <= 0f) return 0f;
            if (offset > limit) return limit;
            if (offset < -limit) return -limit;
            return offset;
        }

        /// <summary>
        /// Player 2's velocity on one axis, with the component driving them FURTHER out
        /// cancelled once they are past the leash.
        ///
        /// Clamping the position alone was not enough. The position is re-written every frame
        /// while player 2 is outside, but the dash kept applying its own velocity outward, so the
        /// two fought each other sixty times a second: player 2 read as STUCK at the boundary
        /// rather than stopped at it, and the rest of the dash was spent going nowhere.
        ///
        /// Asymmetric on purpose. Velocity heading BACK towards player 1 is never touched, or the
        /// boundary would become a trap that player 2 could not dash out of. For the same reason
        /// this only acts where <see cref="IsOutside"/> says the position clamp acts: a velocity
        /// clamp with a wider reach than the position clamp is silent drag with no visible cause.
        /// </summary>
        public static float ClampVelocity(float offset, float velocity, float limit)
        {
            if (limit <= 0f) return velocity;
            if (offset > limit && velocity > 0f) return 0f;
            if (offset < -limit && velocity < 0f) return 0f;
            return velocity;
        }

        /// <summary>True when the clamp would actually move player 2 — i.e. they hit the wall.</summary>
        public static bool IsOutside(float offset, float limit)
        {
            if (limit <= 0f) return false;
            return offset > limit || offset < -limit;
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            return value > max ? max : value;
        }
    }


    /// <summary>
    /// Where a binding reads its state from, as far as splitting two players is concerned.
    ///
    /// Mirrors InControl's BindingSource subclasses without naming them, so the decision in
    /// <see cref="CoopRules.BelongsToPlayer2"/> stays testable in a plain xUnit process with no
    /// Unity and no game assembly loaded.
    /// </summary>
    public enum CoopBindingKind
    {
        /// <summary>Reads the device the action set resolved. Separable per player.</summary>
        Device,

        /// <summary>Reads the keyboard directly, ignoring the device. NOT separable.</summary>
        Keyboard,

        /// <summary>Reads the mouse directly, ignoring the device. NOT separable.</summary>
        Mouse,

        /// <summary>Anything else. Treated as inseparable, because unknown is not safe.</summary>
        Unknown,
    }

}
