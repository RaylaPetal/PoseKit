using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Buttplug.Client;
using Buttplug.Core;
using Buttplug.Core.Messages;

namespace PoseKit.Toys;

/// <summary>
/// The connection to the player's real toys through Intiface Central (the Buttplug protocol, a WebSocket on this PC), on
/// a thread of its own: connect, scan, send each toy the latest level and never a backlog, retry quietly, and stop every
/// toy when asked, when the game goes quiet and on the way out. Nothing here runs on the game's threads and nothing
/// throws back into the game.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ToyLink.cs, its formatting kept so it
/// can be compared. Uses Buttplug C# (BSD-3-Clause, in the notices).</remarks>
public sealed class ToyLink : IDisposable {
    public const string NotRunning = "Not connected - is Intiface Central running with its server started?";
    private const string ClientName = "PoseKit";

    /// <summary>A toy with something to drive: its name (what unticking and routes are kept by), the name to show, how
    /// many motors, whether it's a stroker (a position motor), whether a level drives any of its motors and whether one
    /// besides a stroker's.</summary>
    public readonly record struct Device(string Name, string Shown, int Motors, bool Strokes, bool LevelMotors, bool OtherMotors);

    public readonly string Url;
    public volatile string Status = "Connecting...";
    public volatile Device[] Devices = Array.Empty<Device>();
    public bool Connected => connected;
    /// <summary>Its loop has ended (closed, or never started: a bad address) - a new link can take over.</summary>
    public bool Closed => loop.IsCompleted;

    private readonly Action<string> log;
    private readonly ToyMixer mixer = new();
    private readonly Dictionary<uint, Toy> toys = new();   // (by device index - the loop's only)
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource cancel = new();
    private readonly SemaphoreSlim wake = new(0);
    private readonly Task loop;
    private volatile HashSet<string> off;
    private volatile Dictionary<string, ToyRoute> routes;
    private volatile bool connected, closing, stopNow, scanNow, devicesChanged;
    private string lastProblem = string.Empty;

    // (one connection's own: its client dropping says so here - an old client's late word can't end a newer one)
    private sealed class Session { public volatile bool Dropped; }

    // (one toy's sends: its level and its position, each gated on its own - and when it last moved, for how long the next
    // move takes)
    private sealed class Toy {
        public readonly ToyGate Level = new(), Position = new();
        public double MovedAt = double.NegativeInfinity;
        public bool PositionLevel;   // (a level above 0 went to its position motors, no 0 known to have since - stopped once before they stroke)
        public bool Holding = true;  // (stopped, or just found: the stroker stays where it is till something's in again - a stop never moves it)
        public void Owe() { Level.Owe(); Position.Owe(); }
        public void Reset() { Level.Reset(); Position.Reset(); PositionLevel = false; Holding = true; }
    }

    // (what one pass sends one toy: its level, or its position - done once every one of them went through)
    private sealed class Batch {
        public readonly Toy Toy;
        public readonly bool Position, PositionZero;   // (PositionZero: a 0 to its position motors - through, their level's known gone)
        public readonly float Value;
        public readonly List<Task> Sends = new();
        public bool Ok = true;
        public Batch(Toy toy, bool position, float value, bool positionZero = false) { Toy = toy; Position = position; Value = value; PositionZero = positionZero; }
    }

    public ToyLink(string url, Action<string> log, IEnumerable<string>? devicesOff = null, IEnumerable<KeyValuePair<string, ToyRoute>>? toyRoutes = null) {
        Url = url;
        this.log = log;
        off = new HashSet<string>(devicesOff ?? Array.Empty<string>());
        routes = Copy(toyRoutes);
        loop = Task.Run(() => Loop(cancel.Token));
    }

    private double Now => clock.Elapsed.TotalSeconds;

    /// <summary>(The game, every frame) the steady level and how deep it is, 0 to 1 - 0 too: it's what tells the link the
    /// game's still there.</summary>
    public void SetSteady(float level, float depth) { lock(mixer) mixer.SetSteady(level, depth, Now); }

    /// <summary>(The game, every frame) a pair's toy remote on yours, 0 to 1.</summary>
    /// <summary>A short pulse: this level held a moment, faded out by the end.</summary>
    public void Pulse(ToyChannel channel, float level, double seconds, double hold = 0.1) { lock(mixer) mixer.Pulse(channel, level, seconds, Now, hold); }

    public void SetMax(float max) { lock(mixer) mixer.Max = ToyMixer.Clamp01(max); }

    public void SetDevicesOff(IEnumerable<string> names) { off = new HashSet<string>(names); devicesChanged = true; Wake(); }

    public void SetRoutes(IEnumerable<KeyValuePair<string, ToyRoute>> all) { routes = Copy(all); devicesChanged = true; Wake(); }

    private static Dictionary<string, ToyRoute> Copy(IEnumerable<KeyValuePair<string, ToyRoute>>? all) {
        var copy = new Dictionary<string, ToyRoute>();
        foreach(var (name, route) in all ?? Array.Empty<KeyValuePair<string, ToyRoute>>()) copy[name] = route?.Copy() ?? new ToyRoute();
        return copy;
    }

    public void Scan() { scanNow = true; Wake(); }

    /// <summary>Every toy stopped now (the level forgotten - it starts again from what the game sets next).</summary>
    public void StopAll() {
        lock(mixer) mixer.Clear();
        stopNow = true;
        Wake();
    }

    /// <summary>Stopped, disconnected, the loop ended - waiting for that at most this long (0: not at all, it goes on by itself).</summary>
    public void Close(TimeSpan wait) {
        lock(mixer) mixer.Clear();
        closing = true;
        stopNow = true;
        Wake();
        // (not connected: nothing to stop - whatever it's waiting on dropped at once; connected: a moment to stop the
        // toys and say goodbye, then dropped anyway)
        if(!connected) cancel.Cancel();
        else cancel.CancelAfter(TimeSpan.FromSeconds(2));
        if(wait > TimeSpan.Zero) {
            try { loop.Wait(wait); } catch(Exception) { }
            cancel.Cancel();
        }
    }

    public void Dispose() => Close(TimeSpan.FromSeconds(1));

    private void Wake() { try { if(wake.CurrentCount == 0) wake.Release(); } catch(Exception) { } }

    private async Task Loop(CancellationToken token) {
        if(!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("ws" or "wss")) {
            Status = "Not connected - the address should look like ws://127.0.0.1:12345";
            return;
        }
        var wait = 5.0;
        while(!token.IsCancellationRequested && !closing) {
            var client = new ButtplugClient(ClientName);
            var session = new Session();
            EventHandler onDropped = (_, _) => { session.Dropped = true; Wake(); };
            EventHandler<DeviceAddedEventArgs> onAdded = (_, _) => { devicesChanged = true; Wake(); };
            EventHandler<DeviceRemovedEventArgs> onRemoved = (_, _) => { devicesChanged = true; Wake(); };
            client.ServerDisconnect += onDropped;
            client.DeviceAdded += onAdded;
            client.DeviceRemoved += onRemoved;
            var stopped = false;
            try {
                Status = "Connecting...";
                // (a handshake that never answers: given up on all the same)
                using(var timeout = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    await client.ConnectAsync(new ButtplugWebsocketConnector(uri), timeout.Token).WaitAsync(TimeSpan.FromSeconds(5), token);
                }
                connected = true;
                wait = 5;
                lastProblem = string.Empty;
                log($"connected to {Url}");
                toys.Clear();
                devicesChanged = true;
                Status = "Connected";
                await Bounded(() => client.StartScanningAsync(token), 1000, "scan");
                while(!token.IsCancellationRequested && !session.Dropped && client.Connected) {
                    if(stopNow) {
                        stopNow = false;
                        if(await Bounded(() => client.StopAllDevicesAsync(token), 400, "stop all")) {
                            foreach(var toy in toys.Values) toy.Reset();
                            stopped = true;
                            log("stop all sent");
                        } else {
                            stopNow = true;   // (again on the next pass)
                            foreach(var toy in toys.Values) toy.Level.Owe();   // (and a 0 on its way, if the level's 0)
                        }
                    }
                    if(closing && stopped) break;
                    if(!closing) stopped = false;
                    if(scanNow) {
                        scanNow = false;
                        await Bounded(() => client.StopScanningAsync(token), 1000, "stop scanning");
                        await Bounded(() => client.StartScanningAsync(token), 1000, "scan");
                    }
                    // (the toys, which are unticked or their routes changed: everyone gets theirs again - an unticked one its 0)
                    if(devicesChanged) {
                        devicesChanged = false;
                        Devices = Snapshot(client);
                        Status = $"Connected - {Devices.Length} toy{(Devices.Length == 1 ? "" : "s")}";
                        try {
                            var present = new HashSet<uint>(client.Devices.Select(device => device.Index));
                            foreach(var index in toys.Keys.Where(index => !present.Contains(index)).ToList()) toys.Remove(index);
                        } catch(Exception ex) { log($"devices: {ex.GetBaseException().Message}"); }
                        foreach(var toy in toys.Values) toy.Owe();
                    }
                    await Send(client, token);
                    try { await wake.WaitAsync(TimeSpan.FromSeconds(ToyGate.Gap), token); } catch(OperationCanceledException) { }
                }
            } catch(OperationCanceledException) when(token.IsCancellationRequested || closing) {
            } catch(ButtplugHandshakeException ex) {
                Problem("Intiface Central answered but wouldn't connect - it may need updating.", ex);
            } catch(Exception ex) {
                Problem(NotRunning, ex);
            } finally {
                if(connected) {
                    if(!stopped) await Bounded(() => client.StopAllDevicesAsync(CancellationToken.None), 400, "stop all");
                    await Bounded(() => client.DisconnectAsync(), 400, "disconnect");
                    log("disconnected");
                }
                connected = false;
                Devices = Array.Empty<Device>();
                client.ServerDisconnect -= onDropped;
                client.DeviceAdded -= onAdded;
                client.DeviceRemoved -= onRemoved;
                try { client.Dispose(); } catch(Exception) { }
            }
            if(token.IsCancellationRequested || closing) break;
            if(session.Dropped && lastProblem.Length == 0) Status = NotRunning;
            try { await Task.Delay(TimeSpan.FromSeconds(wait), token); } catch(OperationCanceledException) { break; }
            wait = Math.Min(wait * 2, 30);
        }
        Status = "Off";
    }

    /// <summary>Couldn't connect (or lost it): shown in the status, logged once - not again while it's the same.</summary>
    private void Problem(string status, Exception ex) {
        Status = status;
        var said = ex.GetBaseException().Message;
        if(said == lastProblem) return;
        lastProblem = said;
        log($"{status} ({said})");
    }

    /// <summary>A call given this long at most - true: it went through.</summary>
    private async Task<bool> Bounded(Func<Task> call, int ms, string what) {
        try { await call().WaitAsync(TimeSpan.FromMilliseconds(ms)); return true; }
        catch(Exception ex) { log($"{what}: {ex.GetBaseException().Message}"); return false; }
    }

    // (what a level can drive, best first: a motor that does more than one - a stroker's oscillate and position - gets
    // the first it has)
    private static readonly OutputType[] LevelOutputs = { OutputType.Vibrate, OutputType.Oscillate, OutputType.Rotate };

    /// <summary>A toy's motors there's something for: what a level drives it by (if anything), what a position does (if
    /// it's a stroker's - a move over a time if it takes one).</summary>
    private static IEnumerable<(ButtplugClientDeviceFeature Feature, OutputType? Level, OutputType? Position)> Motors(ButtplugClientDevice device) {
        foreach(var feature in device.Features.Values) {
            OutputType? level = null, position = null;
            foreach(var kind in LevelOutputs)
                if(feature.HasOutput(kind)) { level = kind; break; }
            if(feature.HasOutput(OutputType.HwPositionWithDuration)) position = OutputType.HwPositionWithDuration;
            else if(feature.HasOutput(OutputType.Position)) position = OutputType.Position;
            if(level != null || position != null) yield return (feature, level, position);
        }
    }

    private static DeviceOutputCommand Command(OutputType kind, double level) => kind switch {
        OutputType.Oscillate => DeviceOutput.Oscillate.Percent(level),
        OutputType.Rotate => DeviceOutput.Rotate.Percent(level),
        _ => DeviceOutput.Vibrate.Percent(level),
    };

    private static Device[] Snapshot(ButtplugClient client) {
        var list = new List<Device>();
        foreach(var device in client.Devices) {
            var motors = Motors(device).ToList();
            if(motors.Count == 0) continue;
            list.Add(new Device(device.Name, string.IsNullOrWhiteSpace(device.DisplayName) ? device.Name : device.DisplayName, motors.Count,
                motors.Any(motor => motor.Position != null), motors.Any(motor => motor.Level != null), motors.Any(motor => motor.Level != null && motor.Position == null)));
        }
        return list.ToArray();
    }

    /// <summary>Every toy what it takes: its level to its motors, a stroker's depth to its position motors - an unticked
    /// one 0 (once, when the list changed). Each toy's own gates say what's due; one failing doesn't keep the rest from
    /// being tried, and is tried again on the next pass.</summary>
    private async Task Send(ButtplugClient client, CancellationToken token) {
        var skip = off;
        var routed = routes;
        var now = Now;
        var batches = new List<Batch>();
        ButtplugClientDevice[] devices;
        try { devices = client.Devices; } catch(Exception ex) { log($"send: {ex.GetBaseException().Message}"); return; }
        foreach(var device in devices) {
            Batch? batch = null;
            try {
                if(!toys.TryGetValue(device.Index, out var toy)) { toys[device.Index] = toy = new Toy(); toy.Owe(); }
                var unticked = skip.Contains(device.Name);
                var route = routed.TryGetValue(device.Name, out var found) ? found : ToyRoute.All;
                var motors = Motors(device).ToList();
                // (a stroker with nothing a level drives: always strokes)
                var stroking = !unticked && (route.Strokes || !motors.Any(motor => motor.Level != null)) && motors.Any(motor => motor.Position != null);
                float level, depth;
                lock(mixer) {
                    level = unticked ? 0f : mixer.Level(now, route.Impacts, route.Depth);
                    depth = mixer.Depth(now);
                }
                // (its position motors were going at a level: a 0 to them first - they stroke once that's gone through)
                var stopFirst = stroking && toy.PositionLevel;
                if(stopFirst) toy.Level.Owe();
                var levels = motors.Where(motor => motor.Level != null && (!stroking || motor.Position == null || stopFirst)).ToList();
                if(levels.Count > 0 && toy.Level.ShouldSend(level, now)) {
                    // (above 0 to its position motors: noted as it goes - one that times out may have got there)
                    var toPosition = levels.Any(motor => motor.Position != null);
                    var positionValue = stroking ? 0f : level;
                    if(toPosition && positionValue > 0f) toy.PositionLevel = true;
                    batch = new Batch(toy, false, level, toPosition && positionValue <= 0f);
                    batches.Add(batch);
                    foreach(var (feature, kind, position) in levels)
                        batch.Sends.Add(feature.RunOutputAsync(Command(kind!.Value, stroking && position != null ? 0.0 : Math.Clamp(level, 0f, 1f)), token));
                }
                batch = null;
                // (in all the way: 0 - the sleeve down; out: 1. Not scaled by the max intensity)
                var at = Math.Clamp(1f - depth, 0f, 1f);
                if(toy.Holding && depth > 0f) { toy.Holding = false; toy.Position.Owe(); }
                if(stroking && !stopFirst && !toy.Holding && toy.Position.ShouldSend(at, now)) {
                    var ms = (uint)Math.Clamp((now - toy.MovedAt) * 1000, 66, 500);
                    batch = new Batch(toy, true, at);
                    batches.Add(batch);
                    foreach(var (feature, _, position) in motors)
                        if(position != null)
                            batch.Sends.Add(feature.RunOutputAsync(position == OutputType.HwPositionWithDuration ? DeviceOutput.PositionWithDuration.Percent(at, ms) : DeviceOutput.Position.Percent(at), token));
                }
            } catch(Exception ex) {
                if(batch != null) batch.Ok = false;
                log($"send {device.Name}: {ex.GetBaseException().Message}");
            }
        }
        var sends = batches.SelectMany(each => each.Sends).ToArray();
        if(sends.Length > 0) await Bounded(() => Task.WhenAll(sends), 500, "send");
        var done = Now;
        foreach(var each in batches) {
            var gate = each.Position ? each.Toy.Position : each.Toy.Level;
            if(!each.Ok || !each.Sends.All(send => send.IsCompletedSuccessfully)) { gate.Failed(done); continue; }
            gate.Done(each.Value, done);
            if(each.Position) each.Toy.MovedAt = done;
            else if(each.PositionZero) each.Toy.PositionLevel = false;
        }
    }
}

/// <summary>(Settings.ToysRoutes, by the toy's name) what one toy takes of the Toys tab's rows - a toy with none: all of it.</summary>
public sealed class ToyRoute {
    public bool Impacts = true, Depth = true;   // the rows it buzzes with
    public bool Strokes = true;                 // a stroker: its position follows the depth (off: a level, like the others)

    internal static readonly ToyRoute All = new();
    internal ToyRoute Copy() => (ToyRoute)MemberwiseClone();
}
