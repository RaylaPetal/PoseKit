#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;

namespace PoseKit.Sync;

/// <summary>
/// Debug builds only: the tell-transport go/no-go (task 1.1). Measures how long sync services (Lightless, Mare) take to
/// deliver a SimpleHeels tag change, and whether a full-size outbox arrives intact. Each client publishes
/// `PoseKitProbe = n|unix ms|echo|length|padding`. Send bumps n; a client that sees another's n change logs the one-way
/// delay (clock-dependent) and echoes n back, so the sender also gets a round trip on its own clock. A jump of more
/// than 1 in n means updates were merged. "Send 600" pads the value to <see cref="LongLength"/> characters with a known
/// pattern, and the receiver checks length and content.
/// </summary>
public sealed class TagLatencyProbe : IDisposable
{
    public const string Key = "PoseKitProbe";
    /// The outbox bound the change proposes.
    public const int LongLength = 600;
    private const string Pattern = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ;|\\:";

    private readonly SimpleHeelsTags tags;
    private readonly Dictionary<int, DateTime> pending = new();
    private readonly Dictionary<string, (int N, int Echo)> seen = new(StringComparer.OrdinalIgnoreCase);
    private int n;
    private int echo;
    private int padTo;
    private DateTime nextScan = DateTime.MinValue;

    public TagLatencyProbe(SimpleHeelsTags tags)
    {
        this.tags = tags;
        Plugin.Framework.Update += OnUpdate;
    }

    public bool Enabled { get; private set; }
    public List<string> Log { get; } = new();
    public List<double> OneWayMs { get; } = new();
    public List<double> RoundTripMs { get; } = new();
    public int LongIntact { get; private set; }
    public int LongBroken { get; private set; }
    public int Merged { get; private set; }

    public void Dispose()
    {
        Plugin.Framework.Update -= OnUpdate;
        if (Enabled) tags.Write(Key, null);
    }

    public void SetEnabled(bool on)
    {
        Enabled = on;
        if (on) Write();
        else tags.Write(Key, null);
        seen.Clear();
    }

    public void Send() => Send(0);

    /// A value padded to the full outbox size, to see whether the sync service carries it unchanged.
    public void SendLong() => Send(LongLength);

    /// Two writes 300 ms apart, to see whether the sync service delivers both or merges them into the last.
    public void SendBurst()
    {
        Send();
        Plugin.Framework.RunOnTick(Send, TimeSpan.FromMilliseconds(300));
    }

    public void Clear()
    {
        Log.Clear();
        OneWayMs.Clear();
        RoundTripMs.Clear();
        LongIntact = LongBroken = Merged = 0;
    }

    public static string Summary(List<double> values)
    {
        if (values.Count == 0) return "no samples";
        var sorted = values.OrderBy(v => v).ToList();
        return $"{values.Count} samples, median {sorted[sorted.Count / 2]:0} ms, max {sorted[^1]:0} ms";
    }

    private void Send(int length)
    {
        n++;
        padTo = length;
        pending[n] = DateTime.UtcNow;
        Write();
        Add(length > 0 ? $"sent #{n} ({length} chars)" : $"sent #{n}");
    }

    private void Write()
    {
        var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var head = string.Create(CultureInfo.InvariantCulture, $"{n}|{ms}|{echo}|{padTo}|");
        tags.Write(Key, padTo > head.Length ? head + Padding(padTo - head.Length) : head);
    }

    private static string Padding(int count)
    {
        var sb = new StringBuilder(count);
        for (var i = 0; i < count; i++) sb.Append(Pattern[i % Pattern.Length]);
        return sb.ToString();
    }

    private void OnUpdate(IFramework framework)
    {
        if (!Enabled || DateTime.UtcNow < nextScan || Plugin.ObjectTable.LocalPlayer is not { } me) return;
        nextScan = DateTime.UtcNow + TimeSpan.FromMilliseconds(50);
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
            if (tags.Read(pc.ObjectIndex, Key) is not { } value) continue;
            var parts = value.Split('|', 5);
            if (parts.Length != 5
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var theirN)
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var theirMs)
                || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var theirEcho)
                || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var declared)) continue;
            var who = pc.Name.TextValue;
            var first = !seen.TryGetValue(who, out var last);
            seen[who] = (theirN, theirEcho);
            if (first)
            {
                Add($"{who}: baseline #{theirN}");
                continue;
            }
            if (theirN != last.N)
            {
                var oneWay = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - theirMs;
                OneWayMs.Add(oneWay);
                var merged = theirN - last.N > 1 ? $" (MERGED: skipped {theirN - last.N - 1})" : "";
                if (merged.Length > 0) Merged++;
                var size = "";
                if (declared > 0)
                {
                    var intact = value.Length == declared && parts[4] == Padding(declared - (value.Length - parts[4].Length));
                    if (intact) LongIntact++;
                    else LongBroken++;
                    size = intact ? $", {value.Length} chars intact" : $", BROKEN: {value.Length} of {declared} chars";
                }
                Add($"{who}: got #{theirN}, one-way {oneWay} ms{merged}{size}");
                echo = theirN;
                padTo = 0;
                Write();
            }
            if (theirEcho != last.Echo && pending.Remove(theirEcho, out var at))
            {
                var rtt = (DateTime.UtcNow - at).TotalMilliseconds;
                RoundTripMs.Add(rtt);
                Add($"{who}: echoed #{theirEcho}, round trip {rtt:0} ms");
            }
        }
    }

    private void Add(string line)
    {
        Log.Add($"{DateTime.Now:HH:mm:ss.fff} {line}");
        if (Log.Count > 200) Log.RemoveAt(0);
        Plugin.Log.Information($"[PoseKit probe] {line}");
    }
}
#endif
