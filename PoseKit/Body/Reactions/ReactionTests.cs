using System.Numerics;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Reactions;

/// <summary>
/// The Debug panel's reaction tests on one character with no DPS running: amounts forced on the openings, mouth, throat
/// and belly, one face pose shown, a gape left open, a jiggle impulse. A test lasts while the panel keeps it (5 s after the
/// last <see cref="Keep"/>), and its body is kept going meanwhile.
/// </summary>
public sealed class ReactionTests
{
    public nint Actor { get; private set; }
    private double until;
    private (nint, Spot)? gape;

    /// Forced amounts, 0..1 (0: not forced).
    public float Pussy, Anus, Mouth, Throat, Belly;

    /// Fingers noted 3 cm in the pussy, as a fingering hand notes them (<see cref="BodyReactions.FingerNote"/>).
    public bool Fingers;

    /// The face pose shown (index into FacePoses.All; -1 none).
    public int FacePose = -1;

    public bool Active(double now) => Actor != 0 && now < until;

    /// Keeps the test going on <paramref name="actor"/> for 5 s more.
    public void Keep(nint actor, double now)
    {
        if (actor != Actor) Clear();
        Actor = actor;
        until = now + 5;
    }

    public void Clear()
    {
        Pussy = Anus = Mouth = Throat = Belly = 0f;
        Fingers = false;
        FacePose = -1;
        Actor = 0;
    }

    /// Leaves that opening open as after long use.
    public void Gape(nint actor, Spot which, double now)
    {
        Keep(actor, now);
        gape = (actor, which);
    }

    internal (nint, Spot)? TakeGape()
    {
        var g = gape;
        gape = null;
        return g;
    }

    /// An impact on <paramref name="actor"/> as a 1 m/s thrust from in front would give, jiggle and body react together.
    public static void Impulse(BodyReactions reactions, nint actor, bool taken)
    {
        if (!BodyReactions.Root(actor, out _, out var turn, out _)) return;
        reactions.Tests.Keep(actor, reactions.Now);
        var run = reactions.RunOf(actor, reactions.Now);
        // Into the body from in front (the way a thrust into the pussy goes), or out of it for the giver's side.
        var way = Vector3.Transform(-Vector3.UnitZ, turn);
        reactions.JiggleImpact(actor, taken, way, 1f);
        reactions.ReactImpact(actor, run, taken, taken ? way : -way, 1f);
    }

    internal void Tick(BodyReactions reactions, BodyPipeline pipeline)
    {
        if (Actor == 0) return;
        var now = reactions.Now;
        if (now >= until)
        {
            Clear();
            return;
        }
        pipeline.Want(Actor);
        // A run stays alive while it's tested, so an impulse can settle.
        if (reactions.Runs.TryGetValue(Actor, out var run)) run.Seen = now;
    }
}
