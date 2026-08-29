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
}
