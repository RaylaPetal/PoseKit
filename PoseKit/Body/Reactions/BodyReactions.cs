using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Reactions;

/// <summary>An impact: the shaft's base closed right in on the opening and turned back (S&amp;G's JiggleNote).</summary>
public readonly record struct ReactionImpact(nint Giver, nint Receiver, Spot Spot, float Speed, Vector3 HoleAt, float Deepest, float Length);

/// <summary>A stroke into a mouth turned back: how fast it came and how far in it went (m).</summary>
public readonly record struct MouthStrokeNote(nint Giver, nint Receiver, float Speed, float Inside);

/// <summary>
/// What the reactions share: whose settings each body reacts by, the bend's notes turned into impacts, strokes and each
/// body's state (jiggle, holes, mouth, faces), the inputs later stages feed (belly fill, a climax inside, face drive, a
/// lick) and the Debug tests. The writers (Jiggle, Faces, MouthFace, HoleOpen) run on what this holds.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Jiggle.cs (JiggleNote), HoleOpen.cs
/// (HoleNote), MouthFace.cs (MouthNote), the settings' sync from Jiggle.cs, React.cs and Faces.cs.</remarks>
public sealed unsafe class BodyReactions
{
    /// Further than 16 m from the camera faces, mouths and holes aren't posed (never this player, nor anyone within 5 m).
    public const float PosedWithin = 16f, PosedRoundYou = 5f;

    // ---------------------------------------------------------------- state the writers share

    public sealed class JiggleRun
    {
        public double Seen;
        /// Being entered, the last we knew: the bigger twists, the belly by depth.
        public bool Taken;
        /// How deep the shaft is in, 0 to 1, this frame; -1 not being entered.
        public float Depth = -1f;
        public float Swell, Pulse, PulseSpeed;
        /// Full of it (stage 6): the belly swollen this much more.
        public float Fill;
        public readonly float[] PulsePush = new float[4];
        public int PulseHead;
        public readonly JiggleSpring[] Parts = new JiggleSpring[Jiggle.PartCount];
        public readonly ReactSpring Upper = new(), Hips = new();

        public JiggleRun()
        {
            for (var i = 0; i < Parts.Length; i++) Parts[i] = new JiggleSpring();
        }
    }

    public sealed class HoleState
    {
        public float Want, Open, Inside, Girth = 1f;
        public double Seen;
        public bool WasIn, Filled;
        public float Used;
        public double GapeAt = -1;
        public float GapeSize, GapeClose, GapeSeed;
    }

    public sealed class MouthState
    {
        public float Want, Open, Hollow, LastIn = -1f, Deep, Throat, Girth = 1f, ThroatShown, Pull;
        public double Seen;
        public float Tongue, TongueShown, TonguePhase;
    }

    private sealed class ThrustTrack
    {
        public float FarWas = float.NaN, Top, Fastest;
        public double LastImpact;
    }

    public readonly Dictionary<nint, JiggleRun> Runs = [];
    public readonly Dictionary<(nint Actor, Spot Which), HoleState> Holes = [];
    public readonly Dictionary<nint, MouthState> Mouths = [];
    /// Licks drawing a clit along (model space) and the frame they're for.
    public readonly Dictionary<nint, (Vector3 By, long Frame)> ClitNudges = [];
    private readonly Dictionary<(nint, nint), ThrustTrack> thrusts = [];

    public readonly Random Random = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Configuration config;
    private readonly DpsState dps;
    private readonly Func<nint> partnerActor;
    private readonly BodyPipeline pipeline;
    private readonly Dictionary<string, string?> partnerValues = [];
    private ReactionSettings own = ReactionSettings.Defaults;
    private ReactionSettings partner = ReactionSettings.Defaults;
    private ReactionSettings sentNone = ReactionSettings.SentNone(ReactionSettings.Defaults);
    private readonly BodySync sync;
    private nint localActor;
    private Vector3 localAt;

    /// Each impact (render thread): for sounds, moans, faces.
    public event Action<ReactionImpact>? Impact;

    /// Each stroke into a mouth turned back (render thread): for suck and gag sounds, faces.
    public event Action<MouthStrokeNote>? MouthStroke;

    /// Each lick as it tops (Inside is NaN, the giver is the one licked): for stage 4's lick sounds and the licked one's
    /// moans.
    public event Action<MouthStrokeNote>? Licked;

    /// A face reacting: (actor, speed), from impacts and mouth strokes, for the Faces writer.
    internal event Action<nint, float>? FaceImpact;

    /// A face driven by something else (stage 5's climax): actor, how far gone at least (negative: at most), what to show
    /// (0 nothing, 1 coming, 2 the glow after, 3 about to).
    internal event Action<nint, float, int>? FaceDriven;

    public BodyReactions(Configuration config, DpsState dps, Func<nint> partnerActor, BodySync sync, BodyPipeline pipeline)
    {
        this.config = config;
        this.dps = dps;
        this.partnerActor = partnerActor;
        this.sync = sync;
        this.pipeline = pipeline;
        dps.DepthChanged += OnDepth;
        own = ReactionSettings.From(config);
        foreach (var (name, write, _) in ReactionSettings.Keys)
        {
            var key = name;
            sync.AddProfileKey(key, () => OwnKey(write), value =>
            {
                partnerValues[key] = value;
                partner = PartnerSettings();
            });
            // Each watched body's (seen-by-others): the values kept, the settings made from them when next asked for.
            sync.AddWatchedKey(key, (who, value) =>
            {
                var theirs = watchedValues.GetOrAdd(who, _ => new WatchedValues());
                theirs.Values[key] = value;
                theirs.Made = null;
            }, who => watchedValues.TryRemove(who, out _));
        }
    }

    public double Now => clock.Elapsed.TotalSeconds;
    public DpsState Dps => dps;
    public nint LocalActor => localActor;

    private string? OwnKey(Func<ReactionSettings, string> write)
    {
        var mine = write(own);
        return mine == write(ReactionSettings.Defaults) ? null : mine;
    }

    private sealed class WatchedValues
    {
        public readonly Dictionary<string, string?> Values = [];
        public ReactionSettings? Made;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, WatchedValues> watchedValues = new();

    private ReactionSettings PartnerSettings() => SettingsFrom(partnerValues);

    private static ReactionSettings SettingsFrom(Dictionary<string, string?> values)
    {
        var s = ReactionSettings.Defaults;
        foreach (var (name, _, read) in ReactionSettings.Keys)
            if (values.GetValueOrDefault(name) is { Length: > 0 } value && read(s, value) is { } changed)
                s = changed;
        return s;
    }

    /// Whose settings a body reacts by: the partner's as sent on their character (S&amp;G's rule for each when they sent
    /// none), this player's own on anyone else.
    public ReactionSettings SettingsOf(nint actor)
    {
        var p = partnerActor();
        if (actor != p && actor != localActor && sync.IsWatched(actor))
            return watchedValues.TryGetValue(actor, out var theirs) && sync.HasWatchedProfile(actor) ? theirs.Made ??= SettingsFrom(theirs.Values) : sentNone;
        if (p == 0 || actor != p || actor == localActor) return own;
        return sync.PartnerSent ? partner : sentNone;
    }

    public ReactionSettings Own => own;

    /// Every framework tick: this player's own settings read again, and the bodies a Debug test needs kept going.
    public void Tick()
    {
        own = ReactionSettings.From(config);
        sentNone = ReactionSettings.SentNone(own);
        var me = Plugin.ObjectTable.LocalPlayer;
        localActor = me?.Address ?? 0;
        localAt = me?.Position ?? default;
        Tests.Tick(this, pipeline);
    }

    // ---------------------------------------------------------------- notes from the bend

    private void OnDepth(DpsDepth note)
    {
        try
        {
            Note(note);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"[reactions] note: {ex.Message}");
        }
    }

    private void Note(DpsDepth note)
    {
        if (note.Spot == Spot.Breasts || BodySpots.IsHand(note.Spot)) return;
        var length = note.LengthMetres;
        var far = length - note.DepthMetres;
        var weight = note.Weight;
        if (length < 0.01f || !float.IsFinite(far) || !float.IsFinite(note.Way.X)) return;
        var now = Now;
        var dt = Math.Clamp(note.Dt, 0.001f, 0.1f);
        var (from, on) = (note.Giver, note.Receiver);
        if (!thrusts.TryGetValue((from, on), out var t))
        {
            if (thrusts.Count > 32) thrusts.Clear();
            thrusts[(from, on)] = t = new ThrustTrack();
        }
        RunOf(from, now).Taken = false;
        var taken = RunOf(on, now);
        taken.Taken = true;
        var mouth = note.Spot == Spot.Mouth;
        if (!mouth)
        {
            // How deep, from where the one entered set it to start, swelling on to where it's all the way.
            var (start, full) = SettingsOf(on).BellyDepths();
            var deep = Math.Clamp((length - far - start) / (full - start), 0f, 1f) * weight;
            taken.Depth = MathF.Max(taken.Depth, deep);
            HoleNote(on, note.Spot, length - far, weight, note.Girth, now);
        }
        else MouthNote(on, length - far, weight, note.Girth, dt, now);

        if (float.IsNaN(t.FarWas) || MathF.Abs(far - t.FarWas) > 0.5f)
        {
            t.FarWas = far;
            t.Top = far;
            t.Fastest = 0f;
            return;
        }
        var closing = (t.FarWas - far) / dt;
        if (far < t.FarWas) t.Fastest = MathF.Max(t.Fastest, MathF.Min(closing, 3f));
        else if (far > t.FarWas + 0.002f)
        {
            // Turned back: the deepest it got was the last frame; in far enough, from far enough, it's an impact.
            var deepest = t.FarWas;
            if (!mouth && weight > 0.5f && deepest < length * 0.75f && t.Top - deepest > 0.015f && t.Fastest > 0.05f && now - t.LastImpact > 0.12)
            {
                t.LastImpact = now;
                var way = note.Way.LengthSquared() > 1e-8f ? Vector3.Normalize(note.Way) : Vector3.UnitZ;
                JiggleImpact(on, true, way, t.Fastest);
                JiggleImpact(from, false, way, t.Fastest);
                ReactImpact(on, taken, true, way, t.Fastest);
                if (Runs.TryGetValue(from, out var giver)) ReactImpact(from, giver, false, -way, t.Fastest);
                FaceImpact?.Invoke(on, t.Fastest);
                FaceImpact?.Invoke(from, t.Fastest);
                Impact?.Invoke(new ReactionImpact(from, on, note.Spot, t.Fastest, note.HoleAt, deepest, length));
            }
            // A mouth: each stroke back out.
            if (mouth && weight > 0.5f && t.Top - deepest > 0.01f && t.Fastest > 0.03f && now - t.LastImpact > 0.18)
            {
                t.LastImpact = now;
                FaceImpact?.Invoke(on, t.Fastest * 0.7f);
                MouthStroke?.Invoke(new MouthStrokeNote(from, on, t.Fastest, length - deepest));
            }
            t.Top = far;
            t.Fastest = 0f;
        }
        t.Top = MathF.Max(t.Top, far);
        t.FarWas = far;
    }

    public JiggleRun RunOf(nint actor, double now)
    {
        if (!Runs.TryGetValue(actor, out var run))
        {
            if (Runs.Count > 32) Runs.Clear();
            Runs[actor] = run = new JiggleRun();
        }
        run.Seen = now;
        return run;
    }

    /// One impact on a body: every part shoved (the one entered pushed on along the way in, its flesh trailing back; the
    /// giver's carried on through), a bit different each time, left and right apart.
    public void JiggleImpact(nint actor, bool taken, Vector3 way, float speed)
    {
        if (!Runs.TryGetValue(actor, out var run)) return;
        var rootTurn = Root(actor, out _, out var turn, out _) ? turn : Quaternion.Identity;
        Jiggle.Shove(run, SettingsOf(actor), taken, way, speed, rootTurn, Random);
    }

    /// An impact on a body: its hips knocked along <paramref name="push"/> (world), the upper body rocking.
    public void ReactImpact(nint actor, JiggleRun run, bool taken, Vector3 push, float speed)
    {
        var setting = SettingsOf(actor).React;
        if (setting <= 0.001f || !Root(actor, out _, out var turn, out _)) return;
        BodyReact.Kick(run, turn, setting, taken, push, speed, Random);
    }

    /// Fingers really in a pussy or anus, this deep (m): it opens round them as for a usual shaft, by as much as
    /// <paramref name="weight"/> (S&amp;G's FingerOpen times how far the hand is there). From the hands writer, each frame.
    public void FingerNote(nint on, Spot which, float inside, float weight) => HoleNote(on, which, inside, weight, 1f, Now);

    /// A worn toy in a pussy or anus (Body/Remote): open round it, this far in and this thick (S&amp;G's HoleNote from its
    /// toys). Each frame it's there.
    public void ToyNote(nint on, Spot which, float inside, float girth, float weight = 1f) => HoleNote(on, which, inside, weight, girth, Now);

    private void HoleNote(nint on, Spot which, float inside, float weight, float girth, double now)
    {
        if (which is not (Spot.Pussy or Spot.Anus) || !float.IsFinite(inside)) return;
        if (!Holes.TryGetValue((on, which), out var h))
        {
            if (Holes.Count > 32) Holes.Clear();
            Holes[(on, which)] = h = new HoleState();
        }
        // Open as soon as it's in, all the way a little way in.
        h.Want = Math.Clamp(MathF.Max(inside, 0f) / 0.02f, 0f, 1f) * Math.Clamp(weight, 0f, 1f);
        h.Girth += (girth - h.Girth) * 0.2f;
        h.Inside = MathF.Max(inside, 0f);
        h.Seen = now;
    }

    private const float MouthFull = 0.05f;

    private void MouthNote(nint on, float inside, float weight, float girth, float dt, double now)
    {
        if (!float.IsFinite(inside)) return;
        if (!Mouths.TryGetValue(on, out var m))
        {
            if (Mouths.Count > 16) Mouths.Clear();
            Mouths[on] = m = new MouthState();
        }
        inside = MathF.Max(inside, 0f);
        var w = Math.Clamp(weight, 0f, 1f);
        // Open a little as soon as it's in, more the deeper; a thick one wide open the whole time.
        var deep = Math.Clamp(inside / MouthFull, 0f, 1f);
        var thick = Math.Clamp((girth - 1.2f) / 0.8f, 0f, 1f);
        m.Want = (inside > 0.003f ? MathF.Max(0.75f + 0.25f * deep, thick) * Math.Clamp(inside / 0.015f, 0f, 1f) : 0f) * w;
        m.Deep = deep * w;
        m.Girth += (girth - m.Girth) * 0.2f;
        var (throatFrom, throatTo) = SettingsOf(on).ThroatDepths();
        m.Throat = Math.Clamp((inside - throatFrom) / MathF.Max(throatTo - throatFrom, 0.01f), 0f, 1f) * w;
        if (m.LastIn >= 0f)
        {
            var pull = (m.LastIn - inside) / dt;
            m.Pull += (pull - m.Pull) * (1 - MathF.Exp(-dt * 12f));
        }
        m.LastIn = inside;
        m.Tongue = 0f;
        m.Seen = now;
    }

    // ---------------------------------------------------------------- inputs for later stages

    /// Stage 6: how full the belly is (0..1, eased by the caller), kept going while it's set.
    public void SetBellyFill(nint actor, float shown)
    {
        if (shown <= 0f)
        {
            if (Runs.TryGetValue(actor, out var gone)) gone.Fill = 0f;
            return;
        }
        RunOf(actor, Now).Fill = Math.Clamp(shown, 0f, 1f);
    }

    /// Stage 5: <paramref name="giver"/> came inside whatever they're in now: that hole stays open after.
    public void CameIn(nint giver)
    {
        var now = Now;
        foreach (var link in dps.Links)
            if (link.Giver == giver && link.Spot is Spot.Pussy or Spot.Anus && Holes.TryGetValue((link.Receiver, link.Spot), out var h) && now - h.Seen < 1.0)
                h.Filled = true;
    }

    /// Stage 6: a hole held open from inside while it pours out (<paramref name="open"/> 0..1; S&amp;G's flood). Each frame.
    public void HoldOpen(nint actor, Spot which, float open) => HoleNote(actor, which, 0.02f * open, 1f, 1.6f, Now);

    /// Stage 5: a body coming lets its holes go between its waves (<paramref name="loose"/> 0..0.35), and holds them
    /// tight on each wave by not calling this. The bone stage's thread.
    public void Clench(nint actor, float loose)
    {
        var now = Now;
        HoleNote(actor, Spot.Pussy, 0.02f * loose, 1f, 1.2f, now);
        HoleNote(actor, Spot.Anus, 0.02f * loose, 1f, 1.2f, now);
    }

    /// Stage 5: a face driven by a climax (see <see cref="FaceDriven"/>).
    public void FaceDrive(nint actor, float arousal, int show = 0)
    {
        if (actor != 0) FaceDriven?.Invoke(actor, arousal, show);
    }

    /// A lick this frame (S&amp;G's drive in Oral.cs): the mouth ajar as far as it's into it (<paramref name="weight"/>), the
    /// lips about 2.4 cm apart, the tongue out or not at this point of its wave (radians), nothing left of a shaft before.
    public void Lick(nint actor, float weight, bool tongue, float phase)
    {
        if (!Mouths.TryGetValue(actor, out var m))
        {
            if (Mouths.Count > 16) Mouths.Clear();
            Mouths[actor] = m = new MouthState();
        }
        m.Want = 0.4f * weight;
        m.Deep = m.Throat = m.Pull = m.Girth = 0f;
        m.Tongue = tongue ? Math.Clamp(weight, 0f, 1f) : 0f;
        m.TonguePhase = phase;
        m.LastIn = -1f;
        m.Seen = Now;
    }

    /// The top of a lick passed: the licked one's face takes it as an impact, the licker's goes half with it.
    public void LickTopped(nint giver, nint receiver, float speed)
    {
        FaceImpact?.Invoke(giver, speed);
        FaceImpact?.Invoke(receiver, speed * 0.5f);
        Licked?.Invoke(new MouthStrokeNote(giver, receiver, speed, float.NaN));
    }

    /// How far a lick draws this clit this frame (world, m).
    public void ClitNote(nint actor, Vector3 byWorld, long frame)
    {
        if (!Root(actor, out _, out var turn, out var scale) || MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z)) <= 1e-4f) return;
        var by = Vector3.Transform(byWorld, Quaternion.Inverse(turn)) / scale;
        if (!float.IsFinite(by.X + by.Y + by.Z)) return;
        if (ClitNudges.TryGetValue(actor, out var had) && had.Frame == frame && had.By.LengthSquared() >= by.LengthSquared()) return;
        if (ClitNudges.Count > 16 && !ClitNudges.ContainsKey(actor)) ClitNudges.Clear();
        ClitNudges[actor] = (by, frame);
    }

    // ---------------------------------------------------------------- helpers for the writers

    /// Far from the camera: not posed. Never this player, nor anyone within 5 m of them.
    public bool FarFromCamera(Body body, float within = PosedWithin)
    {
        if (body.Actor == localActor) return false;
        if (localActor != 0 && Vector3.Distance(localAt, body.RootAt) <= PosedRoundYou) return false;
        return DpsState.CameraPosition(out var camera) && Vector3.Distance(camera, body.RootAt) > within;
    }

    /// A character's root (model to world), read without building a body; false when it isn't a drawn human.
    public static bool Root(nint actor, out Vector3 at, out Quaternion turn, out Vector3 scale)
    {
        at = default;
        turn = Quaternion.Identity;
        scale = Vector3.One;
        if (actor == 0 || !DpsState.Alive(actor)) return false;
        return Bones.Pose((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)actor, out var skeleton) != null &&
               Bones.Root(skeleton, out at, out turn, out scale);
    }

    /// Called by the jiggle writer once a frame: thrust tracks dropped when nothing's going on.
    internal void AfterJiggle()
    {
        if (thrusts.Count > 0 && dps.Links.Count == 0) thrusts.Clear();
    }

    /// The Debug body tests (forced amounts, impulses, face poses).
    public ReactionTests Tests { get; } = new();
}
