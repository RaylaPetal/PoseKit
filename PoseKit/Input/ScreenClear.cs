using System.Linq;

namespace PoseKit.Input;

/// <summary>
/// Whether PoseKit draws anything, for taking pictures. In memory only, and the windows' own open state isn't touched, so
/// coming back needs no bookkeeping. Something new that waits for an answer brings everything back, since invites and
/// offers time out and the player would miss them.
/// </summary>
public sealed class ScreenClear
{
    private object?[] waiting = [];

    public bool Cleared { get; private set; }

    public void Toggle() => Cleared = !Cleared;

    public void Return() => Cleared = false;

    /// Once a frame, with what waits for an answer now, always in the same order and null for nothing. What was already
    /// waiting when the player cleared the screen doesn't bring it back: they saw it.
    public void Update(params object?[] waitingNow)
    {
        if (Cleared && waitingNow.Where((item, i) => item != null && !Equals(item, waiting.ElementAtOrDefault(i))).Any())
            Cleared = false;
        waiting = waitingNow;
    }
}
