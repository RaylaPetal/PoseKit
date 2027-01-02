using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Library;

namespace PoseKit.Windows;

/// <summary>
/// The Playlists place: animations played one after the other (see Library.Playlist). Each step is made the way a mix
/// is. While one plays, its Previous, Next and Stop stay above the library whatever place is open.
/// </summary>
public sealed partial class QuickLibraryWindow
{
    private const string PlaylistsPlace = "playlists";

    private static readonly Vector4 PlaylistPanel = new(0.45f, 0.85f, 0.45f, 0.08f);

    private string? pickedPlaylistId;

    /// The picked playlist with the player on its second role.
    private bool playlistSwapped;

    /// The playlist being made or changed, and which of its steps is open.
    private Playlist? playlistDraft;
    private int draftStep;

    /// The playing list's buttons. Shown in every place, so the list can go on while the player looks around.
    private void DrawPlaylistBar()
    {
        var runner = plugin.PlaylistRunner;
        if (runner.Current is not { } playlist) return;

        ImGui.PushID("PoseKitPlaylistBar");
        PoseKitUi.Panel(PlaylistPanel, () =>
        {
            var waiting = plugin.CoupleRelayOutbox.PendingPresetName != null;
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(PoseKitUi.Good, playlist.Name);
            ImGui.SameLine();
            ImGui.TextUnformatted($"{runner.Index + 1}/{playlist.Steps.Count}");
            ImGui.SameLine();
            ImGui.TextColored(PoseKitUi.Muted, waiting ? "Waiting for your partner..." : Playlist.StepTitle(playlist.Steps[runner.Index]));

            // One offer to the partner at a time: the next step waits for their answer.
            using (ImRaii.Disabled(waiting || !runner.CanGoBack))
            {
                if (ImGui.Button("Previous")) runner.Previous();
            }
            ImGui.SameLine();
            using (ImRaii.Disabled(waiting))
            {
                if (ImGui.Button("Again")) runner.Replay();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Plays this step once more.");
            ImGui.SameLine();
            using (ImRaii.Disabled(waiting || !runner.CanGoOn))
            {
                if (ImGui.Button("Next")) runner.Next();
            }
            ImGui.SameLine();
            if (PoseKitUi.DangerButton("Stop")) runner.Stop();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Ends the playlist. The pose you are in keeps playing.");
        });
        ImGui.PopID();
        ImGui.Spacing();
    }

    private void DrawPlaylistsPlace()
    {
        if (playlistDraft != null)
        {
            DrawPlaylistEditor(playlistDraft);
            return;
        }

        if (ImGui.Button("New playlist##PoseKitLibraryNewPlaylist"))
        {
            playlistDraft = new Playlist { Steps = [Mixes.New()] };
            draftStep = 0;
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        PoseKitUi.TextWrappedDisabled("Animations in an order you choose, played one after the other.");

        var all = plugin.Configuration.Playlists;
        var text = search.Trim();
        var shown = text.Length == 0 ? all : all.Where(each => each.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (all.FirstOrDefault(each => each.Id == pickedPlaylistId) is { } picked)
            DrawPlaylistDetail(picked);
        if (shown.Count == 0)
        {
            if (all.Count > 0) PoseKitUi.TextWrappedDisabled("No playlist matches your search.");
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var gap = MathF.Round(8f * scale);
        var wanted = Math.Clamp(plugin.Configuration.LibraryTileSize, MinTile, MaxTile) * scale;
        var width = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((width + gap) / (wanted + gap)));
        var side = MathF.Max(32f, MathF.Floor((width - gap * (columns - 1)) / columns));
        var picture = MathF.Round(side * PictureHeight);
        var size = new Vector2(side, picture + MathF.Round(ImGui.GetTextLineHeight() * 2 + 12f * scale));

        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap));
        for (var i = 0; i < shown.Count; i++)
        {
            if (i % columns != 0) ImGui.SameLine();
            DrawPlaylistTile(shown[i], size, picture);
        }
    }

    /// A playlist as a tile: the figures of its first step.
    private void DrawPlaylistTile(Playlist playlist, Vector2 size, float picture)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.PushID(playlist.Id);
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##PoseKitLibraryPlaylistTile", size);
        var hovered = ImGui.IsItemHovered();
        var max = min + size;
        var side = size.X;
        var isPicked = pickedPlaylistId == playlist.Id;
        var playing = plugin.PlaylistRunner.Current?.Id == playlist.Id;

        var drawList = ImGui.GetWindowDrawList();
        DrawTileBack(drawList, min, max, picture, PoseKitUi.Good with { W = playing ? 1f : 0.5f });
        if (plugin.Configuration.LibraryPreviews && playlist.Steps.Count > 0)
            DrawWire(plugin.Previews.Get(playlist, race => MixFiles(playlist.Steps[0], race)), min + new Vector2((side - picture) / 2, 0), picture, hovered || isPicked);

        var line = ImGui.GetTextLineHeight();
        var text = new Vector2(MathF.Round(min.X + 8f * scale), MathF.Round(max.Y - 2 * line - 6f * scale));
        var wide = MathF.Max(1f, side - 16f * scale);
        CutText(drawList, text, wide, playlist.Name, Vector4.One);
        CutText(drawList, text + new Vector2(0, line), wide,
            playing ? $"Playing {plugin.PlaylistRunner.Index + 1}/{playlist.Steps.Count}" : playlist.Steps.Count == 1 ? "1 animation" : $"{playlist.Steps.Count} animations",
            playing ? PoseKitUi.Good : PoseKitUi.Muted);
        drawList.AddRect(min, max, ImGui.GetColorU32(isPicked ? PoseKitUi.Accent : hovered ? TileBorderHovered : TileBorder), TileRounding * scale,
            ImDrawFlags.None, isPicked ? 2f : 1f);

        if (clicked)
        {
            if (!isPicked) playlistSwapped = false;
            pickedPlaylistId = playlist.Id;
        }
        if (hovered)
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(playlist.Name);
            for (var i = 0; i < Math.Min(playlist.Steps.Count, 12); i++)
                ImGui.TextColored(PoseKitUi.Muted, $"{i + 1}. {Playlist.StepTitle(playlist.Steps[i])}");
            if (playlist.Steps.Count > 12) ImGui.TextColored(PoseKitUi.Muted, "...");
            ImGui.TextColored(PoseKitUi.Muted, "Click for its buttons.");
            ImGui.EndTooltip();
        }
        ImGui.PopID();
    }

    /// The picked playlist above the tiles: its steps, each of which can start the list, and its buttons.
    private void DrawPlaylistDetail(Playlist playlist)
    {
        ImGui.PushID("PoseKitLibraryPlaylistDetail");
        PoseKitUi.Panel(RowPanel, () =>
        {
            var pairing = plugin.PairingState;
            var together = pairing.Active && !pairing.SoloPlayEnabled && pairing.Peer != null;
            var own = playlistSwapped ? 1 : 0;
            var runner = plugin.PlaylistRunner;
            var playing = runner.Current?.Id == playlist.Id;
            var waiting = plugin.CoupleRelayOutbox.PendingPresetName != null;
            var rowRight = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X - 4;

            ImGui.TextColored(PoseKitUi.Accent, playlist.Name);
            if (playlist.Steps.Count > 0 && playlist.Steps[0].Roles.Count == Mixes.RoleCount)
            {
                ImGui.SameLine();
                var roles = playlist.Steps[0].Roles;
                ImGui.TextColored(PoseKitUi.Muted, together
                    ? $"You: {roles[own].Label}, {pairing.Peer?.Name ?? "partner"}: {roles[1 - own].Label}"
                    : $"You: {roles[own].Label}");
            }

            var ready = true;
            for (var i = 0; i < playlist.Steps.Count; i++)
            {
                var step = playlist.Steps[i];
                // Alone, only this side's animation has to be there.
                var found = step.Roles.Count == Mixes.RoleCount && Mixes.Find(plugin.DiscoveredPoses, step.Roles[own]) != null &&
                            (!together || Mixes.Find(plugin.DiscoveredPoses, step.Roles[1 - own]) != null);
                ready &= found;
                var current = playing && runner.Index == i;
                ImGui.PushID(i);
                using (ImRaii.Disabled(!found || waiting))
                {
                    if (ImGui.SmallButton($"{i + 1}")) runner.Start(playlist, own, i);
                }
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Starts the playlist from here.");
                ImGui.SameLine();
                ImGui.TextColored(!found ? PoseKitUi.Bad : current ? PoseKitUi.Good : PoseKitUi.Muted,
                    found ? Playlist.StepTitle(step) : $"{Playlist.StepTitle(step)} (not in your selected mods anymore)");
                ImGui.PopID();
            }

            using (ImRaii.Disabled(playlist.Steps.Count == 0 || waiting))
            {
                if (ImGui.SmallButton(together ? "Play together##PoseKitPlaylistPlay" : "Play##PoseKitPlaylistPlay"))
                    runner.Start(playlist, own);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(!ready
                    ? "Some of its animations are missing; those steps won't play."
                    : together
                        ? "Starts with the first animation. Your partner is asked to play their role for each one, and needs the mods they are from."
                        : "Starts with the first animation, your role only. Pair with someone to play both.");

            ImGui.SameLine(0, RowItemSpacing);
            using (ImRaii.Disabled(playing))
            {
                if (ImGui.SmallButton("Swap##PoseKitPlaylistSwap")) playlistSwapped = !playlistSwapped;
            }
            ImGui.SameLine(0, RowItemSpacing);
            if (ImGui.SmallButton("Edit##PoseKitPlaylistEdit"))
            {
                playlistDraft = playlist.Clone();
                draftStep = -1;
            }

            SameLineIfFits(ImGui.CalcTextSize("Delete").X + ImGui.GetStyle().FramePadding.X * 2, rowRight);
            using (ImRaii.Disabled(!ImGui.GetIO().KeyCtrl))
            {
                if (ImGui.SmallButton("Delete##PoseKitPlaylistDelete"))
                {
                    if (playing) runner.Stop();
                    plugin.Configuration.Playlists.RemoveAll(saved => saved.Id == playlist.Id);
                    plugin.Configuration.Save();
                    pickedPlaylistId = null;
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Hold Ctrl and click to delete this playlist.");

            SameLineIfFits(ImGui.CalcTextSize("Close").X + ImGui.GetStyle().FramePadding.X * 2, rowRight, 12);
            using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero).Push(ImGuiCol.Text, PoseKitUi.Muted))
            {
                if (ImGui.SmallButton("Close##PoseKitPlaylistClose")) pickedPlaylistId = null;
            }
        });
        ImGui.PopID();
        ImGui.Spacing();
    }

    private void DrawPlaylistEditor(Playlist playlist)
    {
        var saved = plugin.Configuration.Playlists.FindIndex(other => other.Id == playlist.Id);
        PoseKitUi.CardTitle(saved >= 0 ? "Edit playlist" : "New playlist");
        PoseKitUi.CardTitleRule();

        var name = playlist.Name;
        ImGui.SetNextItemWidth(MathF.Min(360f, ImGui.GetContentRegionAvail().X));
        if (ImGui.InputTextWithHint("##PoseKitPlaylistName", "Name of the playlist", ref name, 64)) playlist.Name = name;

        var complete = playlist.Name.Trim().Length > 0 && playlist.Steps.Count > 0;
        // Changed after the loop, so a step isn't drawn half moved.
        var (move, by, remove) = (-1, 0, -1);
        for (var i = 0; i < playlist.Steps.Count; i++)
        {
            var step = playlist.Steps[i];
            var whole = step.Roles.Count == Mixes.RoleCount && step.Roles.TrueForAll(role => Mixes.Find(plugin.DiscoveredPoses, role) != null);
            complete &= whole;

            ImGui.Spacing();
            ImGui.PushID(i);
            using (ImRaii.Disabled(i == 0))
            {
                if (ImGui.SmallButton("Up")) (move, by) = (i, -1);
            }
            ImGui.SameLine(0, RowItemSpacing);
            using (ImRaii.Disabled(i == playlist.Steps.Count - 1))
            {
                if (ImGui.SmallButton("Down")) (move, by) = (i, 1);
            }
            ImGui.SameLine(0, RowItemSpacing);
            using (ImRaii.Disabled(playlist.Steps.Count == 1))
            {
                if (ImGui.SmallButton("Remove")) remove = i;
            }
            ImGui.SameLine();
            using (ImRaii.PushColor(ImGuiCol.Text, whole ? Vector4.One : PoseKitUi.Bad))
            {
                if (ImGui.Selectable($"{i + 1}. {Playlist.StepTitle(step)}##PoseKitPlaylistStep", draftStep == i))
                    draftStep = draftStep == i ? -1 : i;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(draftStep == i ? "Click to fold this animation." : "Click to change this animation.");

            if (draftStep == i)
            {
                ImGui.Indent();
                for (var role = 0; role < step.Roles.Count; role++)
                {
                    ImGui.Spacing();
                    ImGui.PushID(role);
                    DrawMixRoleEditor(step.Roles[role], role);
                    ImGui.PopID();
                }
                ImGui.Unindent();
            }
            ImGui.PopID();
        }

        if (remove >= 0)
        {
            playlist.Steps.RemoveAt(remove);
            draftStep = -1;
        }
        else if (move >= 0)
        {
            (playlist.Steps[move], playlist.Steps[move + by]) = (playlist.Steps[move + by], playlist.Steps[move]);
            if (draftStep == move) draftStep = move + by;
            else if (draftStep == move + by) draftStep = move;
        }

        ImGui.Spacing();
        if (ImGui.Button("Add an animation##PoseKitPlaylistAdd"))
        {
            // The roles keep their names and mods from the step before, since most lists stay within them.
            var step = Mixes.New();
            if (playlist.Steps.LastOrDefault() is { Roles.Count: Mixes.RoleCount } last)
            {
                for (var role = 0; role < step.Roles.Count; role++)
                    (step.Roles[role].Label, step.Roles[role].ModDirectory) = (last.Roles[role].Label, last.Roles[role].ModDirectory);
            }
            playlist.Steps.Add(step);
            draftStep = playlist.Steps.Count - 1;
            animationSearch[0] = animationSearch[1] = "";
        }
        if (plugin.Configuration.Mixes.Count > 0)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(200f * ImGuiHelpers.GlobalScale);
            if (ImGui.BeginCombo("##PoseKitPlaylistAddMix", "Add one of your mixes"))
            {
                foreach (var mix in plugin.Configuration.Mixes)
                {
                    if (!ImGui.Selectable($"{mix.Name}##{mix.Id}")) continue;
                    // A copy with an id of its own: the list doesn't change when the mix does.
                    var copy = mix.Clone();
                    copy.Id = Guid.NewGuid().ToString("N");
                    playlist.Steps.Add(copy);
                }
                ImGui.EndCombo();
            }
        }

        ImGui.Spacing();
        using (ImRaii.Disabled(!complete))
        {
            if (ImGui.Button("Save##PoseKitPlaylistSave"))
            {
                playlist.Name = playlist.Name.Trim();
                // Replaced rather than changed, so its preview is made again. One that is playing goes on as it was.
                if (saved >= 0) plugin.Configuration.Playlists[saved] = playlist;
                else plugin.Configuration.Playlists.Add(playlist);
                plugin.Configuration.Save();
                pickedPlaylistId = playlist.Id;
                playlistSwapped = false;
                playlistDraft = null;
            }
        }
        if (!complete && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Give it a name, and pick an animation for both roles of every step (the ones in red aren't done).");
        ImGui.SameLine();
        if (ImGui.Button("Cancel##PoseKitPlaylistCancel")) playlistDraft = null;
    }
}
