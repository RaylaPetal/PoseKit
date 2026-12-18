#if DEBUG
using System;
using System.Numerics;

namespace PoseKit.Body;

/// <summary>
/// "/posekit standintest" and "/posekit fluidtest [rrggbb]": one stand-in from the pool (<see cref="StandIns"/>) drawing a
/// ring of eight blobs round the player and one rope waving above them, or every blob and tube in a grid, in plain skin or
/// in the fluid material of a colour. A new colour is a new stand-in; the old one goes.
/// </summary>
public sealed unsafe class StandInTest : IBoneWriter, IDisposable
{
    public enum Show { Ring, All }

    private const float RingScale = 6f;
    private const float GridScale = 3f;
    private const float RingRadius = 0.7f;
    private const float RingHeight = 1.3f;
    private const float SecondsPerTurn = 4f;

    private readonly StandIns pool;
    private string? key;
    private Vector3? colour;

    public StandInTest(BoneStage stage, StandIns pool)
    {
        this.pool = pool;
        stage.Add(this);
    }

    public bool Active => key != null;
    public bool Exists => key != null;
    public Show Showing { get; set; } = Show.Ring;
    public string Status => key == null ? "none" : pool.Find(key)?.Status ?? "wanted";
    public string LoadedFiles => key == null ? "" : pool.Find(key)?.LoadedFiles ?? "";
    public string ModelsWritten => pool.ModelsWritten;

    public bool WriteModels() => pool.WriteModels();

    public void Command()
    {
        if (Exists)
        {
            Remove("test ended");
            Print("Stand-in test off.");
            return;
        }
        Create();
    }

    /// The blobs in the fluid material of that colour; again with another colour while it's on gives them that one; with
    /// none it ends.
    public void FluidCommand(Vector3? wanted)
    {
        if (Exists && (wanted == null || colour == null))
        {
            Command();
            return;
        }
        if (Exists) Remove("new colour");
        colour = wanted ?? new Vector3(0.93f, 0.93f, 0.90f);
        Create();
    }

    public void Create()
    {
        if (Exists) return;
        key = colour is { } c ? $"test {c.X:0.###} {c.Y:0.###} {c.Z:0.###}" : "test";
        pool.Get(key, colour);
        Print(colour == null
            ? "Stand-in test on: eight blobs should circle you under a waving rope. Run it again to stop."
            : "Fluid test on: the same in the colour, wet and a little see-through. \"/posekit fluidtest rrggbb\" changes it, \"/posekit fluidtest\" stops.");
    }

    /// Framework thread: keeps the stand-in asked for.
    public void Tick()
    {
        if (key != null && pool.Get(key, colour) == null) Remove("no stand-in free");
    }

    public void BeforeDraw()
    {
        if (key == null || pool.Find(key) is not { Ready: true } s) return;
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return;
        var body = Body.ForReading(me.Address);
        if (body == null) return;
        var centre = body.RootAt + new Vector3(0, RingHeight * body.Size, 0);
        if (!s.Begin(pool, centre, 2f, colour == null ? 1f : 0.6f)) return;
        var time = Environment.TickCount64 / 1000f;
        if (Showing == Show.All)
        {
            // A grid in front of the player: the blobs 10 across, rows upward, 6 cm apart; the tubes in a row above them.
            for (var b = 0; b < StandIns.Blobs; b++)
                s.Blob(b, centre + Vector3.Transform(new Vector3((b % 10 - 4.5f) * 0.06f, b / 10 * 0.06f - 0.3f, 0.5f), body.RootTurn), Quaternion.Identity, new Vector3(GridScale));
            for (var t = 0; t < StandIns.Tubes; t++)
                for (var k = 0; k < StandIns.TubePoints; k++)
                    s.Tube(t, k, centre + Vector3.Transform(new Vector3((t - 3.5f) * 0.08f, 0.2f + k * StandIns.TubeSpacing * GridScale, 0.5f), body.RootTurn),
                        Bones.FromTo(Vector3.UnitZ, Vector3.UnitY), GridScale);
        }
        else
        {
            for (var b = 0; b < 8; b++)
            {
                var angle = 2 * MathF.PI * (b / 8f + time / SecondsPerTurn);
                var at = centre + new Vector3(MathF.Cos(angle) * RingRadius, MathF.Sin(time * 2 + b) * 0.1f, MathF.Sin(angle) * RingRadius);
                // Every other one stretched along its way, as a drop in flight is.
                var way = new Vector3(-MathF.Sin(angle), 0, MathF.Cos(angle));
                s.Blob(b, at, Bones.FromTo(Vector3.UnitY, way), b % 2 == 0 ? new Vector3(RingScale) : new Vector3(RingScale * 0.6f, RingScale * 2f, RingScale * 0.6f));
            }
            // One rope above the player, its five points on a wave.
            var points = new Vector3[StandIns.TubePoints];
            for (var k = 0; k < points.Length; k++)
                points[k] = centre + new Vector3((k - 2) * 0.08f, 0.45f + MathF.Sin(time * 3 + k * 0.9f) * 0.05f, 0);
            for (var k = 0; k < points.Length; k++)
            {
                var along = Bones.SafeNormal(points[Math.Min(k + 1, points.Length - 1)] - points[Math.Max(k - 1, 0)], Vector3.UnitZ);
                s.Tube(0, k, points[k], RopeTurn(along, Vector3.UnitY), 4f);
            }
        }
        s.End();
    }

    /// A rope bone's turn: z along the rope, y as near <paramref name="up"/> as that allows.
    internal static Quaternion RopeTurn(Vector3 along, Vector3 up)
    {
        up -= along * Vector3.Dot(up, along);
        if (up.LengthSquared() < 1e-6f) up = Vector3.Cross(along, Vector3.UnitX);
        up = Vector3.Normalize(up);
        var across = Vector3.Cross(up, along);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(across.X, across.Y, across.Z, 0, up.X, up.Y, up.Z, 0, along.X, along.Y, along.Z, 0, 0, 0, 0, 1));
    }

    public void AfterDraw() { }

    public void Remove(string why)
    {
        if (key == null) return;
        pool.Remove(key, why);
        key = null;
        colour = null;
    }

    public void Dispose() => Remove("unload");

    private static void Print(string message) => Plugin.ChatGui.Print($"[PoseKit] {message}");
}
#endif
