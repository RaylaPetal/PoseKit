#if DEBUG
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;

namespace PoseKit.Windows;

/// <summary>
/// "Body tests" in the settings window, Debug builds only (body-rework-spikes task 3.1): each piece of the bone stage and
/// stand-in tests tried on its own, without the others running; then what the body reading sees, a DPS forced on
/// this screen and each body reaction alone.
/// </summary>
public static unsafe class BodyTestsPanel
{
    public static void Draw(Plugin plugin)
    {
        var stage = plugin.BoneStage;
        var bend = plugin.BoneTest;
        var standIn = plugin.StandInTest;

        PoseKitUi.SectionHeader("Debug: body tests");

        // The stage alone: hooked with no writer, so the call counts and thread can be read with nothing changed.
        ImGui.TextUnformatted($"Render call: {stage.SignatureStatus}");
        var running = stage.Running;
        using (ImRaii.Disabled(!stage.Available || stage.Failed))
            if (ImGui.Checkbox("Bone stage hooked (writes nothing by itself)##PoseKitBodyStage", ref running))
            {
                if (running) stage.Start();
                else
                {
                    bend.Stop();
                    standIn.Remove("stage unhooked");
                    plugin.Companions.RemoveAll("stage unhooked");
                    stage.Stop();
                }
            }
        var log = stage.LogStats;
        if (ImGui.Checkbox("Log counts every 5 s##PoseKitBodyLog", ref log)) stage.LogStats = log;
        if (stage.Running)
        {
            ImGui.TextUnformatted($"Calls per frame {stage.CallsPerFrame:F2}, with writes {stage.WritesPerFrame:F2}");
            ImGui.TextUnformatted($"Thread: {stage.Threads}");
            ImGui.TextUnformatted($"Steady {stage.Steady}, zone changes {stage.ZoneChanges}, " +
                                  $"Slappy & Grabby {(stage.SteppingAside ? "on: stepping aside" : "off")}");
        }
        if (stage.Failed) ImGui.TextColored(new System.Numerics.Vector4(1, 0.4f, 0.4f, 1), $"Failed: {stage.Failure}");

        ImGui.Spacing();
        ImGui.TextUnformatted("Bend test (target, or yourself)");
        using (ImRaii.Disabled(bend.Active))
        {
            if (ImGui.Button("Grow upper body##PoseKitBodySpine")) bend.Command(BoneTest.Mode.Spine);
            ImGui.SameLine();
            if (ImGui.Button("Bend penis 10°##PoseKitBodyBend")) bend.Command(BoneTest.Mode.Bend);
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(!bend.Active))
            if (ImGui.Button("Stop##PoseKitBodyBendStop")) bend.Command(null);
        if (bend.Active)
            ImGui.TextUnformatted($"{bend.Who}: {bend.LastResult}; frozen starts {bend.FrozenStarts}");

        ImGui.Spacing();
        ImGui.TextUnformatted("Model writer (no game objects)");
        if (ImGui.Button("Write and read back##PoseKitBodyModels"))
            standIn.WriteModels();
        if (standIn.ModelsWritten.Length > 0) PoseKitUi.TextWrappedDisabled(standIn.ModelsWritten);

        ImGui.Spacing();
        ImGui.TextUnformatted("Stand-in");
        using (ImRaii.Disabled(standIn.Exists))
            if (ImGui.Button("Create##PoseKitBodyStandIn")) standIn.Create();
        ImGui.SameLine();
        using (ImRaii.Disabled(!standIn.Exists))
            if (ImGui.Button("Remove##PoseKitBodyStandInRemove")) standIn.Remove("removed from the panel");
        ImGui.SameLine();
        var all = standIn.Showing == StandInTest.Show.All;
        if (ImGui.Checkbox("Show every blob##PoseKitBodyAll", ref all))
            standIn.Showing = all ? StandInTest.Show.All : StandInTest.Show.Ring;
        ImGui.TextUnformatted($"Status: {standIn.Status}");
        if (standIn.LoadedFiles.Length > 0) PoseKitUi.TextWrappedDisabled($"Drawn with: {standIn.LoadedFiles}");

        TestPartnerPanel.Draw(plugin);
        DrawBodyReading(plugin);
        DrawForcedDps(plugin);
        BodyOralTests.Draw(plugin);
        PenisSoftTests.Draw(plugin);
        DrawReactionTests(plugin);
        DrawClimaxTests(plugin);
        BodySoundsTests.Draw(plugin);
    }

    private static bool showSpots;

    /// Genitals and the reading's note for this player and the target; the spots as markers on screen.
    private static void DrawBodyReading(Plugin plugin)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Body reading");
        foreach (var (label, who) in People())
        {
            if (who == null) continue;
            var registry = plugin.BodyRegistry;
            var mode = registry.ReadModeOf(who.Address);
            var shown = registry.PenisModeOf(who.Address);
            ImGui.TextUnformatted($"{label}: {(who.Name.TextValue is { Length: > 0 } name ? name : "a companion")}: read {mode}{(shown != mode ? $", partner sent {shown}" : "")}, " +
                                  $"race {BodyRegistry.DrawnRace((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)who.Address)}");
            PoseKitUi.TextWrappedDisabled(registry.NoteOf(who.Address));
            var hands = plugin.HandSkin;
            ImGui.TextDisabled($"Hand skin: left {hands.Count(who.Address, 0)} points, palm {hands.PalmDepth(who.Address, 0) * 1000:0.0} mm; " +
                               $"right {hands.Count(who.Address, 1)} points, palm {hands.PalmDepth(who.Address, 1) * 1000:0.0} mm");
        }
        ImGui.Checkbox("Show spots on screen (self and target)##PoseKitBodySpots", ref showSpots);
    }

    private static (string, IPlayerCharacter?)[] People()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        var target = me == null ? null : TestPartnerPanel.Target(me);
        return [("Self", me), ("Target", target)];
    }

    private static int forcedSpot;
    private static bool forcedGive = true;
    private static bool forcedAnal;
    private static readonly string[] SpotNames = ["Pussy", "Anus", "Mouth", "Left hand", "Right hand", "Breasts"];

    /// A DPS with the target on this screen only: nothing sent, no pairing needed.
    private static void DrawForcedDps(Plugin plugin)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Force a DPS with the target (this screen only)");
        ImGui.SetNextItemWidth(120);
        ImGui.Combo("##PoseKitBodyForceSpot", ref forcedSpot, SpotNames, SpotNames.Length);
        ImGui.SameLine();
        ImGui.Checkbox("I give##PoseKitBodyForceGive", ref forcedGive);
        ImGui.SameLine();
        ImGui.Checkbox("On the anus##PoseKitBodyForceAnal", ref forcedAnal);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Mouth: a rimjob. Hands: fingering it. The giver is whose genitals it is.");
        ImGui.SameLine();
        if (ImGui.Button("Start##PoseKitBodyForce")) plugin.Dps.ForceWith(People()[1].Item2, (Spot)forcedSpot, forcedGive, forcedAnal);
        ImGui.SameLine();
        using (ImRaii.Disabled(!plugin.Dps.Active))
            if (ImGui.Button("End##PoseKitBodyForceEnd")) plugin.Dps.End("ended from the body tests");
        if (plugin.Dps.Current is { } c)
            ImGui.TextUnformatted($"{c.Spot} with {c.Partner}, {(c.IGive ? "giving" : "taking")}, {(c.On ? "on" : "starting")}" +
                                  $"{(plugin.DpsState.Links is [var l, ..] ? l.Licks ? l.Rim ? ", rimming" : ", licking" : l.Fingers ? ", fingering" : "" : "")}" +
                                  $"{(c.BothHands ? ", both hands" : "")}; " +
                                  $"shaft {(plugin.DpsState.Links.Count > 0 && plugin.DpsState.ShaftMetres(plugin.DpsState.Links[0].Giver) is { } m ? $"{m * 100:0.0} cm" : "not measured")}");
        if (plugin.Dps.Active) PoseKitUi.TextWrappedDisabled(plugin.DpsHands.DebugLine());
    }

    /// The climax on this player or the target, no DPS needed (climax-and-cum tasks 3.1, 3.2); the sequence needs the
    /// forced DPS above.
    private static void DrawClimaxTests(Plugin plugin)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Climax (no DPS needed; on the target with the box above ticked)");
        var people = People();
        var who = testOnTarget ? people[1].Item2 : people[0].Item2;
        if (who == null) return;
        var climax = plugin.Climax;
        if (ImGui.Button("Shaft comes##PoseKitClimaxOut")) climax.TestShaft(who.Address, false);
        ImGui.SameLine();
        if (ImGui.Button("Shaft comes inside##PoseKitClimaxIn")) climax.TestShaft(who.Address, true);
        ImGui.SameLine();
        if (ImGui.Button("Body comes##PoseKitClimaxBody")) climax.TestBody(who.Address);
        if (ImGui.Button("Climax##PoseKitClimaxHeart")) climax.Heart();
        ImGui.SameLine();
        if (ImGui.Button("Cum alone##PoseKitClimaxAlone")) climax.ComeAlone();
        ImGui.SameLine();
        if (ImGui.Button("Aimed##PoseKitClimaxAim")) plugin.ClimaxBar.BeginAim();
        ImGui.SameLine();
        if (ImGui.Button("Stop sequence##PoseKitClimaxStop")) climax.StopSequence();
        ImGui.SameLine();
        if (ImGui.Button("Clean all##PoseKitClimaxClean")) climax.CleanAll();
        PoseKitUi.TextWrappedDisabled(climax.Status);
        if (plugin.CumStage.Wash is { } wash) PoseKitUi.TextWrappedDisabled($"Washing: {wash.Describe(who.Address, Plugin.ObjectTable.LocalPlayer?.Address ?? 0)}");

        ImGui.Spacing();
        ImGui.TextUnformatted("Fluids (this screen only; this player or the partner, not any target)");
        var fluids = plugin.Fluids;
        string[] tests = ["Squirt", "Milk", "Drip (pussy)", "Drip (anus)", "String (pussy)", "String (anus)", "String (tip)", "Flood (pussy)", "Flood (anus)",
            "Come in anus", "Pussy full", "Anus full", "Cover in cum"];
        for (var i = 0; i < tests.Length; i++)
        {
            if (i % 5 != 0) ImGui.SameLine();
            if (ImGui.Button($"{tests[i]}##PoseKitFluidTest{i}")) fluids.Test(who.Address, i);
        }
        PoseKitUi.TextWrappedDisabled(fluids.Status);
    }

    private static bool testOnTarget;
    private static bool faceCycle;
    private static double faceCycleAt;

    /// Each reaction on its own on this player or the target, no DPS needed (body-reactions task 6.1).
    private static void DrawReactionTests(Plugin plugin)
    {
        var reactions = plugin.Reactions;
        var tests = reactions.Tests;
        var now = reactions.Now;
        ImGui.Spacing();
        ImGui.TextUnformatted("Reactions (no DPS needed)");
        ImGui.Checkbox("On the target (else yourself)##PoseKitReactTarget", ref testOnTarget);
        var people = People();
        var who = testOnTarget ? people[1].Item2 : people[0].Item2;
        if (who == null)
        {
            PoseKitUi.TextWrappedDisabled(testOnTarget ? "Target a player or create the test partner." : "Not logged in.");
            return;
        }
        if (tests.Actor != 0 && tests.Actor != who.Address) tests.Clear();
        if (ImGui.Button("Impact (taken)##PoseKitReactImpact")) ReactionTests.Impulse(reactions, who.Address, true);
        ImGui.SameLine();
        if (ImGui.Button("Impact (given)##PoseKitReactImpactGiven")) ReactionTests.Impulse(reactions, who.Address, false);
        ImGui.SameLine();
        if (ImGui.Button("Gape pussy##PoseKitReactGapeP")) tests.Gape(who.Address, Spot.Pussy, now);
        ImGui.SameLine();
        if (ImGui.Button("Gape anus##PoseKitReactGapeA")) tests.Gape(who.Address, Spot.Anus, now);
        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("Pussy open##PoseKitReactPussy", ref tests.Pussy, 0f, 1f, "%.2f");
        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("Anus open##PoseKitReactAnus", ref tests.Anus, 0f, 1f, "%.2f");
        ImGui.Checkbox("Fingers in the pussy##PoseKitReactFingers", ref tests.Fingers);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Noted as a fingering hand notes them, 3 cm in: it opens half way.");
        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("Mouth open##PoseKitReactMouth", ref tests.Mouth, 0f, 1f, "%.2f");
        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("Throat##PoseKitReactThroat", ref tests.Throat, 0f, 1f, "%.2f");
        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("Belly (depth share)##PoseKitReactBelly", ref tests.Belly, 0f, 1f, "%.2f");
        var names = new string[FacePoses.All.Length + 1];
        names[0] = "(no face)";
        for (var i = 0; i < FacePoses.All.Length; i++) names[i + 1] = FacePoses.All[i].Name;
        var face = tests.FacePose + 1;
        ImGui.SetNextItemWidth(200);
        if (ImGui.Combo("Face pose##PoseKitReactFace", ref face, names, names.Length)) tests.FacePose = face - 1;
        ImGui.SameLine();
        ImGui.Checkbox("Cycle##PoseKitReactFaceCycle", ref faceCycle);
        if (faceCycle && now - faceCycleAt > 1.5)
        {
            faceCycleAt = now;
            tests.FacePose = (tests.FacePose + 1) % FacePoses.All.Length;
        }
        if (tests.Fingers || tests.Pussy > 0f || tests.Anus > 0f || tests.Mouth > 0f || tests.Throat > 0f || tests.Belly > 0f || tests.FacePose >= 0)
            tests.Keep(who.Address, now);
        if (ImGui.Button("Clear##PoseKitReactClear"))
        {
            faceCycle = false;
            tests.Clear();
        }
        foreach (var (actor, arousal, giver) in plugin.Faces.Now())
            PoseKitUi.TextWrappedDisabled($"Face on {(actor == reactions.LocalActor ? "you" : $"{actor:X}")}: {(giver ? "giving" : "taking")}, arousal {arousal:0.00}");
    }

    private static readonly uint[] SpotColours = [0xFF4060FF, 0xFF40A0FF, 0xFFFF60C0, 0xFF60FF60, 0xFF60FF60, 0xFFFFC040];

    /// The spots of this player and the target as dots with their way, while the panel's checkbox is on. Drawn from
    /// DrawInterface, so a cleared screen hides them too.
    public static void DrawMarkers(Plugin plugin)
    {
        plugin.ShaftCollide.Draw();
        if (!showSpots) return;
        var draw = ImGui.GetForegroundDrawList();
        foreach (var (_, who) in People())
        {
            if (who == null || Body.Body.ForReading(who.Address) is not { } body) continue;
            for (var i = 0; i < SpotNames.Length; i++)
            {
                var spot = (Spot)i;
                if (BodySpots.IsHand(spot)) continue;
                if (!BodySpots.World(body, spot, BodySpots.Default(spot), out var at, out var way, out _, out var inside)) continue;
                if (!Plugin.GameGui.WorldToScreen(at, out var screen)) continue;
                draw.AddCircleFilled(screen, 4f, SpotColours[i]);
                if (Plugin.GameGui.WorldToScreen(at + way * 0.05f, out var tip)) draw.AddLine(screen, tip, SpotColours[i], 2f);
                if (Plugin.GameGui.WorldToScreen(inside, out var deep)) draw.AddCircle(deep, 3f, SpotColours[i]);
                draw.AddText(screen + new Vector2(6, -6), SpotColours[i], SpotNames[i]);
            }
        }
    }
}
#endif
