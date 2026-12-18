#if DEBUG
using System;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace PoseKit.Body.Dps;

/// <summary>Debug: what the soft shaft's swing and its bend off bodies do, frame by frame for a few seconds, into
/// soft_log.txt in the plugin's config folder (S&amp;G's soft and bend logs in one).</summary>
public sealed unsafe partial class PenisSoft
{
    private StringBuilder? log;
    private double logUntil;
    private nint logWho;

    /// What the last recording came to, for the panel.
    public string LogNote { get; private set; } = "";

    public void StartLog(nint who, float seconds)
    {
        if (log != null) return;
        logWho = who;
        logUntil = clock.Elapsed.TotalSeconds + seconds;
        log = new StringBuilder("soft log - own/others: what it's kept off; bend: each joint's, degrees; dirs: each stretch's way / how fast it turns\n");
        LogNote = "Recording...";
    }

    private static string N(float v) => v.ToString("0.####", CultureInfo.InvariantCulture);
    private static string V(Vector3 v) => $"[{N(v.X)},{N(v.Y)},{N(v.Z)}]";

    partial void LogSwingLine(Body body, State s, float eased, float dt, float free, bool physics, int own, Vector3[] posed, Vector3 shove, float hang, float stiff)
    {
        if (log == null || body.Actor != logWho || log.Length > 2_000_000) return;
        log.Append($"dt={N(dt)}/{N(tookReal)} soft={N(eased)} free={N(free)} phys={(physics ? 1 : 0)} | hips={V(s.HipsSpeed)} {V(s.Accel)}")
            .Append($" | shove={V(shove)} hang={N(hang)} stiff={N(stiff)} | own={own} others={obstacles.Count - own} | base={V(posed[0])} straight={V(posed[5])} | bend=");
        for (var k = 0; k < 5; k++) log.Append(N(2f * MathF.Acos(Math.Clamp(MathF.Abs(s.Bend[k].W), 0f, 1f)) * 180f / MathF.PI)).Append(' ');
        log.Append("| dirs=");
        for (var k = 0; k < 5; k++) log.Append(V(s.Dir[k])).Append('/').Append(N(s.Spin[k].Length())).Append(' ');
        log.Append('\n');
    }

    partial void LogEndOfFrame()
    {
        if (log == null || clock.Elapsed.TotalSeconds < logUntil) return;
        var path = Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "soft_log.txt");
        try
        {
            File.WriteAllText(path, log.ToString());
            LogNote = $"Recorded {log.Length / 1024} KB in {path}";
        }
        catch (Exception ex)
        {
            LogNote = $"The recording couldn't be saved: {ex.Message}";
        }
        log = null;
    }
}
#endif
