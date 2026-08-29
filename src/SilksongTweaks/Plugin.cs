using System;
using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using InControl;
using SilksongTweaks.Modules;
using SilksongTweaks.Ui;
using UnityEngine;

namespace SilksongTweaks
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.dloizides.silksongtweaks";
        public const string PluginName = "Silksong Tweaks";
        public const string PluginVersion = "1.0.0";

        public static Plugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        private ModuleRegistry _registry;
        private TweakWindow _window;
        private ConfigEntry<KeyCode> _toggleKey;
        private ConfigEntry<KeyCode> _gamepadToggleButton;
        private ConfigEntry<bool> _freezeWhileOpen;
        private ConfigEntry<bool> _runInBackground;
        private bool _forcedRunInBackground;
        private bool _uiBroken;
        private bool _wasVisible;
        private bool _panelModeApplied;
        private bool _stickComboHeld;
        private float _timeScaleBeforeOpen = 1f;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            try
            {
                _toggleKey = Config.Bind("General", "ToggleKey", KeyCode.F8,
                    "Opens and closes the Silksong Tweaks panel.");

                // JoystickButton6 is Back/View on an Xbox pad and Share on a DualShock. Chosen
                // because it is not bound to anything in normal play, so opening the panel never
                // costs you a jump or an attack.
                _gamepadToggleButton = Config.Bind("General", "GamepadToggleButton",
                    KeyCode.JoystickButton6,
                    "Gamepad button that opens the panel. JoystickButton6 is Back/View/Share.");

                _freezeWhileOpen = Config.Bind("General", "FreezeGameWhileOpen", true,
                    "Pause the game while the panel is open, so navigating it does not also " +
                    "move Hornet. Turn off if it conflicts with anything.");

                // Local co-op is two windows side by side, and only one of them can have focus.
                // Unity STOPS CALLING Update on an unfocused window by default, so without this
                // player 2's game freezes the instant player 1 clicks their own window — which
                // reads as a crash rather than as a setting. See ApplyRunInBackground.
                _runInBackground = Config.Bind("General", "RunInBackground", true,
                    "Keep simulating while this window is not focused. Required for local co-op: " +
                    "without it the unfocused instance freezes. Turn off to restore Unity's " +
                    "default behaviour of pausing an unfocused window.");

                ApplyRunInBackground();

                _registry = new ModuleRegistry(Log);
                _registry.Add(new ReturnToDeathModule());
                _registry.Add(new KeepRosariesModule());
                _registry.Add(new MaxHealthModule());
                _registry.Add(new DamageTakenModule());
                _registry.Add(new RosaryMultiplierModule());
                _registry.Add(new MapPinsModule());
                _registry.Add(new ControllerLockModule());
                _registry.Add(new CoopModule());

                _registry.ApplyAll(Config, new Harmony(PluginGuid));
                _window = new TweakWindow(_registry) { HotkeyLabel = _toggleKey.Value.ToString() };

                Log.LogInfo($"{PluginName} {PluginVersion} ready. Press {_toggleKey.Value} for the panel.");
            }
            catch (Exception ex)
            {
                // Awake must never throw: a dead plugin with no panel is strictly worse than a
                // panel that opens and explains what went wrong.
                Log.LogError($"startup failed: {ex}");
            }
        }

        /// <summary>Lets modules run coroutines without each becoming a MonoBehaviour.</summary>
        public Coroutine Run(IEnumerator routine) => StartCoroutine(routine);

        /// <summary>
        /// Both stick clicks (L3 + R3) together open and close the panel.
        ///
        /// WHY A COMBO, AND WHY READ IT THROUGH InControl:
        /// The original gamepad binding used UnityEngine.Input with KeyCode.JoystickButton6, and
        /// it simply never fired — Silksong reads gamepads through InControl, and legacy KeyCode
        /// mapping for pad buttons is unreliable and differs between controllers. Reading the
        /// device InControl already owns is the only mapping guaranteed to match the pad in your
        /// hands.
        ///
        /// L3 + R3 because no single button is safe: every face, shoulder and d-pad button does
        /// something in play, and Back/View is not present on every pad. Two stick clicks at once
        /// is effectively never pressed by accident and exists on every controller.
        ///
        /// This reads the DEVICE directly rather than an action set, so it keeps working while the
        /// panel is muting gamepad input to the game — otherwise the panel could be opened and
        /// never closed.
        /// </summary>
        private bool GamepadComboWasPressed()
        {
            var held = false;

            try
            {
                var devices = InputManager.Devices;
                if (devices == null) return false;

                for (var i = 0; i < devices.Count; i++)
                {
                    var device = devices[i];
                    if (device == null || !device.IsAttached) continue;

                    if (device.LeftStickButton.IsPressed && device.RightStickButton.IsPressed)
                    {
                        held = true;
                        break;
                    }
                }
            }
            catch
            {
                // InControl not ready yet, or the API moved. The keyboard hotkey still works.
                return false;
            }

            // Edge-triggered: holding the combo must toggle once, not once per frame.
            var pressed = held && !_stickComboHeld;
            _stickComboHeld = held;
            return pressed;
        }

        private void Update()
        {
            if (_window == null || _toggleKey == null) return;

            if (Input.GetKeyDown(_toggleKey.Value)
                || (_gamepadToggleButton != null && Input.GetKeyDown(_gamepadToggleButton.Value))
                || GamepadComboWasPressed())
            {
                _window.Visible = !_window.Visible;
            }

            // Unscaled, so navigation keeps its repeat rate even while the game is frozen.
            _window.HandleInput(Time.unscaledDeltaTime);

            ApplyFreeze();
            ApplyPanelMode();
            ApplyRunInBackground();
        }

        /// <summary>
        /// Keeps Unity simulating while this window is unfocused, which is what lets two
        /// instances run side by side at all.
        ///
        /// Re-asserted every frame rather than set once in Awake, for the same reason the cursor
        /// is: the game owns this flag too, and a value set at startup is not a value that stays.
        /// The check is one static read, so the cost of being sure is nil.
        ///
        /// Switching the toggle off puts the flag BACK, but only if we were the ones who moved
        /// it. A build whose player settings already ran in background should keep doing so when
        /// this tweak is turned off — turning a tweak off must undo our change, not impose the
        /// opposite one.
        ///
        /// KNOWN LIMIT, and the first thing to check if co-op still stalls: this governs only
        /// whether Unity keeps calling Update. A game that pauses itself on lost focus in its own
        /// code would still pause, and that needs a different hook entirely. The log line below
        /// is what tells the two apart.
        /// </summary>
        private void ApplyRunInBackground()
        {
            if (_runInBackground == null) return;

            if (!_runInBackground.Value)
            {
                if (!_forcedRunInBackground) return;

                _forcedRunInBackground = false;
                Application.runInBackground = false;
                Log.LogInfo("runInBackground handed back to the game (RunInBackground off).");
                return;
            }

            if (Application.runInBackground) return;

            if (!_forcedRunInBackground)
            {
                Log.LogInfo("runInBackground was off; forcing it on so an unfocused window " +
                            "keeps simulating. Local co-op needs this.");
            }

            _forcedRunInBackground = true;
            Application.runInBackground = true;
        }

        /// <summary>
        /// While the panel is open: show the mouse, and stop gamepad input reaching the game.
        ///
        /// Both are re-asserted EVERY FRAME rather than once on open, because the game owns these
        /// too and will quietly take them back — Silksong hides the cursor during play, so setting
        /// it once leaves you clicking at an invisible pointer a moment later.
        ///
        /// Without the input block, pressing A to flip a toggle also makes Hornet attack, and the
        /// d-pad drives both the panel and the game's own menus at once. Freezing time does not
        /// prevent it: Update still runs and input is still delivered.
        /// </summary>
        private void ApplyPanelMode()
        {
            var open = _window.Visible;

            if (open)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
                ControllerLockModule.SuppressGameInput = true;
                _panelModeApplied = true;
                return;
            }

            if (!_panelModeApplied) return;
            _panelModeApplied = false;

            // Hand the cursor back to the game rather than forcing it visible forever.
            ControllerLockModule.SuppressGameInput = false;
            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.None;
        }

        /// <summary>
        /// Freezes gameplay while the panel is open so stick input navigates the menu instead of
        /// also walking Hornet into a hazard. The previous timeScale is restored rather than
        /// assumed to be 1, so we never clobber a pause the game set itself.
        /// </summary>
        private void ApplyFreeze()
        {
            if (_freezeWhileOpen == null || !_freezeWhileOpen.Value)
            {
                _wasVisible = _window.Visible;
                return;
            }

            if (_window.Visible == _wasVisible) return;
            _wasVisible = _window.Visible;

            if (_window.Visible)
            {
                _timeScaleBeforeOpen = Time.timeScale;
                Time.timeScale = 0f;
                return;
            }

            Time.timeScale = _timeScaleBeforeOpen <= 0f ? 1f : _timeScaleBeforeOpen;
        }

        private void OnDestroy()
        {
            // Never leave the game frozen, mute or cursor-locked if the plugin is torn down while
            // the panel is open — any of those would look like the game itself had broken.
            if (_wasVisible && Time.timeScale == 0f) Time.timeScale = 1f;
            ControllerLockModule.SuppressGameInput = false;
        }

        private void OnGUI()
        {
            if (_window == null || _uiBroken) return;

            try
            {
                _window.Draw();
            }
            catch (Exception ex)
            {
                // An exception here fires every frame: thousands of log lines a minute and a
                // visible framerate collapse that reads as the GAME breaking. Fail once, loudly,
                // then stay quiet — the tweaks themselves keep working without the panel.
                _uiBroken = true;
                Log.LogError($"UI disabled after a draw error: {ex}");
            }
        }
    }
}
