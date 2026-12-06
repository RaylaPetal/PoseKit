using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Penumbra;
using PoseKit.Sharing;

namespace PoseKit.Windows;

/// <summary>
/// A mod's share entries, for right-click menus in both windows: "Share with partner…" (while paired) and "Download
/// link", where the player saves where the mod comes from. A saved link travels with every share and is what the
/// partner gets when a direct transfer isn't possible.
/// </summary>
public static class ShareMenu
{
    /// Unsaved edits, per mod, so the text survives the menu redrawing.
    private static readonly Dictionary<string, string> Drafts = new();
    private static readonly Dictionary<string, string> Errors = new();

    /// A right-click menu on the last item drawn (a mod header).
    public static void ContextMenu(Plugin plugin, PoseModInfo mod)
    {
        if (!ImGui.BeginPopupContextItem($"##PoseKitModShareMenu{mod.ModDirectory}")) return;
        DrawItems(plugin, mod);
        ImGui.EndPopup();
    }

    /// The entries, inside a popup that is already open.
    public static void DrawItems(Plugin plugin, PoseModInfo mod)
    {
        var pairing = plugin.PairingState;
        if (pairing.Active && pairing.Peer is { } peer)
        {
            var outbox = plugin.ShareOutbox;
            using (ImRaii.Disabled(!outbox.CanShare))
            {
                if (ImGui.Selectable($"Share {mod.ModName} with {peer.Name}…##PoseKitShareMod"))
                    outbox.Share(mod.ModDirectory, mod.ModName, mod.ModPath);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(outbox.CanShare
                    ? $"Sends this mod straight from your PC to {peer.Name}'s, who installs it with one click.\n" +
                      "If you can't connect directly, they get its download link instead."
                    : "A share is already in progress.");
        }

        if (ImGui.BeginMenu("Download link##PoseKitShareLinkMenu"))
        {
            DrawLinkEditor(plugin, mod);
            ImGui.EndMenu();
        }
    }

    private static void DrawLinkEditor(Plugin plugin, PoseModInfo mod)
    {
        var configuration = plugin.Configuration;
        var saved = ModLinks.Saved(configuration, mod.ModDirectory);
        var found = saved == null ? ModLinks.Best(configuration, plugin.PenumbraIpc.TryGetModDirectory(), mod.ModDirectory) : null;

        ImGui.TextColored(PoseKitUi.Muted, saved != null ? "Your saved link:" : found != null ? "From the mod's info:" : "No link known for this mod.");
        if ((saved ?? found) is { } current)
        {
            ImGui.TextUnformatted(current);
            if (ImGui.SmallButton("Open##PoseKitShareLinkOpen"))
                Dalamud.Utility.Util.OpenLink(current);
        }

        ImGui.Separator();
        ImGui.TextColored(PoseKitUi.Muted, "Where you got it (sent with shares):");
        if (!Drafts.TryGetValue(mod.ModDirectory, out var draft)) draft = saved ?? "";
        ImGui.SetNextItemWidth(320f);
        if (ImGui.InputTextWithHint("##PoseKitShareLinkInput", "https://...", ref draft, ModLinks.MaxLength + 20))
        {
            Drafts[mod.ModDirectory] = draft;
            Errors.Remove(mod.ModDirectory);
        }

        if (ImGui.SmallButton("Save##PoseKitShareLinkSave"))
        {
            if (ModLinks.TryNormalize(draft, out var url, out var error))
            {
                configuration.ModDownloadLinks[mod.ModDirectory] = url;
                configuration.Save();
                Drafts.Remove(mod.ModDirectory);
                Errors.Remove(mod.ModDirectory);
            }
            else
            {
                Errors[mod.ModDirectory] = error ?? "That link can't be used.";
            }
        }
        if (saved != null)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear##PoseKitShareLinkClear"))
            {
                configuration.ModDownloadLinks.Remove(mod.ModDirectory);
                configuration.Save();
                Drafts.Remove(mod.ModDirectory);
                Errors.Remove(mod.ModDirectory);
            }
        }
        if (Errors.TryGetValue(mod.ModDirectory, out var shown))
            ImGui.TextColored(PoseKitUi.Bad, shown);
    }
}
