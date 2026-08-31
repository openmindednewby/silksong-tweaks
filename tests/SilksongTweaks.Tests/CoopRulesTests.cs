using SilksongTweaks.Rules;
using Xunit;

namespace SilksongTweaks.Tests;

/// <summary>
/// The same-screen co-op leash, which decides how far player 2 may stray from player 1.
///
/// What these guard is the reason the leash exists at all: Silksong's gameplay camera never
/// changes its zoom, so the view is a fixed size in world units and player 2 walking past its
/// edge simply vanishes. Every number below is therefore DERIVED from the camera rather than
/// configured as a distance — a hardcoded "3 metres" would be correct on one aspect ratio and
/// wrong on every other, and nothing in the game would report that it had gone wrong.
/// </summary>
public class CoopRulesTests
{
    private const float Tolerance = 0.0001f;

    [Fact]
    public void Half_width_comes_from_the_aspect_ratio_not_a_constant()
    {
        // orthographicSize is the half-HEIGHT. An ultrawide monitor sees more world, so it earns
        // a longer leash without anyone changing a setting.
        Assert.Equal(8f * (16f / 9f), CoopRules.VisibleHalfWidth(8f, 16f / 9f), Tolerance);
        Assert.Equal(8f * (21f / 9f), CoopRules.VisibleHalfWidth(8f, 21f / 9f), Tolerance);
    }

    [Theory]
    [InlineData(0f, 1.7f)]
    [InlineData(8f, 0f)]
    [InlineData(-1f, 1.7f)]
    public void An_unreadable_camera_yields_no_width_rather_than_a_guess(float size, float aspect)
    {
        // Returning 0 hands the decision to LeashLimit, which has a floor. Inventing a plausible
        // width here would silently produce a leash tuned to a screen nobody is using.
        Assert.Equal(0f, CoopRules.VisibleHalfWidth(size, aspect), Tolerance);
    }

    [Fact]
    public void The_margin_pulls_player_2_in_from_the_edge()
    {
        Assert.Equal(8f, CoopRules.LeashLimit(10f, 0.2f), Tolerance);
        Assert.Equal(10f, CoopRules.LeashLimit(10f, 0f), Tolerance);
    }

    [Theory]
    [InlineData(-5f)]
    [InlineData(1f)]
    [InlineData(0.9f)]
    public void An_out_of_range_margin_is_clamped_not_obeyed(float margin)
    {
        // A margin of 1.0 would mean "player 2 must stand exactly on player 1", which reads as a
        // spawn bug rather than as a boundary. The clamp is what keeps a bad config legible.
        var limit = CoopRules.LeashLimit(10f, margin);
        Assert.InRange(limit, 10f * (1f - CoopRules.MaxMargin), 10f);
    }

    [Fact]
    public void The_leash_never_collapses_to_nothing()
    {
        // A tiny camera, or a margin at its maximum, must still leave player 2 somewhere to
        // stand. Zero would pin the two Hornets on the same pixel.
        Assert.Equal(CoopRules.MinLeashLimit, CoopRules.LeashLimit(0f, CoopRules.DefaultMargin), Tolerance);
        Assert.Equal(CoopRules.MinLeashLimit, CoopRules.LeashLimit(0.5f, CoopRules.MaxMargin), Tolerance);
    }

    [Theory]
    [InlineData(3f, 5f, 3f)]
    [InlineData(7f, 5f, 5f)]
    [InlineData(-7f, 5f, -5f)]
    [InlineData(-5f, 5f, -5f)]
    public void Player_2_is_clamped_symmetrically_about_player_1(float offset, float limit, float expected) =>
        Assert.Equal(expected, CoopRules.ClampOffset(offset, limit), Tolerance);

    [Fact]
    public void A_zero_limit_snaps_to_player_1_rather_than_leaving_them_free()
    {
        // Fail CLOSED. If the limit is somehow zero, the honest outcome is "player 2 is stuck on
        // player 1" — visibly wrong — not "player 2 may go anywhere", which looks like the leash
        // is off and would send anyone hunting the wrong setting.
        Assert.Equal(0f, CoopRules.ClampOffset(99f, 0f), Tolerance);
    }

    [Theory]
    [InlineData(4.9f, 5f, false)]
    [InlineData(5f, 5f, false)]
    [InlineData(5.1f, 5f, true)]
    [InlineData(-5.1f, 5f, true)]
    public void Outside_is_true_only_when_the_clamp_would_actually_move_them(
        float offset, float limit, bool expected)
    {
        // The runtime skips the whole position write when this is false, so "exactly on the
        // limit" counting as outside would mean writing the transform every frame forever.
        Assert.Equal(expected, CoopRules.IsOutside(offset, limit));
    }

    [Fact]
    public void Player_2_spawns_beside_player_1_not_inside_them()
    {
        // Two Hornets at the same point look like one Hornet, and the first question a co-op
        // spawn has to answer is "did it work".
        Assert.True(CoopRules.SpawnOffsetX > 0f);
        Assert.True(CoopRules.SpawnOffsetX < CoopRules.MinLeashLimit * 2f);
    }

    // ---------------------------------------------------------------- player 2's own input
    //
    // The leash decides where player 2 may stand. These decide who is DRIVING them, which is the
    // half that made both Hornets move on one keypress: a clone copies fields, so player 2
    // inherited player 1's input handler.

    [Fact]
    public void Only_device_bindings_follow_player_2()
    {
        // The subtle one, and the reason this is a rule rather than an assumption. Restricting an
        // action set to one pad separates two GAMEPADS, because InControl resolves a device per
        // set and hands it to each binding. It does NOT separate a gamepad from the keyboard: a
        // key binding ignores the device it is handed and reads the keyboard directly. So player
        // 2 keeps only what can actually be pointed at a device.
        Assert.True(CoopRules.BelongsToPlayer2(CoopBindingKind.Device));
        Assert.False(CoopRules.BelongsToPlayer2(CoopBindingKind.Keyboard));
        Assert.False(CoopRules.BelongsToPlayer2(CoopBindingKind.Mouse));
    }

    [Fact]
    public void An_unrecognised_binding_source_is_treated_as_shared()
    {
        // Fail CLOSED. A source we cannot account for is exactly the one that might turn out to
        // read something global, and the cost of being wrong is asymmetric: wrongly stripping a
        // binding loses player 2 one control, wrongly keeping one restores the original defect.
        Assert.False(CoopRules.BelongsToPlayer2(CoopBindingKind.Unknown));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 2, 1)]
    [InlineData(2, 2, 2)]
    public void Player_2_gets_the_pad_they_asked_for_when_it_is_attached(
        int configured, int attached, int expected) =>
        Assert.Equal(expected, CoopRules.ResolvePlayer2Pad(configured, attached));

    [Theory]
    [InlineData(2, 1)]
    [InlineData(1, 0)]
    [InlineData(4, 2)]
    public void A_pad_that_is_not_plugged_in_leaves_player_2_with_nothing(
        int configured, int attached)
    {
        // The OPPOSITE fallback to ControllerRules, on purpose. There, a missing pad falls back
        // to every pad, because deadening the controls mid-fight reads as the game freezing.
        // Here that fallback would hand player 2 the SHARED input, which is the exact defect this
        // feature exists to remove -- and it would look like success. A player 2 who cannot move
        // is explicable; a player 2 who mirrors player 1 is the bug wearing the fix's clothes.
        Assert.Equal(CoopRules.NoPad, CoopRules.ResolvePlayer2Pad(configured, attached));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void There_is_no_keyboard_option_for_player_2(int configured)
    {
        // -1 means "keyboard only" in ControllerRules, and 0 means "every device". Neither is
        // expressible for player 2 in ONE window: both Hornets would read the same keys. Anything
        // below the first pad is therefore no pad, not a mode.
        Assert.Equal(CoopRules.NoPad, CoopRules.ResolvePlayer2Pad(configured, 4));
    }

    [Theory]
    [InlineData("Left")]
    [InlineData("Right")]
    [InlineData("Up")]
    [InlineData("Down")]
    [InlineData("Dash")]
    [InlineData("Jump")]
    [InlineData("Attack")]
    public void Movement_and_dash_are_what_player_2_cannot_be_without(string action)
    {
        // These names are ALSO checked against the shipped assembly, by HookTargetTests, because
        // this test alone would pass on a typo -- it would simply be asserting that a string that
        // exists in the list exists in the list. What it adds is the INTENT: these seven, and not
        // whatever the list happens to contain after someone edits it.
        Assert.True(CoopRules.IsEssentialAction(action));
    }

    [Theory]
    [InlineData("QuickMap")]
    [InlineData("OpenInventory")]
    [InlineData("Pause")]
    [InlineData("Taunt")]
    public void Losing_a_menu_action_does_not_make_player_2_unplayable(string action)
    {
        // Real HeroActions names, deliberately. Player 2 has no menus of their own -- player 1
        // keeps the pause screen and the save -- so a player 2 who cannot open the inventory is
        // working as designed, and must NOT produce the warning that means "player 2 is broken".
        Assert.False(CoopRules.IsEssentialAction(action));
    }

    [Theory]
    [InlineData("")]
    [InlineData("dash")]
    [InlineData("Dashh")]
    public void An_action_this_rule_does_not_recognise_is_not_essential(string action)
    {
        // Case and near-misses on purpose: InControl action names are exact, so "dash" must read
        // as "not one of ours" rather than quietly matching. Empty is here because
        // PlayerAction.Name is a settable string, so an unnamed action is expressible.
        Assert.False(CoopRules.IsEssentialAction(action));
    }

    [Fact]
    public void An_unnamed_action_is_not_essential()
    {
        // Its own fact rather than an InlineData(null), which xUnit rejects on a non-nullable
        // parameter. The case still has to be covered: PlayerAction.Name has a public setter and
        // nothing in InControl guarantees it was ever assigned.
        Assert.False(CoopRules.IsEssentialAction(null!));
    }

    [Fact]
    public void The_default_pad_is_the_first_one_a_player_would_plug_in()
    {
        // InputManager.Devices is attach-ordered, so index 1 is the pad that connected first --
        // the same order the person on the sofa is thinking in.
        Assert.Equal(1, CoopRules.Player2PadDefault);
        Assert.Equal(CoopRules.Player2PadDefault,
            CoopRules.ResolvePlayer2Pad(CoopRules.Player2PadDefault, 1));
    }

    [Fact]
    public void A_default_16_by_9_screen_gives_a_usable_box()
    {
        // The end-to-end sum the runtime actually performs, at Silksong's own camera size.
        var halfWidth = CoopRules.VisibleHalfWidth(8f, 16f / 9f);
        var limitX = CoopRules.LeashLimit(halfWidth, CoopRules.DefaultMargin);
        var limitY = CoopRules.LeashLimit(8f, CoopRules.DefaultMargin);

        Assert.True(limitX > limitY, "a 16:9 screen is wider than it is tall");
        Assert.True(limitX > CoopRules.SpawnOffsetX, "player 2 must spawn inside their own leash");
    }

    [Fact]
    public void A_door_between_two_rooms_does_not_delete_player_2()
    {
        // The failure this rule exists to prevent, expressed as the sequence that causes it: a
        // room transition reports non-gameplay for a few frames in the MIDDLE of a scene load.
        // Removing on the first such frame would delete player 2 every time the pair walked
        // through a door, which is a louder fault than the leak it was meant to fix.
        var held = 0f;

        held = CoopRules.AccumulateNonGameplay(held, true, 0.1f);
        held = CoopRules.AccumulateNonGameplay(held, true, 0.1f);
        Assert.False(CoopRules.ShouldRemovePlayer2(held));

        // Gameplay returns, and the timer must go back to zero rather than merely pause -- two
        // separate doors must not add up to a quit.
        held = CoopRules.AccumulateNonGameplay(held, false, 0.1f);
        Assert.Equal(0f, held);
    }

    [Fact]
    public void A_quit_to_the_menu_does_remove_player_2()
    {
        // Non-gameplay that never ends is the state the watchdog exists for: the clone is
        // DontDestroyOnLoad, so left alone it simulates in the main menu and player 1 never gets
        // their controller back.
        var held = 0f;

        for (var frame = 0; frame < 100; frame++)
            held = CoopRules.AccumulateNonGameplay(held, true, 0.05f);

        Assert.True(CoopRules.ShouldRemovePlayer2(held));
    }

    [Fact]
    public void The_grace_period_is_longer_than_a_frame_and_shorter_than_patience()
    {
        // Bounds rather than a value, because the exact number is a judgement call and pinning it
        // would make this test a copy of the constant instead of a check on it.
        Assert.True(CoopRules.NonGameplayGraceSeconds > 0.1f, "must survive a scene load");
        Assert.True(CoopRules.NonGameplayGraceSeconds <= 3f, "must not simulate in the menu");
    }

    [Fact]
    public void A_stalled_clock_cannot_accumulate_grace()
    {
        // Time.unscaledDeltaTime is 0 on the frame a scene finishes loading. A timer that grew on
        // a zero delta would be counting FRAMES while claiming to count seconds.
        Assert.Equal(0.5f, CoopRules.AccumulateNonGameplay(0.5f, true, 0f));
        Assert.Equal(0.5f, CoopRules.AccumulateNonGameplay(0.5f, true, -1f));
    }

    [Fact]
    public void A_player_2_who_already_has_every_pad_button_is_not_waited_for()
    {
        // The exit condition, and the common case once the pad has been used: nothing dead means
        // nothing to adopt, so the loop must not run at all rather than run and find nothing.
        Assert.False(CoopRules.ShouldKeepAdoptingPadButtons(0f, 0));
    }

    [Fact]
    public void A_pad_that_has_not_been_touched_yet_is_worth_waiting_for()
    {
        // The whole reason this exists. At spawn, player 1 has no pad buttons either -- the game
        // binds them only once a controller goes active -- so the first look finds nothing to
        // copy and the fix arrives one button press later.
        Assert.True(CoopRules.ShouldKeepAdoptingPadButtons(0f, 3));
        Assert.True(CoopRules.ShouldKeepAdoptingPadButtons(29f, 1));
    }

    [Fact]
    public void Waiting_stops_rather_than_polling_for_the_rest_of_the_session()
    {
        // Bounded on purpose. Past the window the remaining explanation is that player 1 has no
        // controller binding for that action either, which no amount of waiting fixes -- and an
        // endless poll would report that as "still waiting" forever.
        Assert.False(CoopRules.ShouldKeepAdoptingPadButtons(
            CoopRules.PadAdoptionWatchSeconds, 3));
        Assert.False(CoopRules.ShouldKeepAdoptingPadButtons(
            CoopRules.PadAdoptionWatchSeconds + 1f, 3));
    }

    [Fact]
    public void The_wait_outlasts_a_player_reaching_for_the_controller()
    {
        // A window shorter than the reach is a fix that only works for someone already holding
        // the pad, which is not who this fails for.
        Assert.True(CoopRules.PadAdoptionWatchSeconds >= 10f);
        Assert.True(CoopRules.PadAdoptionPollSeconds > 0f);
        Assert.True(CoopRules.PadAdoptionPollSeconds < CoopRules.PadAdoptionWatchSeconds);
    }

    [Fact]
    public void A_door_between_two_rooms_does_not_stop_player_2_simulating()
    {
        // The one that matters. Every doorway reports non-gameplay for a few frames while the
        // managers stay alive, and the grace period exists precisely so those frames are ignored.
        // Gating the hero on the scene alone would disable and re-enable player 2 at every door,
        // trading a log line that only appears on quit for a stutter in normal play.
        Assert.False(CoopRules.ShouldStopSimulating(nonGameplay: true, managersGone: false));
    }

    [Fact]
    public void A_torn_down_scene_stops_player_2_simulating_at_once()
    {
        // No grace here, deliberately. HeroController.FixedUpdate reaches GetMaxFallVelocity,
        // which reaches ToolItemManager.IsToolEquipped, which dereferences its singleton without
        // checking it -- so every frame of grace is another thrown NullReferenceException.
        Assert.True(CoopRules.ShouldStopSimulating(nonGameplay: true, managersGone: true));
    }

    [Fact]
    public void Live_gameplay_never_stops_player_2_simulating()
    {
        // Both halves of the guard are load-bearing: a manager that has not been cached yet must
        // never be able to freeze a player 2 who is mid-room.
        Assert.False(CoopRules.ShouldStopSimulating(nonGameplay: false, managersGone: false));
        Assert.False(CoopRules.ShouldStopSimulating(nonGameplay: false, managersGone: true));
    }

    [Fact]
    public void A_gate_the_game_shut_behind_player_2_is_re_opened()
    {
        // The bug. Nine paths reach IgnoreInput; all three re-openers run on
        // HeroController.instance, which player 2 is not. Measured: the gate verified open one
        // frame after spawn, and read shut 0.3s later with the pad still delivering input.
        Assert.True(CoopRules.ShouldReopenInputGate(
            player1Accepting: true, player2Accepting: false));
    }

    [Fact]
    public void Player_2_goes_quiet_with_player_1_during_a_cutscene()
    {
        // Why this mirrors instead of forcing. When the game takes input away from player 1 for a
        // cutscene, a pause or a room transition, player 2 must lose it too -- a gate forced open
        // unconditionally is a second Hornet running around during a cutscene.
        Assert.False(CoopRules.ShouldReopenInputGate(
            player1Accepting: false, player2Accepting: false));
    }

    [Fact]
    public void An_already_open_gate_is_left_alone()
    {
        // The common case, every frame. Re-invoking AcceptInput on a hero that already accepts
        // input buys nothing and costs a reflection call per frame.
        Assert.False(CoopRules.ShouldReopenInputGate(
            player1Accepting: true, player2Accepting: true));
        Assert.False(CoopRules.ShouldReopenInputGate(
            player1Accepting: false, player2Accepting: true));
    }

    [Fact]
    public void The_two_heroes_are_told_again_to_ignore_each_other()
    {
        // The whole point of the rule. Physics2D.IgnoreCollision is per collider PAIR and is
        // forgotten when either collider is disabled and re-enabled, which Hornet does on every
        // dash and hazard respawn -- so setting it once at spawn is correct for a few seconds and
        // silently gone afterwards.
        Assert.True(CoopRules.ShouldRefreshCollisionIgnores(
            CoopRules.CollisionRefreshSeconds));
        Assert.True(CoopRules.ShouldRefreshCollisionIgnores(
            CoopRules.CollisionRefreshSeconds * 2f));
    }

    [Fact]
    public void The_exemption_is_not_re_applied_every_single_frame()
    {
        // Two GetComponentsInChildren walks and a nested loop, sixty times a second, to re-assert
        // something that changes a handful of times a minute.
        Assert.False(CoopRules.ShouldRefreshCollisionIgnores(0f));
        Assert.False(CoopRules.ShouldRefreshCollisionIgnores(
            CoopRules.CollisionRefreshSeconds / 2f));
    }

    [Fact]
    public void The_refresh_is_faster_than_a_player_can_wedge_themselves()
    {
        // A cadence measured in seconds would leave a window in which the two Hornets shove each
        // other, which is the bug this exists to close.
        Assert.True(CoopRules.CollisionRefreshSeconds > 0f);
        Assert.True(CoopRules.CollisionRefreshSeconds <= 1f);
    }

    [Theory]
    [InlineData(0f, 5f)]
    [InlineData(5f, 5f)]
    [InlineData(-5f, -5f)]
    [InlineData(9.9f, 5f)]
    public void Inside_the_leash_the_velocity_is_never_touched(float offset, float velocity)
    {
        // The clamp exists for the boundary. A rule that trimmed velocity anywhere else would
        // be a movement nerf wearing a leash's clothes.
        Assert.Equal(velocity, CoopRules.ClampVelocity(offset, velocity, 10f), Tolerance);
    }

    [Theory]
    [InlineData(10.5f, 7f)]
    [InlineData(-10.5f, -7f)]
    public void Pushing_further_out_at_the_wall_is_cancelled(float offset, float velocity)
    {
        // Position was already being pinned every frame. Leaving the velocity alone meant the
        // dash kept pushing while the clamp kept yanking back -- the hero fighting itself, which
        // is what read as "player 2 sticks" rather than "player 2 stops".
        Assert.Equal(0f, CoopRules.ClampVelocity(offset, velocity, 10f), Tolerance);
    }

    [Theory]
    [InlineData(10.5f, -7f)]
    [InlineData(-10.5f, 7f)]
    public void Travelling_back_towards_player_1_is_never_cancelled(float offset, float velocity)
    {
        // The failure mode this guards: zeroing the whole axis at the wall would also kill the
        // dash that gets player 2 UNSTUCK, so the boundary would become a trap instead of a wall.
        Assert.Equal(velocity, CoopRules.ClampVelocity(offset, velocity, 10f), Tolerance);
    }

    [Fact]
    public void A_degenerate_limit_leaves_the_velocity_alone()
    {
        // IsOutside already refuses to fire on a non-positive limit, so the two must agree:
        // a limit that never clamps a position must never clamp a velocity either.
        Assert.Equal(7f, CoopRules.ClampVelocity(99f, 7f, 0f), Tolerance);
        Assert.Equal(7f, CoopRules.ClampVelocity(99f, 7f, -1f), Tolerance);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(5f)]
    [InlineData(-5f)]
    [InlineData(10f)]
    public void The_velocity_clamp_only_acts_where_the_position_clamp_acts(float offset)
    {
        // These two are applied on the same frame from the same offset. If they ever disagreed
        // about where the wall is, player 2 would lose speed at a boundary that did not move
        // them -- a silent drag with no visible cause.
        if (CoopRules.IsOutside(offset, 10f)) return;

        Assert.Equal(4f, CoopRules.ClampVelocity(offset, 4f, 10f), Tolerance);
        Assert.Equal(-4f, CoopRules.ClampVelocity(offset, -4f, 10f), Tolerance);
    }
}
