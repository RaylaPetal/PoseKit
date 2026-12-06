using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PoseKit.Sharing;

namespace PoseKit.Windows;

/// <summary>
/// Mod sharing in one small window that appears by itself whenever there is something to see or answer: the one-time
/// IP address question, a partner's offer (Download / Decline), progress either way, and the link fallback (Open link /
/// Copy name). It closes itself again when nothing is left, so it needs no setting of its own.
/// </summary>
public sealed class ShareWindow : Window, IDisposable
{
    private const float Width = 340f;

    private readonly Plugin plugin;

    /// The folder picker's state for the received mod it was built for: Penumbra's existing sort folders (read once,
    /// since it costs one IPC call per mod) and the folder being typed.
    private string? folderShareId;
    private List<string> folders = [];
    private string folderChoice = "";
    private string folderDraft = "";
    private bool typingFolder;
    private bool focusFolderInput;

    public ShareWindow(Plugin plugin)
        : base("PoseKit: Mod Share###PoseKitShare",
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing)
    {
        this.plugin = plugin;
        IsOpen = true;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
        AllowPinning = false;
        Position = new Vector2(80, 380);
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    public void Dispose() { }

    public override bool DrawConditions() =>
        plugin.ShareNotice.Pending || plugin.ShareInbox.Current != null || plugin.ShareOutbox.Current != null;

    public override void Draw()
    {
        using var theme = PoseKitUi.PushTheme();
        ImGui.PushTextWrapPos(Width);

        if (plugin.ShareNotice.Pending)
        {
            DrawNotice();
            ImGui.PopTextWrapPos();
            return;
        }

        var drewInbox = false;
        // Both directions can show at once, so each gets its own ID scope for its buttons.
        if (plugin.ShareInbox.Current is { } incoming)
        {
            using (ImRaii.PushId("PoseKitShareIn"))
                DrawIncoming(incoming);
            drewInbox = true;
        }
        if (plugin.ShareOutbox.Current is { } outgoing)
        {
            if (drewInbox) ImGui.Separator();
            using (ImRaii.PushId("PoseKitShareOut"))
                DrawOutgoing(outgoing);
        }
        ImGui.PopTextWrapPos();
    }

    private void DrawNotice()
    {
        ImGui.TextColored(PoseKitUi.Accent, "Connect directly to your partner?");
        ImGui.TextWrapped(ShareNotice.Text);
        ImGui.Spacing();
        if (ImGui.Button("Agree##PoseKitShareNoticeAgree"))
            plugin.ShareNotice.Agree();
        ImGui.SameLine();
        if (ImGui.Button("Not now##PoseKitShareNoticeRefuse"))
            plugin.ShareNotice.Refuse();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Nothing connects. Your partner gets the mod's download link instead, when one is known.");
    }

    private void DrawIncoming(ShareInbox.Status status)
    {
        var inbox = plugin.ShareInbox;
        var offer = status.Offer;
        var title = string.IsNullOrWhiteSpace(offer.Author) ? offer.ModName : $"{offer.ModName} by {offer.Author}";
        switch (status.Stage)
        {
            case ShareInbox.Stage.Offered:
                ImGui.TextColored(PoseKitUi.Info, $"{status.Sender.Name} wants to send you a mod");
                ImGui.TextWrapped($"{title} ({ShareFiles.Size(offer.Size)})");
                if (status.AlreadyInstalled)
                    ImGui.TextColored(PoseKitUi.Muted, "You already have this mod.");
                if (ImGui.Button("Download##PoseKitShareDownload"))
                    inbox.Download();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Received straight from your partner's PC, checked, and installed through Penumbra.");
                ImGui.SameLine();
                if (ImGui.Button("Decline##PoseKitShareDecline"))
                    inbox.Decline();
                if (offer.Link is { } offeredLink)
                {
                    ImGui.SameLine();
                    DrawOpenLink(offeredLink);
                }
                break;

            case ShareInbox.Stage.Connecting:
                ImGui.TextWrapped($"Connecting to {status.Sender.Name} for {offer.ModName}...");
                DrawCancel(inbox.Cancel);
                break;

            case ShareInbox.Stage.Receiving:
                ImGui.TextWrapped($"Receiving {offer.ModName} from {status.Sender.Name}");
                DrawProgress(inbox.ReceivedBytes, offer.Size);
                DrawCancel(inbox.Cancel);
                break;

            case ShareInbox.Stage.ChooseFolder:
                DrawChooseFolder(status);
                break;

            case ShareInbox.Stage.Installing:
                ImGui.TextWrapped($"Installing {offer.ModName} through Penumbra...");
                break;

            case ShareInbox.Stage.Fallback:
                if (status.Note != null) ImGui.TextColored(PoseKitUi.Bad, status.Note);
                ImGui.TextWrapped(offer.Link != null
                    ? $"{status.Sender.Name} shared where to get {title}:"
                    : $"{status.Sender.Name} shared {title}. No download link is known for it; search for it by name.");
                if (offer.Link != null) ImGui.TextColored(PoseKitUi.Muted, offer.Link);
                if (offer.Link is { } fallbackLink) DrawOpenLink(fallbackLink);
                else if (ImGui.Button("Copy name##PoseKitShareCopyName")) ImGui.SetClipboardText(offer.ModName);
                ImGui.SameLine();
                if (ImGui.Button("Dismiss##PoseKitShareDismissFallback"))
                    inbox.Dismiss();
                break;

            case ShareInbox.Stage.Finished:
                DrawFinished(status.Note ?? $"{offer.ModName}: done.", status.Failed, inbox.Dismiss);
                break;
        }
    }

    /// Where in Penumbra's mod list the received mod goes: a dropdown of the existing folders, with "New folder…" to
    /// type one.
    private void DrawChooseFolder(ShareInbox.Status status)
    {
        var offer = status.Offer;
        if (folderShareId != offer.Id)
        {
            folderShareId = offer.Id;
            folders = ExistingFolders();
            var last = plugin.Configuration.ShareInstallFolder;
            // A remembered folder that no longer exists is offered as a new one, so it's still one click away.
            typingFolder = last.Length > 0 && !folders.Contains(last);
            folderChoice = typingFolder ? "" : last;
            folderDraft = typingFolder ? last : "";
        }

        ImGui.TextColored(PoseKitUi.Info, $"{offer.ModName} arrived from {status.Sender.Name}");
        ImGui.TextWrapped("Choose the Penumbra folder to install it in. It goes straight into your PoseKit library.");
        ImGui.Spacing();

        const string topLevel = "Top level (no folder)";
        const string newFolder = "New folder…";
        ImGui.SetNextItemWidth(Width);
        if (ImGui.BeginCombo("##PoseKitShareFolderPick", typingFolder ? newFolder : folderChoice.Length == 0 ? topLevel : folderChoice,
                             ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.Selectable(topLevel, !typingFolder && folderChoice.Length == 0))
                (typingFolder, folderChoice) = (false, "");
            foreach (var folder in folders)
            {
                if (ImGui.Selectable(folder, !typingFolder && folder == folderChoice))
                    (typingFolder, folderChoice) = (false, folder);
            }
            ImGui.Separator();
            if (ImGui.Selectable(newFolder, typingFolder))
            {
                typingFolder = true;
                // Start from the picked folder, so a subfolder of it is quick to type.
                if (folderDraft.Length == 0 && folderChoice.Length > 0) folderDraft = folderChoice + "/";
                focusFolderInput = true;
            }
            ImGui.EndCombo();
        }

        if (typingFolder)
        {
            ImGui.SetNextItemWidth(Width);
            if (focusFolderInput)
            {
                ImGui.SetKeyboardFocusHere();
                focusFolderInput = false;
            }
            ImGui.InputTextWithHint("##PoseKitShareFolderInput", "Folder name, / between levels (e.g. Animations/Couples)",
                                    ref folderDraft, 200);
        }

        var target = ShareInbox.NormalizeFolder(typingFolder ? folderDraft : folderChoice);
        ImGui.TextColored(PoseKitUi.Muted, target.Length == 0
            ? "Installs at the top of Penumbra's mod list."
            : folders.Contains(target) ? $"Installs in {target}." : $"Creates the folder {target}.");

        ImGui.Spacing();
        if (ImGui.Button("Install##PoseKitShareInstall"))
            plugin.ShareInbox.Install(target);
        ImGui.SameLine();
        if (ImGui.Button("Don't install##PoseKitShareDiscard"))
            plugin.ShareInbox.Cancel();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Deletes the download. Your partner is told you declined it.");
    }

    /// Every sort folder in Penumbra's mod list, nested ones included, sorted.
    private List<string> ExistingFolders()
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (directory, name) in plugin.PenumbraIpc.TryGetModList() ?? [])
            PoseKitUi.AddSortFolders(plugin.PenumbraIpc.TryGetModPath(directory, name), found);
        return [.. found];
    }

    private void DrawOutgoing(ShareOutbox.Status status)
    {
        var outbox = plugin.ShareOutbox;
        switch (status.Stage)
        {
            case ShareOutbox.Stage.Confirm:
                DrawConfirm(status);
                break;

            case ShareOutbox.Stage.Packing:
                ImGui.TextWrapped($"Packing {status.ModName} for {status.Partner.Name}...");
                DrawCancel(outbox.Cancel);
                break;

            case ShareOutbox.Stage.Offered:
                ImGui.TextWrapped($"Offered {status.ModName} ({ShareFiles.Size(status.Size)}) to {status.Partner.Name}.");
                ImGui.TextColored(PoseKitUi.Muted, status.Note ?? "Waiting for them to download it...");
                DrawCancel(outbox.Cancel);
                break;

            case ShareOutbox.Stage.Connecting:
                ImGui.TextWrapped($"Connecting to {status.Partner.Name}...");
                DrawCancel(outbox.Cancel);
                break;

            case ShareOutbox.Stage.Sending:
                ImGui.TextWrapped($"Sending {status.ModName} to {status.Partner.Name}");
                DrawProgress(outbox.SentBytes, status.Size);
                DrawCancel(outbox.Cancel);
                break;

            case ShareOutbox.Stage.Installing:
                ImGui.TextWrapped(status.Note ?? $"Sent. {status.Partner.Name} is installing it...");
                break;

            case ShareOutbox.Stage.Finished:
                DrawFinished(status.Note ?? $"{status.ModName}: done.", status.Failed, outbox.Dismiss);
                break;
        }
    }

    /// Before packing: the sharing rules (until agreed once) and, for a mod that looks paid or not for sharing, why.
    private void DrawConfirm(ShareOutbox.Status status)
    {
        var outbox = plugin.ShareOutbox;
        ImGui.TextColored(PoseKitUi.Accent, $"Share {status.ModName} with {status.Partner.Name}?");
        if (status.Warning != null)
        {
            ImGui.TextColored(PoseKitUi.Bad, $"This mod may not be yours to share. {status.Warning}");
            ImGui.TextWrapped("Share it only if its author allows it. Otherwise, send the link so your partner can get it from them.");
        }
        if (status.NeedsTerms)
        {
            if (status.Warning != null) ImGui.Spacing();
            ImGui.TextWrapped(ShareOutbox.Terms);
        }
        ImGui.Spacing();

        var shareLabel = status.NeedsTerms
            ? status.Warning != null ? "I agree, share anyway" : "I agree, share"
            : "Share anyway";
        if (ImGui.Button($"{shareLabel}##PoseKitShareConfirm"))
            outbox.Confirm();
        if (status.NeedsTerms && ImGui.IsItemHovered())
            ImGui.SetTooltip("PoseKit remembers that you agreed. Settings > Mod Sharing shows these rules again.");
        ImGui.SameLine();
        if (ImGui.Button("Send link instead##PoseKitShareLinkInstead"))
            outbox.SendLinkInstead();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Your partner gets the mod's name and download link, when one is known, and no files.");
        ImGui.SameLine();
        if (ImGui.Button("Cancel##PoseKitShareConfirmCancel"))
            outbox.Cancel();
    }

    /// Opened only on this click, and ShareOffer.Parse only lets http(s) links through.
    private static void DrawOpenLink(string link)
    {
        if (ImGui.Button("Open link##PoseKitShareOpenLink"))
            Dalamud.Utility.Util.OpenLink(link);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(link);
    }

    private static void DrawProgress(long done, long total)
    {
        var fraction = total > 0 ? Math.Clamp((float)done / total, 0f, 1f) : 0f;
        ImGui.ProgressBar(fraction, new Vector2(Width, 0), $"{ShareFiles.Size(done)} / {ShareFiles.Size(total)}");
    }

    private static void DrawCancel(Action cancel)
    {
        if (ImGui.SmallButton("Cancel##PoseKitShareCancel"))
            cancel();
    }

    private static void DrawFinished(string message, bool failed, Action dismiss)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, failed ? PoseKitUi.Bad : PoseKitUi.Good))
            ImGui.TextWrapped(message);
        if (ImGui.SmallButton("OK##PoseKitShareDismiss"))
            dismiss();
    }
}
