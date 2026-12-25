using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// A hand DPS on a flaccid penis: it can't be made erect, so it isn't stroked, it's tapped. The hand hangs in front of
/// it, palm toward the body, fingers down; the wrist cocks back, flicks in (the shaft knocked back toward the body, the
/// balls swinging after it), holds a moment and eases back. Both hands: side by side, taking turns. The flaccid penis's
/// own bones, not the erect one's.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): PenisPat.cs.</remarks>
public sealed unsafe partial class DpsHands
{
    private static readonly string[] PatBones = ["iv_funyachin_phy_a", "iv_funyachin_phy_b", "iv_funyachin_phy_c", "iv_funyachin_phy_d"];

    // The example's hand (left; the right mirrored), off its rest pose against the hand: the fingers straight, the thumb a
    // little in.
    private static readonly (string Joint, Quaternion K)[] PatShapeLeft =
    [
        ("j_oya_a", new(0.0099f, 0.0634f, 0.0986f, 0.9931f)), ("j_oya_b", new(-0.0873f, 0.2930f, -0.0452f, 0.9510f)),
        ("j_hito_a", Quaternion.Identity), ("j_hito_b", Quaternion.Identity), ("iv_hito_c", Quaternion.Identity),
        ("j_naka_a", Quaternion.Identity), ("j_naka_b", Quaternion.Identity), ("iv_naka_c", Quaternion.Identity),
        ("j_kusu_a", Quaternion.Identity), ("j_kusu_b", Quaternion.Identity), ("iv_kusu_c", Quaternion.Identity),
        ("j_ko_a", Quaternion.Identity), ("j_ko_b", Quaternion.Identity), ("iv_ko_c", Quaternion.Identity),
    ];
    private static readonly (string Joint, Quaternion K)[] PatShapeRight =
        Array.ConvertAll(PatShapeLeft, j => (j.Joint, new Quaternion(j.K.X, -j.K.Y, -j.K.Z, j.K.W)));

    private sealed record PatKick(double At, double Period, float Hard);
    private readonly Dictionary<nint, PatKick> patKicks = [];
    private readonly TapSet[] partnerTap = [TapSet.Defaults, TapSet.Defaults];

    /// A tap landed (whoever's hand, on every screen): whose penis, whose hand, how hard (0.1..1) and where (world). From
    /// the bone stage.
    public event Action<nint, nint, float, Vector3>? Tapped;

    /// Registered right after the soft penis: the tapped shafts and their balls knocked back and settling.
    public IBodyWriter Knock { get; }

    private sealed class KnockWriter(DpsHands hands) : IBodyWriter
    {
        public void Write(BodyFrame frame)
        {
            try
            {
                hands.ApplyKicks(frame);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[body] tap: {ex.Message}");
            }
        }
    }

    private TapSet OwnTap(int side) => (side == 0 ? config.TapLeft : config.TapRight)?.ToSet() ?? TapSet.Defaults;

    /// Whose tapping settings move a hand: its owner's (as <see cref="SetOf"/>).
    public TapSet TapOf(nint owner, int side) => whoseOf(owner) switch
    {
        BodyWhose.Partner => partnerTap[side],
        BodyWhose.Watched => watchedTap[side][owner],
        BodyWhose.PartnerSentNone or BodyWhose.WatchedSentNone => TapSet.Defaults,
        _ => OwnTap(side),
    };

    /// Whether a hand DPS on this one taps instead of strokes, as the hand's owner set it: by itself (the flaccid one),
    /// always stroked, always tapped.
    private bool PatsFor(nint giver, int mode) => mode switch
    {
        1 => false,
        2 => giver != 0,
        _ => giver != 0 && registry.PenisModeOf(giver) == PenisMode.Flaccid,
    };

    /// Whether a hand is tapping this one's penis now (the soft penis goes all soft for it).
    public bool PatTapped(nint actor)
    {
        if (actor == 0) return false;
        foreach (var hold in holds.Values)
            if (hold is { Pat: true, Releasing: false } && hold.Giver == actor) return true;
        return false;
    }

    /// The tap's part of <see cref="Stroke"/>: its own speed, strength and offsets; the second hand half a tap behind.
    private void StrokePat(Hold hold, float dt, double phaseBefore)
    {
        var tap = TapOf(hold.Owner, hold.Side).Clamped();
        hold.PatMode = tap.Motion;
        var was = hold.Pat;
        hold.Pat = PatsFor(hold.Giver, tap.Motion);
        if (!hold.Pat)
        {
            hold.PatSeen = -1;
            return;
        }
        hold.Speed = tap.Speed;
        hold.Amount = tap.Strength;
        hold.Phase = HandMath.Advance(phaseBefore, dt, tap.Speed);
        // Tapping: the hands take turns.
        if (!was && Other(hold.Owner, hold.Side) is { Pat: true } first && first.Giver == hold.Giver) hold.Phase = first.Phase - Math.PI;
        hold.GripT = PatMath.Grip;
        hold.StrokeNudge = new Vector2(tap.Left, tap.Up);
        hold.FingerHigh = tap.Forward;
        hold.PatTurn = new Vector3(tap.Turn, tap.Tilt, tap.Roll);
    }

    /// The giver's own left, up and front (their model space), by their shoulders and spine (S&amp;G's BodyFrameNow).
    private static bool BodyAxes(Body body, out Vector3 left, out Vector3 up, out Vector3 forward)
    {
        left = up = forward = default;
        if (!body.Read("j_ude_a_l", out var l, out _) || !body.Read("j_ude_a_r", out var r, out _) ||
            !body.Read("j_kosi", out var kosi, out _) || !body.Read("j_kubi", out var kubi, out _)) return false;
        left = Bones.SafeNormal(l - r, Vector3.UnitX);
        up = Bones.SafeNormal(kubi - kosi - left * Vector3.Dot(kubi - kosi, left), Vector3.UnitY);
        forward = Vector3.Cross(left, up);
        return true;
    }

    /// Where a tapping hand's wrist hangs: in front of the soft shaft's root, by the body's own up and front (world).
    private static bool PatFrame(Body giver, Hold hold, out Vector3 wrist, out Vector3 front, out Vector3 up)
    {
        wrist = front = up = default;
        if (!BodyAxes(giver, out _, out var upModel, out var forwardModel)) return false;
        if (!giver.Read(PatBones[0], out var root, out _) || !giver.Read(PatBones[^1], out var end, out _)) return false;
        var size = Math.Clamp(hold.Size, 0.3f, 3f);
        up = Bones.SafeNormal(giver.DirToWorld(upModel), Vector3.UnitY);
        front = Bones.SafeNormal(giver.DirToWorld(forwardModel), Vector3.UnitZ);
        Vector3 rootWorld = giver.ToWorld(root), endWorld = giver.ToWorld(end);
        hold.ShaftDirWorld = Bones.SafeNormal(endWorld - rootWorld, -up);
        wrist = rootWorld + up * PatMath.WristUp * size + front * PatMath.WristForward * size;
        hold.GripPointWorld = Vector3.Lerp(rootWorld, endWorld, 0.6f);
        return float.IsFinite(wrist.X + wrist.Y + wrist.Z);
    }

    /// Every finger joint exactly as in an example pose, against the hand as it is now (S&amp;G's ExactHand).
    private void ExactHand(Body body, int side, (string Joint, Quaternion K)[] joints)
    {
        var s = BodyIk.SideName[side];
        var hand = body.Index($"j_te_{s}");
        if (!body.Read(hand, out _, out var handNow) || !Bones.ReferenceModelTurn(body.Pose, hand, out var handRest)) return;
        var carry = handNow * Quaternion.Inverse(handRest);
        foreach (var (joint, k) in joints)
        {
            var bone = body.Index($"{joint}_{s}");
            if (!body.Read(bone, out var at, out var turnNow) || !Bones.ReferenceModelTurn(body.Pose, bone, out var boneRest)) continue;
            var wanted = Quaternion.Normalize(carry * k * boneRest);
            Turn(body, bone, at, Quaternion.Normalize(wanted * Quaternion.Inverse(turnNow)));
        }
    }

    /// A tap landing: the shaft knocked back toward the body, the balls swinging after it; the sound and the moan are
    /// whoever listens to <see cref="Tapped"/>.
    private void PatHit(Hold hold)
    {
        var hard = Math.Clamp(hold.Amount, 0.1f, 1f);
        var period = 60.0 / Math.Clamp(hold.Speed, 10f, 240f);
        lock (patKicks)
        {
            if (patKicks.Count > 16) patKicks.Clear();
            patKicks[hold.Giver] = new PatKick(clock.Elapsed.TotalSeconds, period, 0.5f + 0.5f * hard);
        }
        Tapped?.Invoke(hold.Giver, hold.Owner, hard, hold.GripPointWorld);
    }

    private void ApplyKicks(BodyFrame frame)
    {
        if (patKicks.Count == 0) return;
        KeyValuePair<nint, PatKick>[] kicks;
        lock (patKicks) kicks = [.. patKicks];
        var time = clock.Elapsed.TotalSeconds;
        const float rad = MathF.PI / 180f;
        foreach (var (actor, kick) in kicks)
        {
            var u = (float)((time - kick.At) / Math.Max(kick.Period, 0.2));
            if (u >= 1f || !DpsState.Alive(actor))
            {
                lock (patKicks)
                    if (patKicks.TryGetValue(actor, out var k) && k == kick) patKicks.Remove(actor);
                continue;
            }
            if (frame.BodyOf(actor) is not { } body || !BodyAxes(body, out var left, out _, out _)) continue;
            var (shaft, balls) = PatMath.Knock(u);
            shaft *= PatMath.ShaftKick * kick.Hard;
            balls *= PatMath.BallsKick * kick.Hard;
            void Swing(int bone, float degrees)
            {
                if (bone >= 0 && body.Read(bone, out var at, out _))
                    Bones.RotateSubtree(body.Pose, body.Subtree(bone), at, Quaternion.CreateFromAxisAngle(left, degrees * rad));
            }
            // + round its left: the hanging shaft swings back toward the body, a quarter at its root, the rest at its middle.
            Swing(body.Index(PatBones[0]), shaft * 0.25f);
            Swing(body.Index(PatBones[1]), shaft * 0.75f);
            // Tapped on the erect one: knocked too; standing out, down a little; gone soft and hanging, swung back like the
            // flaccid one.
            if (registry.PenisModeOf(actor) != PenisMode.Flaccid)
            {
                var soft = Math.Clamp(SoftOf?.Invoke(actor) ?? 0f, 0f, 1f);
                Swing(body.Index("iv_ochinko_a"), shaft * (0.2f + 0.1f * soft));
                Swing(body.Index("iv_ochinko_b"), shaft * (0.3f + 0.4f * soft));
            }
            // The balls: whichever bones the body has them on, each once.
            foreach (var side in new[] { "l", "r" })
            {
                int kougan = body.Index($"iv_kougan_{side}"), phys = body.Index($"iv_kintama_phys_{side}");
                foreach (var ball in new[] { kougan, phys })
                {
                    if (ball < 0) continue;
                    if (ball == phys && kougan >= 0 && Array.IndexOf(body.Subtree(kougan), phys) >= 0) continue;
                    if (ball == kougan && phys >= 0 && Array.IndexOf(body.Subtree(phys), kougan) >= 0) continue;
                    Swing(ball, balls);
                }
            }
        }
    }

    /// How soft a shaft is now (0 hard, 1 soft), from the soft penis.
    public Func<nint, float>? SoftOf { get; set; }
}
