namespace PoseKit.Sharing;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PoseKit.Pairing;

/// <summary>
/// The partner offering this side a mod: the offer waits for Download or Decline. Download connects directly, receives
/// the package and checks it against the offer's SHA-256. The player then picks the Penumbra folder to put it in, and
/// PoseKit hands it to Penumbra's InstallMod; once Penumbra adds the mod, it is moved into that folder, selected in
/// PoseKit and rescanned so it can be played straight away. When no direct connection comes up within
/// 30 s, the offer turns into the link fallback (Open link / Copy name). One offer at a time; a newer one replaces an
/// unanswered one. State changes on the framework thread only.
/// </summary>
public sealed class ShareInbox : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan FinishedShownFor = TimeSpan.FromSeconds(20);

    public enum Stage { Offered, Connecting, Receiving, ChooseFolder, Installing, Fallback, Finished }

    /// What the share window shows. Immutable; replaced on every change.
    public sealed record Status(ShareOffer Offer, PartnerIdentity Sender, Stage Stage, bool AlreadyInstalled, string? Note, bool Failed);

    private readonly Plugin plugin;
    private readonly ShareNotice notice;
    private readonly string folder;

    private Session? session;
    private long receivedBytes;

    public ShareInbox(Plugin plugin, ShareNotice notice, string configDirectory)
    {
        this.plugin = plugin;
        this.notice = notice;
        folder = Path.Combine(configDirectory, "shares", "in");
        ShareFiles.Clear(folder);
        plugin.PairingListener.ShareOffered += OnOffer;
        plugin.PairingListener.ShareConnectReceived += OnConnectLine;
        plugin.PairingListener.ShareAnswered += OnAnswer;
        plugin.PairingState.Changed += OnPairingChanged;
        plugin.PenumbraIpc.ModAdded += OnModAdded;
    }

    public Status? Current { get; private set; }

    /// Raised on a new offer from the partner, for the alert sound.
    public event Action? OfferArrived;

    public long ReceivedBytes => Interlocked.Read(ref receivedBytes);

    /// An offer is waiting for Download or Decline, or a received mod for its folder.
    public bool NeedsAnswer => session is { Finished: false } s &&
                               (s.Stage == Stage.ChooseFolder || (s.Stage == Stage.Offered && !s.Offer.LinkOnly));

    public void Dispose()
    {
        plugin.PairingListener.ShareOffered -= OnOffer;
        plugin.PairingListener.ShareConnectReceived -= OnConnectLine;
        plugin.PairingListener.ShareAnswered -= OnAnswer;
        plugin.PairingState.Changed -= OnPairingChanged;
        plugin.PenumbraIpc.ModAdded -= OnModAdded;
        if (session is { } current) Stop(current);
        ShareFiles.Clear(folder);
    }

    public void Download()
    {
        if (session is not { Finished: false, Stage: Stage.Offered } current || current.Offer.LinkOnly) return;
        notice.Require(() => Connect(current), () =>
        {
            if (current.Finished) return;
            Reply(current, ShareAnswer.ConnectFailed);
            Fallback(current, "You chose not to connect directly.");
        });
    }

    public void Decline()
    {
        if (session is not { Finished: false } current) return;
        if (!current.Offer.LinkOnly && current.Stage == Stage.Offered) Reply(current, ShareAnswer.Declined);
        Finish(current, null, failed: false);
        Dismiss();
    }

    /// Stops a download in progress, or drops a received mod instead of installing it; the sharer is told.
    public void Cancel()
    {
        if (session is not { Finished: false } current || current.Stage is Stage.Offered or Stage.Fallback or Stage.Installing) return;
        if (current.Stage == Stage.ChooseFolder)
        {
            Reply(current, ShareAnswer.Declined);
            Finish(current, $"{current.Offer.ModName} wasn't installed, and the download was deleted.", failed: false);
            return;
        }
        Reply(current, ShareAnswer.Cancelled);
        Finish(current, "Download cancelled.", failed: false);
    }

    /// Installs the received mod into a Penumbra sort folder ("" = top level), remembered for the next one.
    public void Install(string sortFolder)
    {
        if (session is not { Finished: false, Stage: Stage.ChooseFolder } current) return;
        sortFolder = NormalizeFolder(sortFolder);
        if (plugin.Configuration.ShareInstallFolder != sortFolder)
        {
            plugin.Configuration.ShareInstallFolder = sortFolder;
            plugin.Configuration.Save();
        }
        current.SortFolder = sortFolder;
        Install(current);
    }

    /// "a//b/ " → "a/b": Penumbra's sort paths are '/'-separated with no empty segments.
    public static string NormalizeFolder(string folder) =>
        string.Join('/', folder.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// Clears a finished share or a fallback from the window.
    public void Dismiss()
    {
        if (session is { } current && (current.Finished || current.Stage == Stage.Fallback || current.Offer.LinkOnly))
        {
            Stop(current);
            session = null;
            Current = null;
        }
    }

    /// Called every framework update.
    public void Tick()
    {
        if (session is { Finished: true } current && DateTime.UtcNow - current.FinishedAt > FinishedShownFor)
        {
            session = null;
            Current = null;
        }
    }

    private void OnOffer(PartnerIdentity sender, ShareOffer offer)
    {
        if (!offer.LinkOnly && !plugin.Configuration.AcceptModShares)
        {
            PairingTransport.Send(sender, PairingComposer.ComposeShareAnswer(offer.Id, ShareAnswer.NotAccepting));
            return;
        }
        if (session is { Finished: false } busy && busy.Stage is Stage.Connecting or Stage.Receiving or Stage.ChooseFolder or Stage.Installing)
        {
            if (!offer.LinkOnly) PairingTransport.Send(sender, PairingComposer.ComposeShareAnswer(offer.Id, ShareAnswer.Declined));
            ShareFiles.Echo($"{sender.Name} offered {offer.ModName} while another download was running; it was declined.", error: true);
            return;
        }
        if (session is { } previous)
        {
            // An unanswered offer is replaced; its sharer hears it was declined.
            if (!previous.Finished && previous.Stage == Stage.Offered && !previous.Offer.LinkOnly) Reply(previous, ShareAnswer.Declined);
            Stop(previous);
        }

        var installed = plugin.PenumbraIpc.TryGetModList()?.Keys.Any(dir => ModDirectoryHash.Compute(dir) == offer.ModDirectoryHash) == true;
        var current = new Session(offer, sender, installed);
        session = current;
        receivedBytes = 0;

        if (offer.LinkOnly)
        {
            Publish(current, Stage.Fallback, null);
            ShareFiles.Echo(offer.Link != null
                ? $"{sender.Name} shared where to get {offer.ModName}: {offer.Link}"
                : $"{sender.Name} shared the mod {offer.ModName}{By(offer)}. No download link is known for it.");
        }
        else
        {
            Publish(current, Stage.Offered, null);
            ShareFiles.Echo($"{sender.Name} wants to send you {offer.ModName}{By(offer)} ({ShareFiles.Size(offer.Size)})." +
                            (installed ? " You already have this mod." : "") + " Answer in PoseKit's share window.");
        }
        OfferArrived?.Invoke();
    }

    private void Connect(Session current)
    {
        if (current.Finished || current.Stage != Stage.Offered) return;
        Publish(current, Stage.Connecting, null);
        var deadline = DateTime.UtcNow + ConnectTimeout;
        var link = new PeerLink(current.Offer.Id, PeerRole.Partner, plugin.Configuration.OpenRouterPort);
        current.Connection = link;
        var path = Path.Combine(folder, $"{current.Offer.Id}.pmp");
        current.FilePath = path;
        _ = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                var own = await link.GatherAsync(current.Cancel.Token);
                await OnFramework(() =>
                {
                    // Holds this side's IP addresses, so never in the sync outbox, which everyone synced can read.
                    if (!current.Finished) PairingTransport.SendPrivately(current.Sender, PairingComposer.ComposeShareConnect(own));
                });

                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) throw new TimeoutException();
                var sharerLine = await current.SharerSignal.Task.WaitAsync(remaining, current.Cancel.Token);
                remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) throw new TimeoutException();
                await link.ConnectAsync(sharerLine, remaining, current.Cancel.Token);

                await OnFramework(() => { if (!current.Finished) Publish(current, Stage.Receiving, null); });
                var progress = new Progress<long>(bytes => Interlocked.Exchange(ref receivedBytes, bytes));
                var intact = await link.ReceiveFileAsync(path, current.Offer.Size, current.Offer.Sha256!, progress, current.Cancel.Token);
                // The checksum only proves it's what the partner sent; this checks it's a harmless mod package.
                var problem = intact ? await Task.Run(() => PackageCheck.Problem(path, current.Cancel.Token), current.Cancel.Token) : null;
                await OnFramework(() =>
                {
                    if (current.Finished) return;
                    if (problem != null)
                    {
                        Reply(current, ShareAnswer.Failed);
                        Finish(current, $"{current.Offer.ModName} was refused and deleted: {problem}. Nothing was installed.", failed: true);
                    }
                    else if (intact) ChooseFolder(current);
                    else
                    {
                        Reply(current, ShareAnswer.Failed);
                        Finish(current, $"{current.Offer.ModName} arrived damaged and was deleted. Ask {current.Sender.Name} to share it again.", failed: true);
                    }
                });
            }
            catch (TimeoutException)
            {
                await OnFramework(() =>
                {
                    if (current.Finished) return;
                    Reply(current, ShareAnswer.ConnectFailed);
                    Fallback(current, $"Couldn't connect directly to {current.Sender.Name}.");
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[PoseKit] Receiving {current.Offer.ModName} failed: {ex}");
                await OnFramework(() =>
                {
                    if (current.Finished) return;
                    Reply(current, ShareAnswer.Failed);
                    Finish(current, $"Receiving {current.Offer.ModName} stopped: {ex.Message}", failed: true);
                });
            }
        });
    }

    /// The package is here and intact; the connection is no longer needed while the player picks a folder.
    private void ChooseFolder(Session current)
    {
        current.Connection?.Dispose();
        current.Connection = null;
        Publish(current, Stage.ChooseFolder, null);
        ShareFiles.Echo($"{current.Offer.ModName} arrived. Choose a folder for it in PoseKit's share window to install it.");
        OfferArrived?.Invoke();
    }

    private void Install(Session current)
    {
        if (!plugin.PenumbraIpc.IsAvailable || !plugin.PenumbraIpc.TryInstallMod(current.FilePath!))
        {
            Reply(current, ShareAnswer.Failed);
            Finish(current, $"Penumbra is needed to install {current.Offer.ModName}; the download was deleted.", failed: true);
            return;
        }
        Publish(current, Stage.Installing, null);
        _ = Task.Run(async () =>
        {
            try
            {
                var added = await current.Added.Task.WaitAsync(InstallTimeout, current.Cancel.Token);
                await OnFramework(() =>
                {
                    if (current.Finished) return;
                    var moved = MoveToFolder(added, current);
                    plugin.Configuration.SelectedPenumbraMods.Add(added);
                    plugin.Configuration.Save();
                    plugin.RefreshPenumbraPoses();
                    Reply(current, ShareAnswer.Installed);
                    Finish(current, moved
                        ? $"{current.Offer.ModName} is installed and in your library."
                        : $"{current.Offer.ModName} is installed and in your library, but Penumbra kept it in its usual folder.", failed: false);
                });
            }
            catch (TimeoutException)
            {
                await OnFramework(() =>
                {
                    if (current.Finished) return;
                    Reply(current, ShareAnswer.Failed);
                    Finish(current, $"Penumbra didn't finish importing {current.Offer.ModName}. Check Penumbra's import window.", failed: true);
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    /// Puts the new mod under the chosen folder, keeping the name Penumbra gave it (the last segment of its path, which
    /// may already sit in Penumbra's default import folder). True when nothing needed moving or the move worked.
    private bool MoveToFolder(string modDirectory, Session current)
    {
        if (string.IsNullOrEmpty(current.SortFolder)) return true;
        var name = plugin.PenumbraIpc.TryGetModList()?.GetValueOrDefault(modDirectory) ?? current.Offer.ModName;
        var path = plugin.PenumbraIpc.TryGetModPath(modDirectory, name);
        var leaf = path?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? name.Replace('/', '-');
        return plugin.PenumbraIpc.TrySetModPath(modDirectory, $"{current.SortFolder}/{leaf}");
    }

    /// Penumbra may report other mods being added at the same time; the first one after our install is taken as ours,
    /// since an import of the package is the only addition PoseKit causes.
    private void OnModAdded(string modDirectory)
    {
        if (session is { Finished: false, Stage: Stage.Installing } current) current.Added.TrySetResult(modDirectory);
    }

    private void OnConnectLine(PartnerIdentity sender, PeerSignal signal)
    {
        if (session is { Finished: false } current && signal.ShareId == current.Offer.Id && signal.Role == PeerRole.Sharer
            && sender.Equals(current.Sender))
            current.SharerSignal.TrySetResult(signal);
    }

    private void OnAnswer(PartnerIdentity sender, string shareId, ShareAnswer answer)
    {
        if (session is not { Finished: false } current || current.Offer.Id != shareId || !sender.Equals(current.Sender)) return;
        if (answer == ShareAnswer.Cancelled)
            Finish(current, $"{sender.Name} cancelled sharing {current.Offer.ModName}.", failed: false);
        else if (answer == ShareAnswer.ConnectFailed && current.Stage is Stage.Connecting)
            Fallback(current, $"Couldn't connect directly to {sender.Name}.");
    }

    private void OnPairingChanged()
    {
        // A received mod no longer needs the partner: it can still be installed after the pairing ends.
        if (!plugin.PairingState.Active && session is { Finished: false } current && current.Stage is not (Stage.ChooseFolder or Stage.Installing))
            Finish(current, current.Stage is Stage.Offered or Stage.Fallback ? null : "The pairing ended, so the download stopped.", failed: false);
    }

    /// The link fallback: the connection is dropped and the window offers Open link / Copy name.
    private void Fallback(Session current, string reason)
    {
        Stop(current, keepSession: true);
        Publish(current, Stage.Fallback, reason);
        ShareFiles.Echo(current.Offer.Link != null
            ? $"{reason} Get {current.Offer.ModName} here instead: {current.Offer.Link}"
            : $"{reason} No download link is known for {current.Offer.ModName}{By(current.Offer)}; search for it by name.", error: true);
    }

    private void Finish(Session current, string? message, bool failed)
    {
        Stop(current, keepSession: true);
        current.Finished = true;
        current.FinishedAt = DateTime.UtcNow;
        Publish(current, Stage.Finished, message, failed);
        if (message != null) ShareFiles.Echo(message, failed);
    }

    /// Stops the work and deletes the download. Penumbra copies the package while importing, so the file is only
    /// deleted once the share is over.
    private static void Stop(Session current, bool keepSession = false)
    {
        if (!keepSession) current.Finished = true;
        current.Cancel.Cancel();
        current.Connection?.Dispose();
        current.Connection = null;
        if (current.FilePath != null) ShareFiles.TryDelete(current.FilePath);
    }

    /// Only while still paired with the sender: after the pairing ends, nobody is listening for it.
    private void Reply(Session current, ShareAnswer answer)
    {
        if (plugin.PairingState.Active && current.Sender.Equals(plugin.PairingState.Peer))
            PairingTransport.Send(current.Sender, PairingComposer.ComposeShareAnswer(current.Offer.Id, answer));
    }

    private void Publish(Session current, Stage stage, string? note, bool failed = false)
    {
        current.Stage = stage;
        if (ReferenceEquals(session, current))
            Current = new Status(current.Offer, current.Sender, stage, current.AlreadyInstalled, note, failed);
    }

    private static string By(ShareOffer offer) => string.IsNullOrWhiteSpace(offer.Author) ? "" : $" by {offer.Author}";

    private static Task OnFramework(Action action) => Plugin.Framework.RunOnFrameworkThread(action);

    private sealed class Session(ShareOffer offer, PartnerIdentity sender, bool alreadyInstalled)
    {
        public ShareOffer Offer { get; } = offer;
        public PartnerIdentity Sender { get; } = sender;
        public bool AlreadyInstalled { get; } = alreadyInstalled;
        public CancellationTokenSource Cancel { get; } = new();
        public TaskCompletionSource<PeerSignal> SharerSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Added { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Stage Stage { get; set; }
        public PeerLink? Connection { get; set; }
        public string? FilePath { get; set; }
        public string SortFolder { get; set; } = "";
        public bool Finished { get; set; }
        public DateTime FinishedAt { get; set; }
    }
}
