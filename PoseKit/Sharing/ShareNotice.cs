namespace PoseKit.Sharing;

using System;

/// <summary>
/// The one-time question before a player's first direct connection: connecting directly shows the partner their IP
/// address. The share window draws it; agreeing is remembered in Configuration, and until then nothing connects.
/// </summary>
public sealed class ShareNotice(Configuration configuration)
{
    public const string Text =
        "Sending a mod connects your PC directly to your partner's, with no server in between. " +
        "That means your partner's PC sees your IP address, as theirs is seen by yours. " +
        "PoseKit asks this once.";

    private Action? onAgree;
    private Action? onRefuse;

    /// A question is waiting for the player.
    public bool Pending => onAgree != null;

    /// Runs <paramref name="agree"/> at once if the player agreed before; otherwise asks first.
    public void Require(Action agree, Action refuse)
    {
        if (configuration.AcceptedDirectConnectNotice)
        {
            agree();
            return;
        }
        // A newer request replaces an unanswered one, which counts as refused.
        var previous = onRefuse;
        onAgree = agree;
        onRefuse = refuse;
        previous?.Invoke();
    }

    public void Agree()
    {
        var agree = onAgree;
        Clear();
        configuration.AcceptedDirectConnectNotice = true;
        configuration.Save();
        agree?.Invoke();
    }

    public void Refuse()
    {
        var refuse = onRefuse;
        Clear();
        refuse?.Invoke();
    }

    /// Drops an unanswered question without running either side (the share it was for has ended).
    public void Clear()
    {
        onAgree = null;
        onRefuse = null;
    }
}
