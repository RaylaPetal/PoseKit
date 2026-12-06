namespace PoseKit.Sharing;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PoseKit.Pairing;

/// <summary>
/// This side sending a mod to the partner: pack, offer, and once the partner downloads, connect directly and send.
/// One share at a time. All state changes happen on the framework thread; the packing, connecting and sending run on
/// pool threads and come back through Framework.RunOnFrameworkThread. The packed file is deleted when the share ends,
/// or 30 minutes after the offer at the latest.
/// </summary>
public sealed class ShareOutbox : IDisposable
{
    private static readonly TimeSpan NoAnswerAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan OfferLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FinishedShownFor = TimeSpan.FromSeconds(20);

    public enum Stage { Confirm, Packing, Offered, Connecting, Sending, Installing, Finished }

    /// What the share window shows. Immutable; replaced on every change.
    /// <paramref name="NeedsTerms"/>: the sharing rules haven't been agreed to yet. <paramref name="Warning"/>: why this
    /// mod looks paid or not for sharing. Both only matter in <see cref="Stage.Confirm"/>.
    public sealed record Status(string ShareId, string ModName, PartnerIdentity Partner, Stage Stage, long Size, string? Note, bool Failed,
                                bool NeedsTerms = false, string? Warning = null);

    public const string Terms =
        "Only share mods you're allowed to pass on.\n" +
        "- Don't share paid mods (Patreon, Ko-fi, Gumroad and other shops or memberships), commissions, or mods made privately for you.\n" +
        "- Don't share a mod whose author asks not to share, redistribute or reupload it.\n" +
        "- When in doubt, send the link instead, so your partner gets it from its author.\n" +
        "You're responsible for what you share. PoseKit sends it straight to your partner's PC and keeps no copy anywhere.";

    private readonly Configuration configuration;
    private readonly PairingState state;
    private readonly PairingListener listener;
    private readonly Penumbra.PenumbraIpc penumbra;
    private readonly ShareNotice notice;
    private readonly string folder;

    private Session? session;
    private long sentBytes;

    public ShareOutbox(Configuration configuration, PairingState state, PairingListener listener, Penumbra.PenumbraIpc penumbra,
                       ShareNotice notice, string configDirectory)
    {
        this.configuration = configuration;
        this.state = state;
        this.listener = listener;
        this.penumbra = penumbra;
        this.notice = notice;
        folder = Path.Combine(configDirectory, "shares", "out");
        ShareFiles.Clear(folder);
        listener.ShareConnectReceived += OnConnectLine;
        listener.ShareAnswered += OnAnswer;
        state.Changed += OnPairingChanged;
    }

    public Status? Current { get; private set; }

    /// Bytes sent so far in the current transfer, for the progress bar.
    public long SentBytes => Interlocked.Read(ref sentBytes);

    /// A new share can start: paired, and nothing in flight.
    public bool CanShare => state.Active && state.Peer != null && (session == null || session.Finished);

    public void Dispose()
    {
        listener.ShareConnectReceived -= OnConnectLine;
        listener.ShareAnswered -= OnAnswer;
        state.Changed -= OnPairingChanged;
        End(null, null, failed: false, quiet: true);
        ShareFiles.Clear(folder);
    }

    /// Starts sharing a mod. <paramref name="modFolder"/> is its folder on disk.
    public void Share(string modDirectory, string modName, string modFolder)
    {
        if (!CanShare || state.Peer is not { } partner)
        {
            ShareFiles.Echo(state.Active ? "A share is already in progress." : "Pair with someone to share a mod.", error: true);
            return;
        }

        var meta = ModLinks.ReadMeta(Path.Combine(modFolder, "meta.json"));
        var link = ModLinks.Best(configuration, penumbra.TryGetModDirectory(), modDirectory);
        var current = new Session(ShareIds.New(), partner, modDirectory, modName, meta?.Author, link)
        {
            ModFolder = modFolder,
            Warning = ModLinks.PaidHint(link, meta?.Website, meta?.Description),
        };
        session = current;
        sentBytes = 0;
        // The rules are asked once; a mod that looks paid or not for sharing asks every time.
        if (!configuration.AcceptedShareTerms || current.Warning != null)
            Publish(current, Stage.Confirm, null);
        else
            Start(current);
    }

    /// The sharer agreed to the rules (and to this mod's warning, if any): pack and offer it.
    public void Confirm()
    {
        if (session is not { Finished: false, Stage: Stage.Confirm } current) return;
        if (!configuration.AcceptedShareTerms)
        {
            configuration.AcceptedShareTerms = true;
            configuration.Save();
        }
        Start(current);
    }

    /// From the confirmation: tell the partner where to get the mod instead of sending the files.
    public void SendLinkInstead()
    {
        if (session is { Finished: false, Stage: Stage.Confirm } current)
            SendLinkOnly(current, "You chose to send the link");
    }

    private void Start(Session current)
    {
        Publish(current, Stage.Packing, null);
        notice.Require(() => Pack(current, current.ModFolder), () => SendLinkOnly(current, "You chose not to connect directly"));
    }

    /// Stops the current share; the partner is told if they were offered it.
    public void Cancel()
    {
        if (session is not { Finished: false } current) return;
        if (current.Stage == Stage.Confirm)
        {
            // Nothing was sent or packed yet, so there's nothing to report.
            End(current, null, failed: false, quiet: true);
            session = null;
            Current = null;
            return;
        }
        if (current.Offered) PairingTransport.Send(current.Partner, PairingComposer.ComposeShareAnswer(current.Id, ShareAnswer.Cancelled));
        End(current, "Cancelled.", failed: false);
    }

    /// Clears a finished share from the window.
    public void Dismiss()
    {
        if (session is { Finished: true })
        {
            session = null;
            Current = null;
        }
    }

    /// Called every framework update.
    public void Tick()
    {
        if (session is not { } current) return;
        var now = DateTime.UtcNow;
        if (current.Finished)
        {
            if (now - current.FinishedAt > FinishedShownFor) Dismiss();
            return;
        }
        if (current.Stage != Stage.Offered) return;
        if (now - current.OfferedAt > OfferLifetime)
            End(current, $"{current.Partner.Name} didn't answer; the offer expired.", failed: true);
        else if (now - current.OfferedAt > NoAnswerAfter && Current?.Note == null)
            Publish(current, Stage.Offered, $"No answer from {current.Partner.Name}.");
    }

    private void Pack(Session current, string modFolder)
    {
        var path = Path.Combine(folder, $"{current.Id}.pmp");
        current.FilePath = path;
        _ = Task.Run(async () =>
        {
            try
            {
                var packed = await ModPacker.PackAsync(modFolder, path, current.Cancel.Token);
                await OnFramework(() =>
                {
                    if (current.Finished) return;
                    current.Size = packed.Size;
                    var offer = new ShareOffer(current.Id, packed.Sha256, packed.Size, ModDirectoryHash.Compute(current.ModDirectory),
                                               current.Link, current.Author, current.ModName);
                    PairingTransport.Send(current.Partner, PairingComposer.ComposeShareOffer(offer));
                    current.Offered = true;
                    current.OfferedAt = DateTime.UtcNow;
                    Publish(current, Stage.Offered, null);
                    ShareFiles.Echo($"Offered {current.ModName} ({ShareFiles.Size(packed.Size)}) to {current.Partner.Name}.");
                });
            }
            catch (ModPacker.TooLargeException)
            {
                await OnFramework(() => SendLinkOnly(current,
                    $"{current.ModName} is larger than {ModPacker.MaxBytes / 1048576} MB once packed, too large to send directly"));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[PoseKit] Packing {current.ModDirectory} failed: {ex}");
                await OnFramework(() => End(current, $"Couldn't pack {current.ModName}: {ex.Message}", failed: true));
            }
        });
    }

    /// Tells the partner where to get the mod instead of sending it.
    private void SendLinkOnly(Session current, string reason)
    {
        if (current.Finished) return;
        var offer = new ShareOffer(current.Id, null, 0, ModDirectoryHash.Compute(current.ModDirectory), current.Link, current.Author, current.ModName);
        PairingTransport.Send(current.Partner, PairingComposer.ComposeShareOffer(offer));
        End(current, current.Link != null
            ? $"{reason}, so {current.Partner.Name} was sent its link instead."
            : $"{reason}, so {current.Partner.Name} was sent its name (no download link is known; right-click the mod to set one).", failed: false);
    }

    private void OnConnectLine(PartnerIdentity sender, PeerSignal signal)
    {
        if (session is not { Finished: false, Stage: Stage.Offered } current || signal.ShareId != current.Id
            || signal.Role != PeerRole.Partner || !sender.Equals(current.Partner)) return;

        Publish(current, Stage.Connecting, null);
        var link = new PeerLink(current.Id, PeerRole.Sharer, configuration.OpenRouterPort);
        current.Connection = link;
        _ = Task.Run(async () =>
        {
            try
            {
                var own = await link.GatherAsync(current.Cancel.Token);
                await OnFramework(() =>
                {
                    // Holds this side's IP addresses, so never in the sync outbox, which everyone synced can read.
                    if (!current.Finished) PairingTransport.SendPrivately(current.Partner, PairingComposer.ComposeShareConnect(own));
                });
                await link.ConnectAsync(signal, ConnectTimeout, current.Cancel.Token);
                await OnFramework(() => { if (!current.Finished) Publish(current, Stage.Sending, null); });
                var progress = new Progress<long>(bytes => Interlocked.Exchange(ref sentBytes, bytes));
                var intact = await link.SendFileAsync(current.FilePath!, progress, current.Cancel.Token);
                await OnFramework(() =>
                {
                    if (current.Finished) return;
                    if (intact) Publish(current, Stage.Installing, $"Sent. {current.Partner.Name} is installing it...");
                    else End(current, $"{current.ModName} arrived damaged on {current.Partner.Name}'s side. Try sharing it again.", failed: true);
                });
            }
            catch (TimeoutException)
            {
                await OnFramework(() => End(current,
                    $"Couldn't connect directly to {current.Partner.Name}. They were given the mod's link instead.", failed: true));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[PoseKit] Sending {current.ModDirectory} failed: {ex}");
                await OnFramework(() => End(current, $"Sending {current.ModName} stopped: {ex.Message}", failed: true));
            }
        });
    }

    private void OnAnswer(PartnerIdentity sender, string shareId, ShareAnswer answer)
    {
        if (session is not { Finished: false } current || current.Id != shareId || !sender.Equals(current.Partner)) return;
        var who = current.Partner.Name;
        switch (answer)
        {
            case ShareAnswer.Declined: End(current, $"{who} declined {current.ModName}.", failed: false); break;
            case ShareAnswer.NotAccepting: End(current, $"{who} isn't accepting mod shares.", failed: true); break;
            case ShareAnswer.Installed: End(current, $"{who} installed {current.ModName}.", failed: false); break;
            case ShareAnswer.Failed: End(current, $"{who} couldn't install {current.ModName}.", failed: true); break;
            case ShareAnswer.Cancelled: End(current, $"{who} cancelled the download.", failed: false); break;
            case ShareAnswer.ConnectFailed: End(current, $"Couldn't connect directly to {who}. They were given the mod's link instead.", failed: true); break;
        }
    }

    private void OnPairingChanged()
    {
        if (!state.Active && session is { Finished: false } current)
            End(current, "The pairing ended, so the share stopped.", failed: false);
    }

    /// Ends a share: stops its work, deletes its file, and shows <paramref name="message"/>.
    private void End(Session? current, string? message, bool failed, bool quiet = false)
    {
        current ??= session;
        if (current == null || current.Finished) return;
        current.Finished = true;
        current.FinishedAt = DateTime.UtcNow;
        current.Cancel.Cancel();
        current.Connection?.Dispose();
        if (current.FilePath != null) ShareFiles.TryDelete(current.FilePath);
        if (quiet) return;
        Publish(current, Stage.Finished, message, failed);
        if (message != null) ShareFiles.Echo(message, failed);
    }

    private void Publish(Session current, Stage stage, string? note, bool failed = false)
    {
        current.Stage = stage;
        if (ReferenceEquals(session, current))
            Current = new Status(current.Id, current.ModName, current.Partner, stage, current.Size, note, failed,
                                 !configuration.AcceptedShareTerms, current.Warning);
    }

    private static Task OnFramework(Action action) => Plugin.Framework.RunOnFrameworkThread(action);

    private sealed class Session(string id, PartnerIdentity partner, string modDirectory, string modName, string? author, string? link)
    {
        public string Id { get; } = id;
        public PartnerIdentity Partner { get; } = partner;
        public string ModDirectory { get; } = modDirectory;
        public string ModName { get; } = modName;
        public string? Author { get; } = author;
        public string? Link { get; } = link;
        public string ModFolder { get; init; } = "";
        public string? Warning { get; init; }
        public CancellationTokenSource Cancel { get; } = new();
        public Stage Stage { get; set; }
        public string? FilePath { get; set; }
        public long Size { get; set; }
        public bool Offered { get; set; }
        public DateTime OfferedAt { get; set; }
        public bool Finished { get; set; }
        public DateTime FinishedAt { get; set; }
        /// The direct connection, once the partner asked for the file.
        public PeerLink? Connection { get; set; }
    }
}
