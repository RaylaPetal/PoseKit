using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Ape;
using Ape.Game;

namespace PoseKit.Body.ApeBridge;

/// <summary>
/// The bodies APE follows for PoseKit (dps-rest-hands): a <see cref="LiveBody"/> per character somebody asked for this
/// frame, read and re-read in the background by APE itself, and each one's measured shape. Framework thread only.
/// </summary>
/// <remarks>APE (GPL-3.0, the <c>Ape</c> submodule) reads a character's whole surface, clothes included, which
/// <see cref="Reading.BodyRegistry"/> doesn't keep; so a followed body is read twice, and only while it is wanted: a
/// body nobody asked for in two seconds is let go with all it kept (1 to 14 MB).</remarks>
public sealed class ApeBodies
{
    private const long KeepMs = 2000;
    /// Failed reads logged before this body is left alone for the session.
    private const int FailuresMost = 3;

    private sealed class Followed
    {
        public required LiveBody Live;
        public long WantedAt;
        public bool Good;
        public CharacterBody? ShapeOf;
        public BodyShape? Shape;
        public Task<BodyShape>? Measuring;
        public string? Said;
    }

    private CharacterCapture? capture;
    private readonly Dictionary<nint, Followed> bodies = [];
    private readonly List<nint> gone = [];
    private int failures;

    /// Off for the session: APE threw too often to go on asking.
    public bool Broken => failures >= FailuresMost;

    /// Asked each frame by whoever needs this character's body; the first ask starts the read.
    public void Want(nint actor)
    {
        if (actor == 0 || Broken) return;
        if (!bodies.TryGetValue(actor, out var followed))
        {
            try
            {
                capture ??= new CharacterCapture(Plugin.PluginInterface, Plugin.DataManager, Plugin.Log);
                bodies[actor] = followed = new Followed { Live = new LiveBody(capture) };
            }
            catch (Exception e)
            {
                Failed("following a body", e);
                return;
            }
        }
        followed.WantedAt = Environment.TickCount64;
    }

    /// Once a frame, before anything reads a body: every followed pose brought up to this frame.
    public void Tick()
    {
        if (bodies.Count == 0) return;
        var now = Environment.TickCount64;
        foreach (var (actor, followed) in bodies)
        {
            if (now - followed.WantedAt > KeepMs || !Dps.DpsState.Alive(actor))
            {
                gone.Add(actor);
                continue;
            }
            try
            {
                followed.Good = followed.Live.Update(actor);
                if (followed.Live.Failure is { } why && why != followed.Said)
                {
                    followed.Said = why;
                    Plugin.Log.Warning($"[body] APE couldn't read a body: {why}");
                }
                Measure(followed);
            }
            catch (Exception e)
            {
                followed.Good = false;
                Failed("reading a body", e);
            }
        }
        foreach (var actor in gone) bodies.Remove(actor);
        gone.Clear();
        if (Broken) bodies.Clear();
    }

    private static void Measure(Followed followed)
    {
        var body = followed.Live.Body;
        if (body == null) return;
        if (!ReferenceEquals(body, followed.ShapeOf))
        {
            // Read anew (other clothes, another race): the old shape belonged to the old body.
            (followed.ShapeOf, followed.Shape) = (body, null);
            followed.Measuring = Task.Run(body.Shape);
        }
        if (followed.Measuring is not { IsCompleted: true } done) return;
        followed.Measuring = null;
        if (done.IsCompletedSuccessfully) followed.Shape = done.Result;
        else Plugin.Log.Warning($"[body] APE couldn't measure a body: {done.Exception?.GetBaseException().Message}");
    }

    /// This frame's body of a followed character: null while it isn't read yet, isn't drawn or isn't a person.
    public LiveBody? Of(nint actor) => bodies.TryGetValue(actor, out var followed) && followed.Good ? followed.Live : null;

    /// The character's measured build, once it is there.
    public BodyShape? ShapeOf(nint actor) => bodies.TryGetValue(actor, out var followed) && followed.Good ? followed.Shape : null;

    /// What Update can't notice (a model file overwritten in place, a race file's mod): every body read again.
    public void ReadAgain()
    {
        foreach (var followed in bodies.Values) followed.Live.ReadAgain();
    }

    public void Clear() => bodies.Clear();

    private void Failed(string doing, Exception e)
    {
        failures++;
        Plugin.Log.Warning(e, $"[body] APE failed {doing} ({failures} of {FailuresMost}{(Broken ? "; off until the plugin reloads" : "")})");
    }

    /// The places a free hand rests on in a DPS, S&amp;G's DpsRestNames: 0 is off.
    public static readonly string[] RestNames = ["Off", "Hips", "Thighs", "Butt", "Breasts"];

    /// <summary>
    /// Where on a body a hand rests (its own left or right), S&amp;G's DpsRestSpot: the side of the hips, the outside of a
    /// thigh a third of the way down, the round of a cheek, the front of a breast. Null: not measured on this body.
    /// </summary>
    public static BodySpot? RestSpot(BodyShape shape, int where, bool left) => where switch
    {
        1 => shape.Hips is { } hips ? left ? hips.Left : hips.Right : null,
        2 => shape.Limbs.FirstOrDefault(l => l.Area == BodyArea.Thigh && l.Side == (left ? BodySide.Left : BodySide.Right)) is { Cuts.Length: > 0 } thigh
            ? left ? thigh.Cuts[thigh.Cuts.Length / 3].Left : thigh.Cuts[thigh.Cuts.Length / 3].Right
            : null,
        3 => shape.Butt(left)?.Front,
        4 => shape.Breast(left)?.Front,
        _ => null,
    };

    /// A spot as the body is posed this frame, in the world: where it is and the way the skin faces there.
    public static (Vector3 At, Vector3 Facing) World(LiveBody live, BodySpot spot)
    {
        var (at, facing) = spot.At(live.Pose.Bones);
        return (Vector3.Transform(at, live.Pose.World), Vector3.Normalize(Vector3.TransformNormal(facing, live.Pose.World)));
    }
}
