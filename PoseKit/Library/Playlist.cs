using System;
using System.Collections.Generic;
using System.Linq;

namespace PoseKit.Library;

/// <summary>
/// Animations to play one after the other: each step is an animation for each of two roles, as a mix is. Saved in
/// Configuration. Like a mix, a saved one is replaced rather than changed in place.
/// </summary>
public sealed class Playlist
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<Mix> Steps { get; set; } = [];

    public Playlist Clone() => new() { Id = Id, Name = Name, Steps = Steps.Select(step => step.Clone()).ToList() };

    /// What a step plays, in words: its two animations, or the one when both roles are the same option.
    public static string StepTitle(Mix step)
    {
        var names = step.Roles.Select(role => role.Option).Where(name => name.Length > 0).Distinct().ToList();
        return names.Count == 0 ? "Nothing picked yet" : string.Join(" + ", names);
    }
}

/// <summary>
/// The playlist being played, for this session only: where it is, and which role is this player's. It moves only on
/// the player's Next and Previous; each step plays as a mix does, so a partner is asked for every one of them.
/// </summary>
public sealed class PlaylistRunner(Plugin plugin)
{
    public Playlist? Current { get; private set; }
    public int Index { get; private set; }

    /// This player's role, the same through the whole list.
    public int Own { get; private set; }

    public bool CanGoBack => Current != null && Index > 0;
    public bool CanGoOn => Current != null && Index < Current.Steps.Count - 1;

    public void Start(Playlist playlist, int own, int index = 0)
    {
        if (playlist.Steps.Count == 0) return;
        Current = playlist;
        Own = own;
        Index = Math.Clamp(index, 0, playlist.Steps.Count - 1);
        PlayStep();
    }

    public void Next()
    {
        if (!CanGoOn) return;
        Index++;
        PlayStep();
    }

    public void Previous()
    {
        if (!CanGoBack) return;
        Index--;
        PlayStep();
    }

    /// The step it is on, once more: after a partner's "no", or to start it over.
    public void Replay()
    {
        if (Current != null) PlayStep();
    }

    /// Ends the list and takes back a step the partner hasn't answered yet. The pose that is playing stays.
    public void Stop()
    {
        if (Current is { } playlist && plugin.CoupleRelayOutbox.PendingPresetName?.StartsWith(StepName(playlist, Index), StringComparison.Ordinal) == true)
            plugin.CoupleRelayOutbox.Cancel();
        Current = null;
    }

    /// The name a step goes by in chat and in the partner's offer.
    private static string StepName(Playlist playlist, int index) => $"{playlist.Name} {index + 1}/{playlist.Steps.Count}";

    private void PlayStep()
    {
        if (Current is not { } playlist) return;
        var step = playlist.Steps[Index].Clone();
        step.Name = StepName(playlist, Index);
        Mixes.Play(plugin, step, Own);
    }
}
