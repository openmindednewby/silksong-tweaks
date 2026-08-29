using System.Collections.Generic;
using SilksongTweaks.Modules;
using UnityEngine;

namespace SilksongTweaks.Ui
{
    /// <summary>
    /// The tweak panel. Renders purely from what modules expose — name, settings, status — so
    /// adding a tweak never touches this file.
    ///
    /// Navigable by mouse, keyboard or gamepad. IMGUI supplies no focus model, so this keeps a
    /// flat index over every editable row and highlights the current one.
    /// </summary>
    public sealed class TweakWindow
    {
        private const int WindowId = 0x51_4B_53;
        private static readonly Vector2 Size = new Vector2(600f, 600f);
        private const int FloatSliderSteps = 20;

        /// <summary>Three lines at the hint font. Fixed — see <see cref="DrawHint"/>.</summary>
        private const float HintHeight = 52f;

        private readonly ModuleRegistry _registry;
        private readonly Theme _theme = new Theme();
        private readonly PanelInput _input = new PanelInput();
        private readonly Dictionary<string, bool> _listening = new Dictionary<string, bool>();
        private readonly List<NavRow> _nav = new List<NavRow>();

        private IReadOnlyList<string> _conflicts;
        private Rect _rect = new Rect(60f, 60f, Size.x, Size.y);
        private Vector2 _scroll;
        private bool _showCredits;
        private int _focus;
        private int _drawIndex;

        // Auto-scroll state. Rects can only be read during Repaint, and navigation happens in
        // Update, so the request is raised in one phase and satisfied in the other.
        private Rect _focusRect;
        private float _viewHeight;
        private bool _scrollRequested;

        public TweakWindow(ModuleRegistry registry) => _registry = registry;

        public bool Visible { get; set; }

        /// <summary>
        /// How to reopen this panel, shown in the title bar and footer.
        ///
        /// Worth stating explicitly: a user who closes a settings panel mid-game has no way to
        /// know it is reopenable unless told, and may assume changes are locked in for the
        /// session. Plugin owns the actual keybind, so it supplies the text.
        /// </summary>
        public string HotkeyLabel { get; set; } = "F8";

        private struct NavRow
        {
            public ITweakModule Module;
            public ISettingRow Row;
        }

        /// <summary>Called from Update so gamepad polling is frame-accurate, not per-GUI-event.</summary>
        public void HandleInput(float unscaledDelta)
        {
            if (!Visible) return;

            RebuildNav();
            if (_nav.Count == 0) return;

            _input.Sample(unscaledDelta);

            if (_input.Cancel)
            {
                Visible = false;
                return;
            }

            if (_input.Vertical != 0)
            {
                _focus = (_focus + _input.Vertical + _nav.Count) % _nav.Count;

                // Ask the next Repaint to bring the new row into view. Without this the cursor
                // walks off the bottom of the scroll area and you are editing a row you cannot
                // see — and a gamepad has no other way to scroll.
                _scrollRequested = true;
            }

            if (_input.Horizontal != 0) Adjust(_nav[_focus], _input.Horizontal);
            if (_input.Activate) Activate(_nav[_focus]);
        }

        private void RebuildNav()
        {
            _nav.Clear();
            foreach (var module in _registry.Modules)
            {
                if (module.Status.State == TweakState.Unavailable) continue;
                foreach (var row in module.Settings)
                    _nav.Add(new NavRow { Module = module, Row = row });
            }

            if (_focus >= _nav.Count) _focus = 0;
        }

        private void Adjust(NavRow nav, int direction)
        {
            if (nav.Row is BoolRow b)
            {
                b.Entry.Value = direction > 0;
                return;
            }

            if (nav.Row is IntRow i)
            {
                i.Entry.Value = Mathf.Clamp(i.Entry.Value + direction, i.Min, i.Max);
                return;
            }

            if (nav.Row is FloatRow f)
            {
                var step = (f.Max - f.Min) / FloatSliderSteps;
                f.Entry.Value = Mathf.Clamp(f.Entry.Value + direction * step, f.Min, f.Max);
            }
        }

        private void Activate(NavRow nav)
        {
            if (nav.Row is BoolRow b)
            {
                b.Entry.Value = !b.Entry.Value;
                return;
            }

            if (nav.Row is ButtonRow button)
            {
                button.Action?.Invoke();
                return;
            }

            if (nav.Row is KeyRow k)
            {
                var key = nav.Module.Id + ":" + k.Label;
                _listening[key] = !Listening(key);
            }
        }

        private bool Listening(string key) => _listening.TryGetValue(key, out var v) && v;

        public void Draw()
        {
            _theme.EnsureBuilt();
            DrawCountdownToast();

            if (!Visible) return;
            if (_conflicts == null) _conflicts = Conflicts.Detect();

            _rect = GUILayout.Window(WindowId, _rect, DrawBody,
                $"  SILKSONG TWEAKS   ·   {HotkeyLabel} or L3+R3 closes / reopens   ·   " +
                $"{_registry.ActiveCount}/{_registry.Modules.Count} active",
                _theme.Window, GUILayout.Width(Size.x), GUILayout.Height(Size.y));
        }

        /// <summary>
        /// Shown even with the panel closed: during a return countdown you need to know it is
        /// happening and how to stop it, without opening a menu mid-respawn.
        /// </summary>
        private void DrawCountdownToast()
        {
            ReturnToDeathModule ret = null;
            foreach (var m in _registry.Modules)
            {
                ret = m as ReturnToDeathModule;
                if (ret != null) break;
            }

            if (ret == null || ret.CountdownRemaining <= 0f) return;

            var text = $"Returning to where you died in {ret.CountdownRemaining:0.0}s" +
                       $"\nPress {ret.CancelKey} to stay here";

            var size = _theme.Toast.CalcSize(new GUIContent(text));
            var rect = new Rect((Screen.width - size.x) * 0.5f, Screen.height * 0.14f, size.x, size.y);
            GUI.Label(rect, text, _theme.Toast);
        }

        private void DrawBody(int id)
        {
            if (_conflicts != null && _conflicts.Count > 0) DrawConflictWarning();

            _scroll = GUILayout.BeginScrollView(_scroll);
            _drawIndex = 0;

            foreach (var module in _registry.Modules) DrawModule(module);

            GUILayout.Space(6f);
            // Three short aligned lines rather than a wrapped paragraph. The paragraph reflowed
            // into an unreadable block at this width and font size, and nobody reads help text
            // that looks like fine print.
            GUILayout.Label(
                $"Open / close      {HotkeyLabel}   or   L3 + R3\n" +
                "Move              D-pad / stick / arrows\n" +
                "Change            left / right\n" +
                "Toggle            A / Enter          Close      B / Esc",
                _theme.Footer);

            GUILayout.Space(6f);
            DrawCredits();
            GUILayout.EndScrollView();

            if (Event.current != null && Event.current.type == EventType.Repaint)
            {
                _viewHeight = GUILayoutUtility.GetLastRect().height;
            }

            // Outside the scroll view on purpose: help that scrolls away is help you cannot read
            // while you are changing the thing it describes.
            DrawHint();

            ApplyAutoScroll();

            GUI.DragWindow(new Rect(0f, 0f, Size.x, 22f));
        }

        /// <summary>
        /// The only place a row's tooltip is ever shown.
        ///
        /// Every row in this panel already built a GUIContent carrying a tooltip, and IMGUI's
        /// contract is that it parks the hovered control's tooltip on GUI.tooltip and draws
        /// NOTHING with it — so every one of those strings was invisible until this strip
        /// existed. Written help that no one can see is the same defect as no help at all, and
        /// harder to notice.
        ///
        /// Hover wins when the mouse is over a row, because that is what a mouse user just asked
        /// for. Otherwise it follows the keyboard/gamepad cursor — which is the only tooltip a
        /// gamepad can reach at all, since a pad cannot hover.
        ///
        /// FIXED HEIGHT, not sized to its text: GUI.tooltip is empty during Layout and populated
        /// during Repaint, so a strip that grew with its content would report two different sizes
        /// in the two passes, which is precisely what makes IMGUI throw layout mismatch errors.
        /// </summary>
        private void DrawHint()
        {
            var hovered = GUI.tooltip;
            string text;

            if (!string.IsNullOrEmpty(hovered))
            {
                text = hovered;
            }
            else if (_focus >= 0 && _focus < _nav.Count)
            {
                var focused = _nav[_focus];
                text = focused.Module.DisplayName + "   ·   " + focused.Row.Label +
                       "\n" + focused.Row.Tooltip;
            }
            else
            {
                text = string.Empty;
            }

            GUILayout.Label(text, _theme.Hint, GUILayout.Height(HintHeight));
        }

        private void DrawConflictWarning()
        {
            var previous = _theme.SectionDesc.normal.textColor;
            _theme.SectionDesc.normal.textColor = Theme.Bad;
            GUILayout.Label(
                "CONFLICT: these mods do the same job and will fight this one.\n  · " +
                string.Join("\n  · ", ToArray(_conflicts)) +
                "\nRemove them from BepInEx/plugins.", _theme.SectionDesc);
            _theme.SectionDesc.normal.textColor = previous;
            GUILayout.Space(6f);
        }

        private void DrawModule(ITweakModule module)
        {
            GUILayout.Label(module.DisplayName, _theme.SectionTitle);
            Widgets.StatusBadge(_theme, module.Status, module.LastFiredUtcTicks);

            if (module.Status.State == TweakState.Unavailable)
            {
                GUILayout.Label(module.Description, _theme.SectionDesc);
                GUILayout.Space(6f);
                return;
            }

            foreach (var row in module.Settings)
            {
                var selected = _drawIndex == _focus;
                _drawIndex++;
                DrawRow(module, row, selected);
            }

            GUILayout.Space(6f);
        }

        private void DrawRow(ITweakModule module, ISettingRow row, bool selected)
        {
            if (selected) GUILayout.BeginHorizontal(_theme.SelectedRow);

            if (row is BoolRow boolRow)
            {
                var v = boolRow.Entry.Value;
                Widgets.Toggle(_theme, boolRow.Label, boolRow.Tooltip, ref v);
                if (v != boolRow.Entry.Value) boolRow.Entry.Value = v;
            }
            else if (row is IntRow intRow)
            {
                var v = intRow.Entry.Value;
                var caption = intRow.Describe != null ? intRow.Describe(v) : null;
                Widgets.IntSlider(_theme, intRow.Label, intRow.Tooltip, ref v,
                    intRow.Min, intRow.Max, caption);
                if (v != intRow.Entry.Value) intRow.Entry.Value = v;
            }
            else if (row is FloatRow floatRow)
            {
                var v = floatRow.Entry.Value;
                Widgets.FloatSlider(_theme, floatRow.Label, floatRow.Tooltip, ref v,
                    new FloatRange(floatRow.Min, floatRow.Max, floatRow.Format));
                if (!Mathf.Approximately(v, floatRow.Entry.Value)) floatRow.Entry.Value = v;
            }
            else if (row is ButtonRow buttonRow)
            {
                if (Widgets.Button(_theme, buttonRow.Label, buttonRow.Tooltip, buttonRow.Caption))
                {
                    buttonRow.Action?.Invoke();
                }
            }
            else if (row is KeyRow keyRow)
            {
                var key = module.Id + ":" + keyRow.Label;
                var listening = Listening(key);
                var code = keyRow.Entry.Value;
                Widgets.KeyBinder(_theme, keyRow.Label, keyRow.Tooltip, ref code, ref listening);
                _listening[key] = listening;
                if (code != keyRow.Entry.Value) keyRow.Entry.Value = code;
            }

            if (!selected) return;

            GUILayout.EndHorizontal();

            // GetLastRect is only meaningful during Repaint, and returns content-space
            // coordinates inside a scroll view — which is exactly the space _scroll lives in.
            if (Event.current != null && Event.current.type == EventType.Repaint)
            {
                _focusRect = GUILayoutUtility.GetLastRect();
            }
        }

        /// <summary>
        /// Scrolls just far enough to reveal the focused row, with a margin so it never sits flush
        /// against the edge. Only runs after a navigation keypress, so it never fights the mouse
        /// wheel or a drag.
        /// </summary>
        private void ApplyAutoScroll()
        {
            if (!_scrollRequested) return;
            if (_viewHeight <= 0f || _focusRect.height <= 0f) return;

            _scrollRequested = false;

            // Roughly two rows. Scrolling only once the focused row touches the edge means you are
            // always reading the very last visible line with no idea what is coming; keeping a
            // couple of rows of lead makes the list feel like it is moving with you.
            const float Margin = 68f;

            if (_focusRect.yMax + Margin > _scroll.y + _viewHeight)
            {
                _scroll.y = _focusRect.yMax + Margin - _viewHeight;
                return;
            }

            if (_focusRect.yMin - Margin < _scroll.y)
            {
                _scroll.y = Mathf.Max(0f, _focusRect.yMin - Margin);
            }
        }

        private void DrawCredits()
        {
            _showCredits = GUILayout.Toggle(_showCredits, _showCredits ? "Credits" : "Credits ...");
            if (!_showCredits) return;

            GUILayout.Label(
                "Silksong Tweaks is an independent implementation, built against the game's own " +
                "API. It replaces three mods whose ideas it owes a debt to — with thanks to:\n" +
                "  - Xiaohai (XiaohaiMod) - ReBack, for returning to the death location\n" +
                "  - BlueRaja - rosaries never permanently lost, for cocoon merging\n" +
                "  - Ericky1694 - CustomDifficulty, for health and damage tuning\n" +
                "\nMIT licensed. Built on BepInEx and HarmonyX.",
                _theme.Credits);
        }

        private static string[] ToArray(IReadOnlyList<string> items)
        {
            var result = new string[items.Count];
            for (var i = 0; i < items.Count; i++) result[i] = items[i];
            return result;
        }
    }
}
