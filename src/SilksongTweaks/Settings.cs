using System;
using BepInEx.Configuration;
using UnityEngine;

namespace SilksongTweaks
{
    /// <summary>A single row the UI can render without knowing which module owns it.</summary>
    public interface ISettingRow
    {
        string Label { get; }
        string Tooltip { get; }
    }

    public sealed class BoolRow : ISettingRow
    {
        public BoolRow(string label, string tooltip, ConfigEntry<bool> entry)
        {
            Label = label;
            Tooltip = tooltip;
            Entry = entry;
        }

        public string Label { get; }
        public string Tooltip { get; }
        public ConfigEntry<bool> Entry { get; }
    }

    public sealed class IntRow : ISettingRow
    {
        public IntRow(string label, string tooltip, ConfigEntry<int> entry, int min, int max,
            Func<int, string> describe = null)
        {
            Label = label;
            Tooltip = tooltip;
            Entry = entry;
            Min = min;
            Max = max;
            Describe = describe;
        }

        public string Label { get; }
        public string Tooltip { get; }
        public ConfigEntry<int> Entry { get; }
        public int Min { get; }
        public int Max { get; }

        /// <summary>
        /// Optional wording for the value readout. A bare number is right for "how many masks",
        /// but a range where -1 and 0 mean two different KINDS of thing reads as a typo without
        /// it — the slider is where the setting gets discovered, so it has to say what it means.
        /// </summary>
        public Func<int, string> Describe { get; }
    }

    public sealed class FloatRow : ISettingRow
    {
        public FloatRow(string label, string tooltip, ConfigEntry<float> entry, float min, float max, string format)
        {
            Label = label;
            Tooltip = tooltip;
            Entry = entry;
            Min = min;
            Max = max;
            Format = format;
        }

        public string Label { get; }
        public string Tooltip { get; }
        public ConfigEntry<float> Entry { get; }
        public float Min { get; }
        public float Max { get; }

        /// <summary>Numeric format string used for the value readout, e.g. "0.00x".</summary>
        public string Format { get; }
    }

    /// <summary>
    /// A row that performs an action instead of holding a value — "give me 1000 rosaries now".
    /// Kept distinct from the value rows so the UI can render and activate it differently, and so
    /// nothing about it is ever written to the config file.
    /// </summary>
    public sealed class ButtonRow : ISettingRow
    {
        public ButtonRow(string label, string tooltip, string caption, Action action)
        {
            Label = label;
            Tooltip = tooltip;
            Caption = caption;
            Action = action;
        }

        public string Label { get; }
        public string Tooltip { get; }

        /// <summary>Text on the button itself.</summary>
        public string Caption { get; }

        public Action Action { get; }
    }

    public sealed class KeyRow : ISettingRow
    {
        public KeyRow(string label, string tooltip, ConfigEntry<KeyCode> entry)
        {
            Label = label;
            Tooltip = tooltip;
            Entry = entry;
        }

        public string Label { get; }
        public string Tooltip { get; }
        public ConfigEntry<KeyCode> Entry { get; }
    }
}
