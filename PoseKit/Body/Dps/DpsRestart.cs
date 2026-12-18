using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.Havok.Animation.Playback.Control.Default;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body.Dps;

/// <summary>
/// Both in a DPS started over together, on this screen (S&amp;G's WatchDpsStarts): as it kicks in, whichever spot, and half
/// a second after either is redrawn (a sync service, Glamourer), whose animation began again on its own. A pair gone for
/// under 2 s, or switching spot, isn't new.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public sealed unsafe class DpsRestart(DpsState state, DpsLineUp lineUp) : IBodyWriter
{
    private const double GoneIsNew = 2, RedrawWait = 0.5;

    private readonly Dictionary<(nint From, nint On), double> wereOn = [];
    private readonly Dictionary<nint, (nint Draw, double Seen)> draws = [];
    private readonly Dictionary<nint, double> redrawn = [];
    private readonly HashSet<nint> restarting = [];

    /// Every framework tick, once the links are made.
    public void Tick()
    {
        if (state.Links.Count == 0 && wereOn.Count == 0 && draws.Count == 0 && redrawn.Count == 0) return;
        var at = Environment.TickCount64 / 1000.0;
        var pairs = new HashSet<(nint From, nint On)>();
        var fresh = new List<nint>();
        foreach (var link in state.Links)
        {
            if (!pairs.Add((link.Giver, link.Receiver))) continue;
            var seen = wereOn.TryGetValue((link.Giver, link.Receiver), out var last) && at - last < GoneIsNew;
            wereOn[(link.Giver, link.Receiver)] = at;
            if (seen) continue;
            fresh.Add(link.Giver);
            // Into this player's mouth: their target dropped, or the game turns the head to it and the lips with it.
            if (link.Spot == Spot.Mouth && link.Receiver == Plugin.ObjectTable.LocalPlayer?.Address) Plugin.TargetManager.Target = null;
        }
        foreach (var gone in wereOn.Where(e => at - e.Value >= GoneIsNew).Select(e => e.Key).ToList()) wereOn.Remove(gone);
        foreach (var (from, on) in pairs)
            foreach (var actor in new[] { from, on })
            {
                if (!DpsState.Alive(actor)) continue;
                var draw = (nint)((GameObject*)actor)->DrawObject;
                if (draw == 0) continue; // Mid redraw: the old one kept till the new one's there.
                if (draws.TryGetValue(actor, out var was) && was.Draw != draw && at - was.Seen < GoneIsNew) redrawn[actor] = at + RedrawWait;
                draws[actor] = (draw, at);
            }
        foreach (var actor in redrawn.Where(e => at >= e.Value).Select(e => e.Key).ToList())
        {
            redrawn.Remove(actor);
            fresh.Add(actor);
        }
        foreach (var gone in draws.Where(e => at - e.Value.Seen >= GoneIsNew).Select(e => e.Key).ToList()) draws.Remove(gone);
        if (fresh.Count == 0 || lineUp.Busy) return;
        foreach (var (from, on) in pairs)
            if (fresh.Contains(from) || fresh.Contains(on))
            {
                restarting.Add(from);
                restarting.Add(on);
            }
    }

    /// The render hook: every animation on them back to its start, what's fading out left as it is.
    public void Write(BodyFrame frame)
    {
        if (restarting.Count == 0) return;
        foreach (var actor in restarting)
        {
            if (!DpsState.Alive(actor)) continue;
            foreach (var pointer in DpsLineUp.AnimationControls(actor))
            {
                var control = (hkaDefaultAnimationControl*)pointer;
                if (control->EaseStatus == hkaDefaultAnimationControl.EaseStatusEnum.EasingOut || control->PlaybackSpeed <= 0) continue;
                control->hkaAnimationControl.LocalTime = 0f;
            }
        }
        restarting.Clear();
    }
}
