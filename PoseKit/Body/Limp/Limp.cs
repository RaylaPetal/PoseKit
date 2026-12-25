using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Limp;

/// <summary>
/// Limp limbs: the parts a player picks hang loose on their own character, each a weight left to gravity and kept inside
/// its joint's reach, whatever the animation does with them. The partner sees it (profile keys <c>lp ls lt ly</c>: parts,
/// sides left out, strengths, style) and this player sees the partner's. A writer after the hands, leans and kneels, so a
/// part hangs from where those left the body; an arm a hand is using stays that hand's.
/// </summary>
/// <para>The penis is a writer of its own (<see cref="Shaft"/>), before the soft penis and the hands, as in S&amp;G: a hand
/// that takes it takes it where it hangs. With "NPCs too" the NPCs near the camera, and the actors of a cutscene, hang
/// as this player is set, on this screen only.</para>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Dangle.cs. Its balloons, carry,
/// weapons and humanized pets aren't here.</remarks>
public sealed unsafe class Limp : IBodyWriter
{
    /// As far from the camera as limp parts are worked out (m); further off they're as the animation has them.
    private const float Within = 18f;

    /// How many NPCs at most, nearest the camera first; in a cutscene, how many of its actors.
    private const int NpcMost = 12, CutsceneMost = 40;

    private sealed class Run
    {
        public int Mask;
        public double Seen;
        public readonly LimpWeight[] Parts = new LimpWeight[LimpParts.Specs.Length];
    }

    private sealed record Ask(nint Actor, int Mask, float[] Strengths, int Style, bool AnyDistance = false);

    private sealed class ShaftWriter(Limp limp) : IBodyWriter
    {
        public void Write(BodyFrame frame) => limp.WriteOnly(frame, LimpParts.Penis, limp.shaftRuns);
    }

    private readonly Configuration config;
    private readonly DpsHands hands;
    private readonly DpsState dps;
    private readonly ShaftTouches touches;
    private readonly Func<bool> liningUp;
    private readonly Dictionary<nint, Run> runs = [];
    private readonly Dictionary<nint, Run> shaftRuns = [];
    private readonly List<(nint Actor, float Far)> npcs = [];
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private volatile Ask[] asks = [];
    private int partnerParts, partnerSides, partnerStyle;
    private float[] partnerStrengths = LimpParts.UsualStrengths;

    /// The penis's writer: first in the SoftPenis slot's own (before <c>PenisSoft</c> and the tapping hand).
    public IBodyWriter Shaft { get; }

    // Each watched body's (seen-by-others), beside the partner's.
    private readonly BodySync sync;
    private readonly PerBody<int> watchedParts, watchedSides, watchedStyle;
    private readonly PerBody<float[]> watchedStrengths;

    private static int PartsSent(string? value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask) ? mask & LimpParts.All : 0;

    private static int SidesSent(string? value)
    {
        var two = value?.Split(',');
        return two is { Length: 2 } && int.TryParse(two[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var left)
            && int.TryParse(two[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var right) ? LimpParts.SideBits(left, right) : 0;
    }

    private static float[] StrengthsSent(string? value)
    {
        var all = LimpParts.UsualStrengths;
        var given = value?.Split(',') ?? [];
        for (var i = 0; i < Math.Min(given.Length, all.Length); i++)
            if (float.TryParse(given[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v)) all[i] = Math.Clamp(v, 0f, 2f);
        return all;
    }

    private static int StyleSent(string? value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var style) ? Math.Clamp(style, 0, LimpParts.Styles.Length - 1) : 0;

    public Limp(Configuration config, BodySync sync, DpsHands hands, DpsState dps, ShaftTouches touches, Func<bool> liningUp)
    {
        this.config = config;
        this.sync = sync;
        this.hands = hands;
        this.dps = dps;
        this.touches = touches;
        this.liningUp = liningUp;
        Shaft = new ShaftWriter(this);
        watchedParts = sync.AddProfileKey("lp", () => OwnMask is var mask && mask != 0 ? mask.ToString(CultureInfo.InvariantCulture) : null,
            value => partnerParts = PartsSent(value), PartsSent);
        watchedSides = sync.AddProfileKey("ls", () => ((config.LimpNoLeft | config.LimpNoRight) & LimpParts.Sided) != 0
                ? $"{config.LimpNoLeft & LimpParts.Sided},{config.LimpNoRight & LimpParts.Sided}" : null,
            value => partnerSides = SidesSent(value), SidesSent);
        watchedStrengths = sync.AddProfileKey("lt", () =>
            {
                var own = Strengths(config);
                var usual = LimpParts.UsualStrengths;
                var same = true;
                for (var i = 0; i < own.Length; i++) same &= MathF.Abs(own[i] - usual[i]) < 0.005f;
                return same ? null : string.Join(",", Array.ConvertAll(own, v => v.ToString("0.##", CultureInfo.InvariantCulture)));
            },
            value => partnerStrengths = StrengthsSent(value), StrengthsSent);
        watchedStyle = sync.AddProfileKey("ly", () => config.LimpStyle > 0 ? Math.Clamp(config.LimpStyle, 0, LimpParts.Styles.Length - 1).ToString(CultureInfo.InvariantCulture) : null,
            value => partnerStyle = StyleSent(value), StyleSent);
    }

    private int OwnMask => config.LimpOn ? config.LimpParts & LimpParts.All : 0;

    /// This player's strengths, one per part bit, made whole if the saved ones aren't.
    public static float[] Strengths(Configuration config)
    {
        if (config.LimpStrengths is { Length: LimpParts.Slots }) return config.LimpStrengths;
        var all = LimpParts.UsualStrengths;
        if (config.LimpStrengths != null)
            for (var i = 0; i < Math.Min(config.LimpStrengths.Length, all.Length); i++) all[i] = config.LimpStrengths[i];
        return config.LimpStrengths = all;
    }

    /// On or off, said in chat (the quick key and <c>/posekit limp</c>).
    public void Toggle()
    {
        config.LimpOn = !config.LimpOn;
        config.Save();
        Plugin.ChatGui.Print(config.LimpOn
            ? (config.LimpParts & LimpParts.All) != 0 ? "[PoseKit] Limp limbs on." : "[PoseKit] Limp limbs on, but no part is picked: Settings > Body > Limp limbs."
            : "[PoseKit] Limp limbs off.");
    }

    /// Framework thread: who has limp parts now, and their bodies kept wanted.
    public void Tick(nint me, nint partner, BodyPipeline pipeline)
    {
        var list = new List<Ask>(2);
        if (me != 0 && OwnMask != 0 && !BodyRegistry.DrawnLalafell(me))
            list.Add(new Ask(me, OwnMask | LimpParts.SideBits(config.LimpNoLeft, config.LimpNoRight), Strengths(config), config.LimpStyle));
        if (partner != 0 && partner != me && partnerParts != 0 && DpsState.Alive(partner) && !BodyRegistry.DrawnLalafell(partner))
            list.Add(new Ask(partner, partnerParts | partnerSides, partnerStrengths, partnerStyle));
        foreach (var who in sync.WatchedBodies)
            if (who != me && who != partner && watchedParts[who] is not 0 and var parts && DpsState.Alive(who) && !BodyRegistry.DrawnLalafell(who))
                list.Add(new Ask(who, parts | watchedSides[who], watchedStrengths[who], watchedStyle[who]));
        if (config.LimpNpcs && OwnMask != 0 && !Plugin.ClientState.IsPvP) Npcs(me, partner, list);
        foreach (var ask in list) pipeline.Want(ask.Actor);
        if (list.Count > 0 || asks.Length > 0) asks = list.ToArray();
    }

    /// The people among the NPCs within reach of the camera (a monster has no such bones and is left be), nearest first,
    /// a few at most: event and battle NPCs, and every actor of a cutscene, however far. They hang as this player is set.
    private void Npcs(nint me, nint partner, List<Ask> list)
    {
        npcs.Clear();
        if (!DpsState.CameraPosition(out var camera)) return;
        var gpose = Plugin.ClientState.IsGPosing;
        var cutscene = !gpose && (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene78]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent]);
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not Dalamud.Game.ClientState.Objects.Types.ICharacter || obj.Address == 0 || obj.Address == me || obj.Address == partner) continue;
            var cutsceneActor = obj.ObjectIndex >= 200;
            if (!cutsceneActor && obj.ObjectKind is not (Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventNpc
                    or Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc)) continue;
            // GPose's own copies stay as they're posed.
            if (gpose && cutsceneActor) continue;
            var far = Vector3.Distance(camera, obj.Position);
            if (far >= Within && !cutscene) continue;
            if (BodyRegistry.DrawnLalafell(obj.Address)) continue;
            npcs.Add((obj.Address, far));
        }
        npcs.Sort((a, b) => a.Far.CompareTo(b.Far));
        var most = cutscene ? CutsceneMost : NpcMost;
        if (npcs.Count > most) npcs.RemoveRange(most, npcs.Count - most);
        var mask = OwnMask | LimpParts.SideBits(config.LimpNoLeft, config.LimpNoRight);
        foreach (var (npc, _) in npcs) list.Add(new Ask(npc, mask, Strengths(config), config.LimpStyle, cutscene));
    }

    public void Write(BodyFrame frame) => WriteOnly(frame, LimpParts.All & ~LimpParts.Penis, runs);

    private void WriteOnly(BodyFrame frame, int only, Dictionary<nint, Run> runs)
    {
        var now = clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(frame.Dt, 0.001f, 0.05f);
        foreach (var ask in asks)
            if ((ask.Mask & only) != 0 && frame.BodyOf(ask.Actor) is { Valid: true } body) One(body, ask, only, runs, now, dt);
        if (runs.Count == 0) return;
        List<nint>? gone = null;
        foreach (var (who, run) in runs)
            if (now - run.Seen > 2.0) (gone ??= []).Add(who);
        if (gone != null)
            foreach (var who in gone) runs.Remove(who);
    }

    private void One(Body body, Ask ask, int only, Dictionary<nint, Run> runs, double now, float dt)
    {
        // The sides' bits stay; of the parts, this writer's only.
        var mask = ask.Mask & (only | ~LimpParts.All);
        var actor = body.Actor;
        var shaftHeld = false;
        if ((mask & LimpParts.Penis) != 0)
        {
            // Not while it's a DPS giver's (the DPS has it then), a hand strokes it, or it's being lined up.
            var left = liningUp();
            foreach (var link in dps.Links) left |= link.Giver == actor;
            foreach (var touch in touches.Now)
            {
                if (touch.Giver != actor) continue;
                left |= touch.Stroking;
                // A hand on it: it stays just as it hung, still, and the hand moves it from there.
                shaftHeld = true;
            }
            if (left) mask &= ~LimpParts.Penis;
        }
        if ((mask & LimpParts.All) == 0)
        {
            runs.Remove(actor);
            return;
        }
        if (!ask.AnyDistance && DpsState.CameraPosition(out var camera) && Vector3.Distance(camera, body.RootAt) >= Within)
        {
            runs.Remove(actor);
            return;
        }
        var pose = body.Pose;
        if (pose == null || pose->Skeleton == null) return;
        var count = Math.Min(pose->Skeleton->Bones.Length, pose->ModelPose.Length);
        if (count is <= 0 or > 4096) return;
        if (!runs.TryGetValue(actor, out var run))
        {
            if (runs.Count > 64) runs.Clear();
            runs[actor] = run = new Run();
        }
        // Other parts, or a moment away: everything hangs still to begin with.
        if (run.Mask != mask || now - run.Seen > 0.5)
        {
            run.Mask = mask;
            Array.Clear(run.Parts);
        }
        run.Seen = now;
        var style = LimpParts.StyleOf(ask.Style);
        var forward = Vector3.Transform(Vector3.UnitZ, body.RootTurn);
        var toBody = Quaternion.Inverse(body.RootTurn);
        // An arm a hand is using (a grip, fingering, a hand laid on someone) is that hand's, fingers and all. S&G leaves
        // only the hand and fingers; here the arm too, since the hands' writers put a hand back where it holds.
        Span<bool> armTaken = [hands.ArmTaken(actor, 0), hands.ArmTaken(actor, 1)];

        for (var k = 0; k < LimpParts.Specs.Length; k++)
        {
            var l = LimpParts.Specs[k];
            if ((mask & l.Part) == 0) continue;
            var right = l.Bone.EndsWith("_r", StringComparison.Ordinal);
            var sided = (l.Part & LimpParts.Sided) != 0 && (right || l.Bone.EndsWith("_l", StringComparison.Ordinal));
            // One side only: the other as the animation has it.
            if (sided && (mask & (l.Part << (right ? 21 : 16))) != 0) continue;
            if (sided && (l.Part & (LimpParts.Arms | LimpParts.Hands | LimpParts.Fingers)) != 0 && armTaken[right ? 1 : 0]) continue;
            int b = body.Index(l.Bone), t = body.Index(l.Tip);
            var t2 = l.Tip2.Length > 0 ? body.Index(l.Tip2) : -1;
            if (b < 0 || t < 0 || b >= count || t >= count || t2 >= count) continue;
            if (!body.Read(b, out var pivot, out _) || !body.Read(t, out var tip, out _)) continue;
            if (t2 >= 0 && body.Read(t2, out var tip2, out _)) tip = (tip + tip2) * 0.5f;
            var posed = tip - pivot;
            var pivotWorld = body.ToWorld(pivot);
            var goalWorld = body.ToWorld(tip);
            var length = Vector3.Distance(pivotWorld, goalWorld);
            if (!(length > 0.004f) || !float.IsFinite(length)) continue;
            var slot = BitOperations.TrailingZeroCount(l.Part);
            var strength = slot < ask.Strengths.Length ? Math.Clamp(ask.Strengths[slot], 0f, 2f) : 1f;
            ref var part = ref run.Parts[k];
            var hangs = l.Short
                ? LimpSwing.StepShort(ref part, pivotWorld, goalWorld, length, body.RootAt, body.RootTurn, strength, dt, style,
                    l.Slump > 0f ? MathF.Min(l.Most * 0.6f, 30f) * MathF.PI / 180f : 0f, l.Part == LimpParts.Penis && shaftHeld)
                : LimpSwing.Step(ref part, l, pivotWorld, goalWorld, length, forward, strength, dt, style);
            var swung = Vector3.Transform(hangs - pivotWorld, toBody);
            if (swung.LengthSquared() < 1e-8f || posed.LengthSquared() < 1e-8f) continue;
            if (l.Hinge.Length > 0 && body.Read(l.Hinge, out var hip, out _) && LimpSwing.KneeHinge(hip, pivot, posed, swung) is { } bent)
            {
                // The knee kept to its hinge: the weight put there, what it had going the wrong way gone.
                swung = bent;
                var kept = pivotWorld + Vector3.Transform(Vector3.Normalize(bent), body.RootTurn) * length;
                if (Vector3.DistanceSquared(kept, part.At) > 1e-8f)
                {
                    part.Speed = (kept - part.At) / dt * 0.2f + part.Speed * 0.5f;
                    part.At = kept;
                }
            }
            var angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(posed), Vector3.Normalize(swung)), -1f, 1f));
            if (!(angle > 0.002f) || !float.IsFinite(angle)) continue;
            var most = LimpSwing.Most(l, style, strength);
            var swing = Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(posed, swung), MathF.Min(1f, most / angle));
            if (angle > most)
            {
                // As far as the joint goes: the weight stopped there, what it had going that way gone.
                var held = pivotWorld + Vector3.Transform(Vector3.Transform(Vector3.Normalize(posed), swing), body.RootTurn) * length;
                if (l.Short)
                {
                    var heldHere = Vector3.Transform(held - body.RootAt, toBody);
                    part.Speed = (heldHere - part.At) / dt * 0.2f + part.Speed * 0.3f;
                    part.At = heldHere;
                }
                else
                {
                    part.Speed = (held - part.At) / dt * 0.2f + part.Speed * 0.5f;
                    part.At = held;
                }
            }
            if (!float.IsFinite(swing.W) || !float.IsFinite(swing.X)) continue;
            var tree = body.Subtree(b);
            Bones.RotateSubtree(pose, tree, pivot, Quaternion.Normalize(swing));
            // A joint the game's animations show the reach of: kept inside it, the weight put where it stopped.
            if (!LimpParts.Limits.TryGetValue(l.Bone, out var limit) || !Limited(body, b, count, limit, out var fix)) continue;
            Bones.RotateSubtree(pose, tree, pivot, fix);
            if (t2 >= 0 || !body.Read(t, out var tipNow, out _)) continue;
            var endWorld = body.ToWorld(tipNow);
            var end = l.Short ? Vector3.Transform(endWorld - body.RootAt, toBody) : endWorld;
            // A back or head held back by its reach: stopped there, the jump back to it not turned into a swing.
            part.Speed = l.Slump > 0f ? part.Speed * 0.3f : (end - part.At) / dt * 0.2f + part.Speed * 0.3f;
            part.At = end;
        }
    }

    private static bool Limited(Body body, int b, int count, (Vector3 Min, Vector3 Max) limit, out Quaternion fix)
    {
        fix = Quaternion.Identity;
        var skeleton = body.Pose->Skeleton;
        if (b >= skeleton->ReferencePose.Length || b >= skeleton->ParentIndices.Length) return false;
        int parent = skeleton->ParentIndices[b];
        if (parent < 0 || parent >= count) return false;
        if (!body.Read(b, out _, out var turn) || !body.Read(parent, out _, out var parentTurn)) return false;
        var r = skeleton->ReferencePose[b].Rotation;
        if (LimpSwing.LimitFix(turn, parentTurn, new Quaternion(r.X, r.Y, r.Z, r.W), limit) is not { } q) return false;
        fix = q;
        return true;
    }
}
