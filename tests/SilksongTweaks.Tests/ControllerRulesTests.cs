using SilksongTweaks.Rules;
using Xunit;

namespace SilksongTweaks.Tests;

/// <summary>
/// The joystick-mode rules, which decide what ONE INSTANCE of the game is allowed to hear.
///
/// The trap these guard is the one documented on <see cref="ControllerRules"/>: InControl treats
/// an EMPTY IncludeDevices list as "every pad", so anything that ends up clearing the list fails
/// OPEN. Asking for a pad that is not plugged in is one route to exactly that, which is why
/// keyboard-only is a distinct mode rather than just another index nobody occupies.
/// </summary>
public class ControllerRulesTests
{
    [Fact]
    public void Nothing_set_anywhere_means_every_pad() =>
        Assert.Equal(
            ControllerRules.AllDevices,
            ControllerRules.Resolve(null!, ControllerRules.AllDevices));

    [Theory]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData(" 2 ", 2)]
    [InlineData("0", 0)]
    [InlineData("-1", -1)]
    public void The_environment_variable_beats_the_config_file(string environmentValue, int expected)
    {
        // This is what makes two instances possible out of ONE install folder: they share a
        // config file and can only disagree through their environment.
        Assert.Equal(expected, ControllerRules.Resolve(environmentValue, 3));
    }

    [Theory]
    [InlineData("keyboard")]
    [InlineData("KEYBOARD")]
    [InlineData("Keyboard")]
    [InlineData("none")]
    [InlineData("-1")]
    public void Keyboard_only_can_be_spelled_as_a_word_or_as_minus_one(string environmentValue)
    {
        var resolved = ControllerRules.Resolve(environmentValue, ControllerRules.AllDevices);

        Assert.Equal(ControllerRules.KeyboardOnly, resolved);
        Assert.True(ControllerRules.IsKeyboardOnly(resolved));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1x")]
    [InlineData("5")]
    [InlineData("11")]
    [InlineData("-2")]
    public void An_environment_value_we_do_not_understand_is_ignored_not_clamped(string environmentValue)
    {
        // Clamping 11 to 4 would lock this instance to a pad that is almost certainly not
        // plugged in. The runtime then finds no device there and falls back to EVERY pad — so a
        // typo in a launcher script would silently produce the exact behaviour this module
        // exists to prevent. An unrecognised value falls back to the config file instead, and
        // ControllerLockModule says so in the log.
        Assert.Equal(2, ControllerRules.Resolve(environmentValue, 2));
    }

    [Fact]
    public void Null_is_treated_as_not_set() =>
        Assert.Equal(2, ControllerRules.Resolve(null!, 2));

    [Theory]
    [InlineData(-5, ControllerRules.KeyboardOnly)]
    [InlineData(99, ControllerRules.MaxIndex)]
    public void A_config_value_outside_the_range_is_clamped(int configured, int expected)
    {
        // Clamped rather than ignored, unlike the environment variable, because there is nothing
        // left to fall back TO — and BepInEx's AcceptableValueRange means the file cannot hold
        // one of these anyway. This is the belt to that braces.
        Assert.Equal(expected, ControllerRules.Resolve(null!, configured));
    }

    [Fact]
    public void Out_of_range_is_not_a_way_to_ask_for_silence()
    {
        // The whole reason keyboard-only is its own mode. "Lock to pad 4 when there is no pad 4"
        // reads like a way to hear nothing and is the opposite: DeviceAt finds nothing,
        // IncludeDevices is left empty, and InControl's FindActiveDevice returns
        // InputManager.ActiveDevice — every pad. Read out of the IL of build 1.0.30000, not
        // inferred from the API shape.
        var resolved = ControllerRules.Resolve("4", ControllerRules.AllDevices);

        Assert.Equal(4, resolved);
        Assert.False(ControllerRules.IsKeyboardOnly(resolved));
    }

    [Theory]
    [InlineData(ControllerRules.KeyboardOnly, "keyboard only")]
    [InlineData(ControllerRules.AllDevices, "all pads")]
    [InlineData(1, "pad 1")]
    [InlineData(2, "pad 2")]
    public void Each_mode_says_what_it_is(int index, string expected) =>
        Assert.Equal(expected, ControllerRules.Describe(index));

    [Fact]
    public void The_two_co_op_windows_resolve_to_different_modes()
    {
        // The launcher's contract as a single assertion: same config file, different
        // environment, different mode. If these ever agreed, both Hornets would answer to the
        // same input and local co-op would be one player with two windows.
        const int sharedConfigFile = ControllerRules.AllDevices;

        var windowA = ControllerRules.Resolve("keyboard", sharedConfigFile);
        var windowB = ControllerRules.Resolve("1", sharedConfigFile);

        Assert.NotEqual(windowA, windowB);
        Assert.Equal(ControllerRules.KeyboardOnly, windowA);
        Assert.Equal(1, windowB);
    }
}
