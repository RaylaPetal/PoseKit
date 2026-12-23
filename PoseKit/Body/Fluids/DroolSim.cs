using System;
using System.Numerics;

namespace PoseKit.Body.Fluids;

/// <summary>
/// One face's drool: a single thin strand that grows from where it's attached, swings with the head, pinches just above
/// its end and lets a bead go, which falls and leaves a small wet spot; then the next strand. Stepped 120 times a second
/// whatever the frame rate. Pure.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Drool.cs, every constant kept.</remarks>
public sealed class DroolSim
{
    public const int Drops = 16, Points = 8;
    private const float FilmSpeed = 1.4f;

    public sealed class Drop
    {
        public bool On, Down;
        public Vector3 At, Speed;
        public float Size, Floor;
        public double Since;
    }

    /// The strand: each point as an offset from where it's attached.
    public readonly Vector3[] Offsets = new Vector3[Points];
    private readonly Vector3[] bend = new Vector3[Points], bendRate = new Vector3[Points];
    public readonly Drop[] Falling = MakeDrops();
    public bool StrandOn;
    private float seg, mass, snapAt, pinch, width, lifetime;
    private double start, brokeAt = -1;
    private double lastAt, nextStrand, simAt;
    private Vector3 anchor, velocity, stepAnchor;
    private readonly Random random;

    /// The floor under it, looked up by whoever draws it (twice a second is plenty).
    public float Floor = float.NaN;
    public double FloorAt;

    public DroolSim(double now, Vector3 tip, Random random)
    {
        this.random = random;
        nextStrand = now + .3;
        simAt = lastAt = now;
        anchor = stepAnchor = tip;
    }

    private static Drop[] MakeDrops()
    {
        var all = new Drop[Drops];
        for (var i = 0; i < all.Length; i++) all[i] = new Drop();
        return all;
    }

    /// Nothing left of it: no strand and no bead.
    public bool Empty => !StrandOn && Array.TrueForAll(Falling, d => !d.On);

    // At the lip a broad attachment, then a thinning thread and a narrow neck just above the bead. After it lets go the
    // rest draws back to where it's attached.
    public float Radius(int k, double now)
    {
        var growth = Math.Clamp((float)(now - start) / .32f, .06f, 1f);
        var recoil = brokeAt < 0 ? 0f : Math.Clamp((float)(now - brokeAt) / .23f, 0, 1);
        var length = Math.Clamp(seg * (Points - 1) / snapAt, 0, 1);
        var body = 1.08f - .28f * length;
        var scale = k switch
        {
            0 => 1f,
            1 => .5f + .5f * body,
            Points - 3 => body * (1f - .27f * pinch),
            Points - 2 => body * (1f - .96f * pinch),
            Points - 1 => brokeAt >= 0 ? .18f : EndScale,
            _ => body,
        };
        return MathF.Max(.001f, width * growth * scale * (1 - recoil * recoil));
    }

    private float EndScale => .74f + .26f * mass;

    private void StartStrand(double time, float size)
    {
        StrandOn = true;
        start = time;
        brokeAt = -1;
        pinch = 0;
        lifetime = (6f + 2f * random.NextSingle()) / FilmSpeed;
        snapAt = (.034f + .022f * random.NextSingle()) * size;
        width = .95f + .12f * random.NextSingle();
        Array.Clear(Offsets);
        Array.Clear(bend);
        Array.Clear(bendRate);
        nextStrand = double.PositiveInfinity;
    }

    private void Stretch(double elapsed, float size)
    {
        var age = Math.Clamp((float)elapsed / lifetime, 0f, 1f);
        var t = Math.Clamp((age - .025f) / .975f, 0f, 1f);
        var extension = .74f * (1f - (1f - t) * (1f - t) * (1f - t)) + .26f * t * t * t * t;
        var first = .00105f * size;
        seg = (first + (snapAt - first) * extension) / (Points - 1);
        mass = MathF.Min(1f, .04f + 2.4f * age);
        pinch = MathF.Max(0f, 1f - (1f - age) / .08f);
    }

    // In a frame that moves with the attachment, gravity still down: the attachment's speed is smoothed, and how hard
    // it may pull on the film is limited.
    private Vector3 Load(Vector3 at, float size, float dt)
    {
        var speed = (at - stepAnchor) / dt;
        stepAnchor = at;
        var limit = 1.5f * size;
        if (speed.LengthSquared() > limit * limit) speed = Vector3.Normalize(speed) * limit;
        var change = (speed - velocity) * (1f - MathF.Exp(-dt * 24f));
        velocity += change;
        var load = (change / dt + 1.5f * velocity) / (9.81f * size);
        var side = new Vector3(load.X, 0, load.Z);
        var target = -.32f * side / MathF.Sqrt(.64f + side.LengthSquared());
        target.Y = .045f * MathF.Tanh(load.Y);
        return target;
    }

    // Damped slopes keep the film in one piece; the heavier end answers later. Moving up and down changes its length a
    // little and can't turn it over.
    private void Bend(Vector3 load, float clearance, float dt)
    {
        for (var i = 1; i < Points; i++)
        {
            var t = i / (Points - 1f);
            var frequency = 32f - 15f * t * mass;
            var target = brokeAt >= 0 ? Vector3.Zero : load * (.52f + .48f * t);
            bendRate[i] += ((target - bend[i]) * frequency * frequency - 1.65f * frequency * bendRate[i]) * dt;
            var b = bend[i] += bendRate[i] * dt;
            var direction = Vector3.Normalize(new Vector3(b.X, -1, b.Z));
            var next = Offsets[i - 1] + direction * (seg * (1f + b.Y));
            next.Y = MathF.Max(next.Y, -clearance);
            Offsets[i] = next;
        }
    }

    /// A frame on. <paramref name="stopping"/>: no new strand, and the one out pinches off within a second.
    public void Advance(double now, bool stopping, Vector3 tip, float size)
    {
        const double step = 1.0 / 120;
        const float dt = (float)step;
        var elapsed = now - lastAt;
        if (elapsed > .12 || Vector3.DistanceSquared(tip, anchor) > .25f * size * size)
        {
            // A redraw or a teleport mustn't stretch a strand across the scene.
            StrandOn = false;
            stepAnchor = tip;
            velocity = Vector3.Zero;
            simAt = now;
            nextStrand = now + .18;
        }
        while (simAt + step <= now)
        {
            var time = simAt += step;
            var fraction = (float)Math.Clamp((time - lastAt) / Math.Max(elapsed, .00001), 0, 1);
            var at = Vector3.Lerp(anchor, tip, fraction);
            var load = Load(at, size, dt);
            if (!stopping && time >= nextStrand) StartStrand(time, size);
            foreach (var d in Falling)
            {
                if (!d.On) continue;
                if (d.Down)
                {
                    if (time - d.Since > 1.4) d.On = false;
                    continue;
                }
                d.Speed.Y -= 9.81f * dt;
                d.At += d.Speed * dt;
                if (d.At.Y <= d.Floor + .001f)
                {
                    d.Down = true;
                    d.Since = time;
                    d.At.Y = d.Floor + .0012f;
                }
                else if (time - d.Since > 4) d.On = false;
            }
            if (!StrandOn) continue;
            if (brokeAt >= 0)
            {
                if (time - brokeAt >= .23)
                {
                    StrandOn = false;
                    continue;
                }
                seg *= .87f;
            }
            else Stretch(time - start, size);
            if (stopping) pinch = MathF.Max(pinch, Math.Clamp((float)(time - start), 0, 1));
            var previous = Offsets[^1];
            Bend(load, MathF.Max(0, at.Y - (float.IsFinite(Floor) ? Floor : at.Y - 2f) - .001f), dt);
            if (brokeAt >= 0 || pinch < 1) continue;
            brokeAt = time;
            nextStrand = time + .25;
            var end = Offsets[^1];
            var speed = velocity * .35f + (end - previous) / dt;
            if (speed.LengthSquared() > .36f * size * size) speed = Vector3.Normalize(speed) * (.6f * size);
            var drop = Array.Find(Falling, d => !d.On);
            if (drop == null) continue;
            drop.On = true;
            drop.Down = false;
            drop.Speed = speed - .055f * Vector3.UnitY;
            var endScale = EndScale * size * width;
            drop.Size = .508f * endScale;
            var along = end - Offsets[^2];
            drop.At = at + end + (along.LengthSquared() > 1e-12f ? Vector3.Normalize(along) : -Vector3.UnitY) * (.00165f * endScale);
            drop.Floor = float.IsFinite(Floor) ? Floor : at.Y - 2f;
            drop.Since = time;
        }
        lastAt = now;
        anchor = tip;
    }
}
