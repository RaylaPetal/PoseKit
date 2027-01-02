using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PoseKit.Bones;
using PoseKit.Library;
using PoseKit.Pairing;
using PoseKit.Penumbra;

namespace PoseKit.Windows;

/// <summary>
/// PoseKit's window: the discovered animations and saved presets, filtered to what the character can play where it is
/// (see ILibraryContext), with places to look on the left and tiles of what's there beside them. Wide, the tools
/// (pairing, offset, Together, Bone Align) sit in a rail on the right; narrow, they fold above the animations.
/// </summary>
public sealed partial class QuickLibraryWindow : Window, IDisposable
{
    private static readonly LibraryTypeFilter[] TypeFilters =
        [LibraryTypeFilter.All, LibraryTypeFilter.Solo, LibraryTypeFilter.Couple, LibraryTypeFilter.FxF, LibraryTypeFilter.MxF, LibraryTypeFilter.Group];

    private static string FilterLabel(LibraryTypeFilter filter) => filter == LibraryTypeFilter.Group ? "3+" : filter.ToString();

    private readonly Plugin plugin;
    private readonly LibraryView view = new();
    private string search = "";

    public QuickLibraryWindow(Plugin plugin) : base($"PoseKit v{Plugin.Version}###PoseKitQuickLibrary")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(320, 300),
            MaximumSize = new Vector2(1800, 1400),
        };
        Size = new Vector2(1040, 700);
        SizeCondition = ImGuiCond.FirstUseEver;

        this.plugin = plugin;

        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.Cog,
            Priority = 0,
            ShowTooltip = () => ImGui.SetTooltip("PoseKit Settings"),
            Click = _ => plugin.ToggleConfigUi(),
        });
    }

    public void Dispose() { }

    private bool Searching => search.Trim().Length > 0;

    public override void Draw()
    {
        PoseKitUi.PaintWindowBackground();
        using var theme = PoseKitUi.PushTheme();

        var context = LibraryContextResolver.Resolve(plugin);
        DrawHeader(context);

        // Wide enough: the tools sit in a rail beside the animations, each scrolling by itself. Narrower, the window is
        // the compact library: the pairing strip and folded tools above the animations.
        if (ImGui.GetContentRegionAvail().X >= WideWidth)
        {
            var avail = ImGui.GetContentRegionAvail();
            var visible = ImGui.BeginChild("##PoseKitLibraryMain", new Vector2(avail.X - RailWidth - ImGui.GetStyle().ItemSpacing.X, 0), false,
                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            if (visible)
            {
                if (context is FurnitureContextBase seat) SeatPanel.Draw(plugin, seat);
                DrawBrowser(context);
            }
            ImGui.EndChild();

            ImGui.SameLine();
            if (PoseKitUi.BeginCard("##PoseKitLibraryRail", new Vector2(RailWidth, 0)))
                DrawRail();
            PoseKitUi.EndCard();
            return;
        }

        DrawPairingStrip();
        if (context is FurnitureContextBase furniture)
            SeatPanel.Draw(plugin, furniture);

        if (PoseKitUi.TintedHeader("Adjust##PoseKitLibraryAdjust", PoseKitUi.HeaderAdjust, ImGuiTreeNodeFlags.DefaultOpen))
        {
            PresetButtonsPanel.DrawGizmoToggle(plugin);
            if (plugin.PairingState.Active)
            {
                // Right-aligned on the gizmo line.
                const string overrideLabel = "Override";
                var width = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(overrideLabel).X;
                ImGui.SameLine();
                var x = ImGui.GetWindowContentRegionMax().X - width;
                if (ImGui.GetCursorPosX() < x) ImGui.SetCursorPosX(x);
                PairingPanel.DrawOverrideToggle(plugin, overrideLabel);
            }
            if (plugin.BoneAlignOffered) BoneAlignPanel.Draw(plugin, compact: true);
            else PresetButtonsPanel.DrawQuickTurns(plugin);
            ImGui.Spacing();
        }
        // Folded, so the animations keep the room until one of these is wanted.
        if (PoseKitUi.TintedHeader("Live offset##PoseKitLibraryOffset", PoseKitUi.HeaderAdjust))
        {
            // Its gizmo toggle is also in Adjust above.
            ImGui.PushID("PoseKitLibraryOffset");
            PresetButtonsPanel.DrawOffsets(plugin);
            ImGui.PopID();
            ImGui.Spacing();
        }
        if (plugin.SlappyBridge.Installed && PoseKitUi.TintedHeader($"{Slappy.SlappyBridge.Name}##PoseKitLibrarySlappy", PoseKitUi.HeaderAdjust))
        {
            SlappyPanel.Draw(plugin, separator: false);
            ImGui.Spacing();
        }
        if (PoseKitUi.TintedHeader("Together##PoseKitLibraryTogether", PoseKitUi.HeaderAdjust))
        {
            TogetherPanel.Draw(plugin, withSlappy: false);
            ImGui.Spacing();
        }

        DrawBrowser(context);
    }

    private const float WideWidth = 900f;
    private const float RailWidth = 300f;

    /// What PoseKit depends on and where the character is (which decides what is listed), then the tools: Resync,
    /// Unlock while locked, Freecam, Settings and the support links.
    private void DrawHeader(ILibraryContext context)
    {
        ImGui.AlignTextToFramePadding();
        PoseKitUi.DrawDependencyStatus(plugin);
        ImGui.SameLine(0, 16);
        ImGui.TextColored(PoseKitUi.Accent, context.Name.ToUpperInvariant());
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Where your character is. The library lists what can play from there.");

        const string resyncLabel = "Resync##PoseKitHeaderResync";
        const string settingsLabel = "Settings##PoseKitHeaderSettings";
        var freecamLabel = plugin.FreeCam.Enabled ? "Freecam on##PoseKitHeaderFreecam" : "Freecam##PoseKitHeaderFreecam";
        const string unlockLabel = "Unlock##PoseKitHeaderUnlock";
        var locked = plugin.PoseLock.IsLocked;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        const float donateGap = 14f;
        var toolsWidth = PoseKitUi.ButtonWidth(resyncLabel) + PoseKitUi.ButtonWidth(freecamLabel) + PoseKitUi.ButtonWidth(settingsLabel) + spacing * 2
                         + (locked ? PoseKitUi.ButtonWidth(unlockLabel) + spacing : 0)
                         + donateGap + SupportLinks.Width;
        var toolsX = ImGui.GetWindowContentRegionMax().X - toolsWidth;
        PoseKitUi.SameLineIfFits(toolsWidth);
        if (ImGui.GetCursorPosX() < toolsX)
            ImGui.SetCursorPosX(toolsX);

        if (ImGui.Button(resyncLabel))
            plugin.EmoteSync.Sync();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Restart every nearby player's emote together, on your screen.\n" +
                             "To match only your partner's to yours without restarting anything, use Sync with partner.");
        ImGui.SameLine();
        if (locked)
        {
            PresetButtonsPanel.DrawUnlockButton(plugin, "PoseKitHeaderUnlock");
            ImGui.SameLine();
        }
        if (PoseKitUi.ToggleButton(freecamLabel, plugin.FreeCam.Enabled))
            plugin.FreeCam.Toggle();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(plugin.FreeCam.Status);
        ImGui.SameLine();
        if (ImGui.Button(settingsLabel))
            plugin.ToggleConfigUi();

        ImGui.SameLine(0, donateGap);
        SupportLinks.Draw();

        if (plugin.FreeCam.Enabled)
            ImGui.TextColored(PoseKitUi.Good, "Freecam: WASD move · E/Q up/down · right-drag look");
        ImGui.Spacing();
    }

    private void DrawRail()
    {
        PoseKitUi.CardTitle("Pairing");
        PoseKitUi.CardTitleRule();
        PairingPanel.Draw(plugin);

        ImGui.Spacing();
        PoseKitUi.SectionHeader("Live Offset");
        PresetButtonsPanel.DrawOffsets(plugin);

        // Right under the offset: with it installed, lining bodies up is its job.
        if (plugin.SlappyBridge.Installed)
        {
            ImGui.Spacing();
            PoseKitUi.SectionHeader(Slappy.SlappyBridge.Name);
            SlappyPanel.Draw(plugin, separator: false);
        }

        ImGui.Spacing();
        PoseKitUi.SectionHeader("Together");
        TogetherPanel.Draw(plugin, withSlappy: false);

        if (!plugin.BoneAlignOffered) return;
        ImGui.Spacing();
        PoseKitUi.SectionHeader("Bone Align");
        BoneAlignPanel.Draw(plugin);
    }

    private void DrawPairingStrip()
    {
        var state = plugin.PairingState;
        var localPlayer = Plugin.ObjectTable.LocalPlayer;

        if (state.Active && state.Peer is { } peer)
        {
            PoseKitUi.StatusDot(PoseKitUi.Good, state.IsGroup ? $"IN A GROUP OF {state.Members.Count + 1}" : $"PAIRED WITH {peer}");
            var unpairLabel = state.IsGroup ? "Leave##PoseKitLibraryUnpair" : "Unpair##PoseKitLibraryUnpair";
            ImGui.SameLine();
            var unpairX = ImGui.GetWindowContentRegionMax().X - PoseKitUi.ButtonWidth(unpairLabel);
            if (ImGui.GetCursorPosX() < unpairX) ImGui.SetCursorPosX(unpairX);
            if (ImGui.SmallButton(unpairLabel))
                plugin.PairingListener.Unpair();
            PairingPanel.DrawMembers(plugin);
            PairingPanel.DrawInviteMore(plugin, compact: true);

            PairingPanel.DrawIncomingRelay(plugin, compact: true);
            PairingPanel.DrawOutgoingRelay(plugin, compact: true);

            // This side's pick, waiting for the partner's.
            var queue = plugin.CoupleQueueService;
            if (queue.QueuedSelectionName is { } mine)
            {
                // Each on its own line: wrapped text continued on the same line would start at the right edge and
                // wrap one character per line.
                ImGui.PushTextWrapPos(ImGui.GetContentRegionMax().X - 4);
                ImGui.TextColored(PoseKitUi.Accent, $"You queued: {mine}");
                var waiting = queue.WaitingFor;
                ImGui.TextColored(PoseKitUi.Muted, $"Waiting for {(waiting.Count > 0 ? PairingListener.Names(waiting) : peer.Name)} to pick.");
                ImGui.PopTextWrapPos();
            }

            // A member picked and this side hasn't: their animation's options, to play along.
            if (queue.QueuedSelectionName == null)
            {
                foreach (var (member, theirs) in queue.Picks)
                {
                    ImGui.PushID(member.TellAddress);
                    if (PoseKitUi.TintedHeader($"{member.Name} picked: {theirs}###PoseKitLibraryPartnerPick", PoseKitUi.HeaderPartnerPick))
                        PairingPanel.DrawQuickPick(plugin, theirs);
                    ImGui.PopID();
                }
            }
        }
        else if (PairingPanel.DrawPendingInvite(plugin, compact: true) || PairingPanel.DrawOutgoingInvite(plugin, compact: true))
        {
            // Drawn by the shared invite prompts.
        }
        else if (PairingTargets.TryGetTargetedIdentity(localPlayer) is { } target)
        {
            if (PoseKitUi.WideButton($"Pair with {target.Name}##PoseKitLibraryPairTarget"))
                plugin.PairingListener.InitiatePairing(target);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Send a PoseKit pairing invite to {target}.");
        }
        else
        {
            return;
        }

        ImGui.Spacing();
    }


    /// The type filters, then Rescan and the search on the same line when they fit.
    private void DrawToolbar(int count)
    {
        var filter = plugin.Configuration.LibraryTypeFilter;
        for (var i = 0; i < TypeFilters.Length; i++)
        {
            var option = TypeFilters[i];
            var label = FilterLabel(option);
            if (i > 0) PoseKitUi.SameLineIfFits(ImGui.CalcTextSize(label).X + 28f);
            var clicked = PoseKitUi.PillTab(label, option == filter);
            if (option == LibraryTypeFilter.Group && ImGui.IsItemHovered()) ImGui.SetTooltip("Animations for three or more people. The couple filters leave these out.");
            if (!clicked || option == filter) continue;
            plugin.Configuration.LibraryTypeFilter = option;
            plugin.Configuration.Save();
        }

        const float searchMin = 150f;
        PoseKitUi.SameLineIfFits(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X + searchMin);
        bool rescan;
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            rescan = ImGui.Button($"{FontAwesomeIcon.Sync.ToIconString()}##PoseKitLibraryRescan");
        if (rescan) plugin.RefreshPenumbraPoses();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Re-scan your selected Penumbra mods for poses and animations, e.g. after adding or updating a mod.");

        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##PoseKitLibrarySearch", placeId == PresetsPlace ? "Search presets..." : $"Search {count} animations...", ref search, 128);
        ImGui.Spacing();
    }

    /// One place to look: a list of its own, or a mod.
    private sealed record Place(string Id, string Name, int Count, Vector4 Color, FontAwesomeIcon? Icon = null,
        LibraryView.ModBlock? Fits = null, LibraryView.ModBlock? DoesntFit = null)
    {
        public bool IsMod => Fits != null || DoesntFit != null;
    }

    private const string AllPlace = "all", RecentPlace = "recent", FavoritesPlace = "favorites", PresetsPlace = "presets", ModPlace = "mod|";

    private string placeId = AllPlace;

    private void DrawBrowser(ILibraryContext context)
    {
        var filter = plugin.Configuration.LibraryTypeFilter;
        var presets = LibraryView.GetPresets(plugin.PresetManager.Presets, context, search, filter);
        var penumbra = plugin.PenumbraIpc.IsAvailable;
        var tree = penumbra
            ? view.GetTree(plugin.LibraryIndex, plugin.LibraryIndexVersion, plugin.PairingTags.Version, plugin.Configuration, context, search, filter)
            : [];
        var doesntFit = penumbra ? view.DoesntFit : [];
        var favorites = penumbra ? view.Favorites : [];
        var allTree = penumbra ? view.AllTree : [];
        var allDoesntFit = penumbra ? view.AllDoesntFit : [];
        var recent = penumbra
            ? view.GetRecent(plugin.LibraryIndex, plugin.LibraryIndexVersion, plugin.RecentPlays.Get(RecentPlays.KeyFor(plugin.PairingState)),
                plugin.Configuration, context, search)
            : [];

        var places = PlacesOf(tree, doesntFit, allTree.Sum(CountOf) + allDoesntFit.Sum(CountOf), recent.Count, favorites.Count, presets.Count);
        // The chosen place stays chosen while a search or the seat hides it, so it is back when they end.
        var place = places.FirstOrDefault(p => p.Id == placeId);

        // Too narrow for two columns: the places become one picker above the list.
        var narrow = ImGui.GetContentRegionAvail().X < 480f;
        if (narrow)
        {
            DrawPlacePicker(places, place);
        }
        else
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6f, 6f));
            var visible = ImGui.BeginChild("##PoseKitLibraryPlaces", new Vector2(MathF.Min(230f, ImGui.GetContentRegionAvail().X * 0.34f), 0), true);
            ImGui.PopStyleVar();
            if (visible) DrawPlaces(places, place);
            ImGui.EndChild();
            ImGui.SameLine();
        }

        ImGui.BeginGroup();
        DrawPlaylistBar();
        // Presets bring their own search and filters.
        if (placeId == PresetsPlace) PresetButtonsPanel.DrawToolbar(plugin);
        else DrawToolbar(place?.Count ?? 0);

        var collectionId = plugin.PenumbraIpc.TryGetLocalPlayerCollectionId();
        var picked = SelectedRow(context);
        // The picked animation's buttons stay under the tiles, at the height they had last frame.
        var below = picked == null ? 0f : detailHeight + ImGui.GetStyle().ItemSpacing.Y;

        // Its own scroll position per place.
        if (ImGui.BeginChild($"##PoseKitLibraryList{placeId}", new Vector2(0, -below), false))
        {
            ResizeTilesOnCtrlWheel();
            if (!penumbra) PoseKitUi.TextWrappedDisabled("Penumbra not found — animation discovery unavailable.");
            if (place == null) DrawNothingHere(places.Count > 1);
            else if (place.Id == PresetsPlace) PresetButtonsPanel.DrawPresets(plugin);
            else if (place.Id == MixesPlace) DrawMixesPlace();
            else if (place.Id == PlaylistsPlace) DrawPlaylistsPlace();
            else if (place.Id == RecentPlace) DrawGrid(recent, collectionId);
            else if (place.Id == FavoritesPlace && favorites.Count == 0 && !Searching)
                PoseKitUi.TextWrappedDisabled("No favorites here yet. Hover an animation and click its star to keep it in this list.");
            else if (place.Id == FavoritesPlace) DrawGrid(favorites, collectionId);
            else if (place.IsMod) DrawModPlace(place, filter, collectionId);
            else if (place.Count > 0) DrawAll(allTree, allDoesntFit, filter, collectionId);
            else if (penumbra) DrawNothingHere(false);
        }
        ImGui.EndChild();

        if (picked != null) DrawDetail(picked, collectionId);
        ImGui.EndGroup();
    }

    private List<Place> PlacesOf(List<LibraryView.ModBlock> tree, List<LibraryView.ModBlock> doesntFit, int all, int recent, int favorites, int presets)
    {
        var places = new List<Place>
        {
            new(AllPlace, "All animations", all, PoseKitUi.Accent, FontAwesomeIcon.ListUl),
        };
        if (recent > 0)
        {
            var pairing = plugin.PairingState;
            var title = RecentPlays.KeyFor(pairing) == null ? "Recent" : pairing.IsGroup ? "Recent with this group" : $"Recent with {pairing.Members[0].Name}";
            places.Add(new Place(RecentPlace, title, recent, PoseKitUi.HeaderRecent, FontAwesomeIcon.History));
        }
        // Always there, so it is clear where a starred animation goes.
        places.Add(new Place(FavoritesPlace, "Favorites", favorites, PoseKitUi.HeaderFavorites, FontAwesomeIcon.Star));
        places.Add(new Place(PresetsPlace, "Presets", presets, PoseKitUi.HeaderPresets, FontAwesomeIcon.Bookmark));
        places.Add(new Place(MixesPlace, "Mixes", plugin.Configuration.Mixes.Count, PoseKitUi.Info, FontAwesomeIcon.Random));
        places.Add(new Place(PlaylistsPlace, "Playlists", plugin.Configuration.Playlists.Count, PoseKitUi.Good, FontAwesomeIcon.ListOl));

        var others = doesntFit.ToDictionary(mod => mod.Mod);
        places.AddRange(tree.Select(mod => (mod.Mod, Fits: (LibraryView.ModBlock?)mod, Other: others.GetValueOrDefault(mod.Mod)))
            .Concat(doesntFit.Where(mod => tree.All(fits => fits.Mod != mod.Mod)).Select(mod => (mod.Mod, Fits: (LibraryView.ModBlock?)null, Other: (LibraryView.ModBlock?)mod)))
            .OrderBy(mod => mod.Mod.ModName, StringComparer.OrdinalIgnoreCase)
            .Select(mod => new Place(ModPlace + mod.Mod.ModDirectory, mod.Mod.ModName, CountOf(mod.Fits) + CountOf(mod.Other), PoseKitUi.Muted, null, mod.Fits, mod.Other)));
        return places;
    }

    private static int CountOf(LibraryView.ModBlock? mod) => mod?.Animations.Sum(animation => animation.Rows.Count) ?? 0;

    private static readonly Vector4 ModPlaceText = new(0.86f, 0.84f, 0.92f, 1f);
    private static readonly Vector4 PlaceHovered = new(1f, 1f, 1f, 0.07f);

    /// Each place as a pill: its icon, its name cut before the count (mod names are often longer than the
    /// column), and how many animations it holds here.
    private void DrawPlaces(List<Place> places, Place? current)
    {
        const float pad = 9f;
        var height = ImGui.GetFrameHeight();
        var drawList = ImGui.GetWindowDrawList();
        var mods = false;
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(4f, 3f));
        foreach (var place in places)
        {
            if (place.IsMod && !mods)
            {
                PoseKitUi.SectionHeader("Mods");
                mods = true;
            }

            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            if (ImGui.InvisibleButton($"##{place.Id}", new Vector2(MathF.Max(1f, width), height))) placeId = place.Id;
            var hovered = ImGui.IsItemHovered();
            if (place.IsMod) ShareMenu.ContextMenu(plugin, (place.Fits ?? place.DoesntFit)!.Mod);

            var end = start + new Vector2(width, height);
            var isCurrent = place == current;
            if (isCurrent) drawList.AddRectFilled(start, end, ImGui.GetColorU32(PoseKitUi.AccentMuted), height / 2);
            else if (hovered) drawList.AddRectFilled(start, end, ImGui.GetColorU32(PlaceHovered), height / 2);

            var text = new Vector2(start.X + pad, start.Y + (height - ImGui.GetTextLineHeight()) / 2);
            var color = ImGui.GetColorU32(isCurrent ? Vector4.One : place.IsMod ? ModPlaceText : place.Color);
            if (place.Icon is { } icon)
            {
                using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
                    drawList.AddText(text, color, icon.ToIconString());
                text.X += ImGui.GetFontSize() + 8f;
            }

            var count = place.Count.ToString();
            var countX = end.X - pad - ImGui.CalcTextSize(count).X;
            drawList.PushClipRect(text, new Vector2(countX - 6, end.Y), true);
            drawList.AddText(text, color, place.Name);
            drawList.PopClipRect();
            drawList.AddText(new Vector2(countX, text.Y), ImGui.GetColorU32(isCurrent ? Vector4.One : PoseKitUi.Muted), count);
            if (hovered && ImGui.CalcTextSize(place.Name).X > countX - 6 - text.X)
                ImGui.SetTooltip(place.Name);
        }
    }

    private void DrawPlacePicker(List<Place> places, Place? current)
    {
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##PoseKitLibraryPlace", current == null ? "Choose where to look" : $"{current.Name}  ({current.Count})")) return;
        foreach (var place in places)
        {
            if (ImGui.Selectable($"{place.Name}  ({place.Count})##{place.Id}", place == current)) placeId = place.Id;
        }
        ImGui.EndCombo();
    }

    private void DrawNothingHere(bool elsewhere)
    {
        if (placeId != AllPlace)
        {
            PoseKitUi.TextWrappedDisabled(Searching ? "Nothing here matches your search." : "Nothing here right now.");
            if (elsewhere && ImGui.Button("Look in all animations")) placeId = AllPlace;
        }
        else if (Searching || plugin.Configuration.LibraryTypeFilter != LibraryTypeFilter.All)
            PoseKitUi.TextWrappedDisabled("Nothing matches your search or filter.");
        else if (plugin.DiscoveredPoses.Count == 0)
            PoseKitUi.TextWrappedDisabled("No mods selected — pick some in PoseKit's Settings.");
        else
            PoseKitUi.TextWrappedDisabled("Nothing here can play from where you are.");
    }

    private void DrawAll(List<LibraryView.ModBlock> tree, List<LibraryView.ModBlock> doesntFit, LibraryTypeFilter filter, Guid? collectionId)
    {
        DrawBucketTitle(filter, fits: true, tree.Count);
        foreach (var mod in tree) DrawMod(mod, collectionId);
        if (!DoesntFitOpen(doesntFit.Sum(CountOf), tree.Count == 0)) return;
        foreach (var mod in doesntFit) DrawMod(mod, collectionId);
    }

    private void DrawMod(LibraryView.ModBlock mod, Guid? collectionId)
    {
        ImGui.Spacing();
        using (ImRaii.PushColor(ImGuiCol.Text, PoseKitUi.Accent))
        {
            if (ImGui.Selectable($"{mod.Mod.ModName}##PoseKitLibraryMod{mod.Mod.ModDirectory}")) placeId = ModPlace + mod.Mod.ModDirectory;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Show only this mod.");
        ShareMenu.ContextMenu(plugin, mod.Mod);
        DrawAnimations(mod, collectionId);
    }

    private void DrawModPlace(Place place, LibraryTypeFilter filter, Guid? collectionId)
    {
        var mod = (place.Fits ?? place.DoesntFit)!;
        PoseKitUi.CardTitle(mod.Mod.ModName);
        ShareMenu.ContextMenu(plugin, mod.Mod);
        // The mod's settings open from the title line, so the animations come first.
        if (mod.Settings.Count > 0)
        {
            const string settingsLabel = "Settings##PoseKitLibraryModSettings";
            ImGui.SameLine();
            var x = ImGui.GetWindowContentRegionMax().X - ImGui.CalcTextSize("Settings").X - ImGui.GetStyle().FramePadding.X * 2;
            if (ImGui.GetCursorPosX() < x) ImGui.SetCursorPosX(x);
            if (ImGui.SmallButton(settingsLabel)) ImGui.OpenPopup("##PoseKitLibraryModSettingsPopup");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("This mod's options that play nothing, such as sounds.");
            // A big pack has a hundred of these: a popup sized by its contents would cover the screen.
            var scale = ImGuiHelpers.GlobalScale;
            ImGui.SetNextWindowSizeConstraints(new Vector2(320f, 0f) * scale, new Vector2(520f, 440f) * scale);
            if (ImGui.BeginPopup("##PoseKitLibraryModSettingsPopup", ImGuiWindowFlags.HorizontalScrollbar))
            {
                if (mod.Settings.Count > 12)
                {
                    ImGui.SetNextItemWidth(300f * scale);
                    ImGui.InputTextWithHint("##PoseKitLibrarySettingsSearch", $"Search {mod.Settings.Count} settings...", ref settingsSearch, 64);
                }
                ImGui.PushID(mod.Mod.ModDirectory);
                DrawModSettings(mod, collectionId);
                ImGui.PopID();
                ImGui.EndPopup();
            }
        }
        PoseKitUi.CardTitleRule();

        if (place.Fits is { } fits)
        {
            DrawBucketTitle(filter, fits: true, 1);
            DrawAnimations(fits, collectionId);
        }
        if (place.DoesntFit is { } other && DoesntFitOpen(CountOf(other), place.Fits == null))
        {
            DrawAnimations(other, collectionId);
        }
    }

    /// Only the pairing filters sort into two parts; without one there's nothing to title.
    private static void DrawBucketTitle(LibraryTypeFilter filter, bool fits, int count)
    {
        if (count == 0 || !LibraryBuckets.SectionsActive(filter)) return;
        ImGui.Spacing();
        ImGui.TextColored(fits ? PoseKitUi.HeaderFits : PoseKitUi.HeaderDoesntFit, fits ? $"FITS {filter}" : "DOESN'T FIT");
        if (!fits && ImGui.IsItemHovered())
            ImGui.SetTooltip("Tagged as something else. They can still be played, and you can click a tag to correct it.");
        ImGui.Separator();
    }

    /// What is tagged as something else stays a click away, but closed: open, its tiles read as the filter's own.
    /// It opens by itself when nothing fits, so the list is never just empty.
    private static bool DoesntFitOpen(int count, bool nothingFits)
    {
        if (count == 0) return false;
        ImGui.Spacing();
        PoseKitUi.OpenOnce("PoseKitLibraryDoesntFit", nothingFits ? "nothing fits" : null);
        var open = PoseKitUi.TintedHeader($"Doesn't fit ({count})###PoseKitLibraryDoesntFit", PoseKitUi.HeaderDoesntFit);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Tagged as something else. They can still be played, and you can right-click one to correct its tag.");
        return open;
    }

    // The view keeps its blocks until the list changes, so these last as long.
    private readonly ConditionalWeakTable<LibraryView.ModBlock, List<(string? Heading, List<LibraryView.Row> Rows)>> modRuns = [];
    private readonly ConditionalWeakTable<LibraryView.Row, string> tileTriggers = [];

    /// A mod's tiles under its option groups' names, which in most packs are the animations ("CuddleNSleep",
    /// "Standing Plaps"). A group whose name would only repeat its single option's gets no heading, and such groups
    /// in a row share one run of tiles instead of taking a line each.
    private void DrawAnimations(LibraryView.ModBlock mod, Guid? collectionId)
    {
        foreach (var (heading, rows) in modRuns.GetValue(mod, RunsOf))
        {
            if (heading != null)
            {
                ImGui.Spacing();
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(PoseKitUi.Muted, heading);
                ImGui.PopTextWrapPos();
            }
            DrawGrid(rows, collectionId, underHeading: heading != null);
        }
    }

    private static List<(string? Heading, List<LibraryView.Row> Rows)> RunsOf(LibraryView.ModBlock mod)
    {
        var runs = new List<(string? Heading, List<LibraryView.Row> Rows)>();
        foreach (var animation in mod.Animations)
        {
            var headed = !animation.Group.IsImplicit && (animation.Rows.Count > 1 || animation.Group.Name != animation.Rows[0].Entry.DisplayName);
            if (headed) runs.Add((animation.Group.Name, animation.Rows));
            else if (runs.Count > 0 && runs[^1].Heading == null) runs[^1].Rows.AddRange(animation.Rows);
            else runs.Add((null, [.. animation.Rows]));
        }
        return runs;
    }

    private string settingsSearch = "";

    /// The mod's options that play nothing (sound add-ons and the like), so they can be switched without the main
    /// window. Local only: a temporary setting like any library change, never sent to the partner, and kept
    /// through plays since those only clear options claiming the same animations. Doesn't enable a disabled mod;
    /// playing one of its animations does.
    private void DrawModSettings(LibraryView.ModBlock mod, Guid? collectionId)
    {
        if (mod.Settings.Count == 0) return;

        var filter = mod.Settings.Count > 12 ? settingsSearch.Trim() : "";
        foreach (var setting in mod.Settings)
        {
            var group = setting.Group;
            if (filter.Length > 0 && !group.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !setting.Options.Exists(option => option.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                continue;
            ImGui.PushID(group.Name);
            if (setting.IsSingle)
            {
                var selected = group.Options.FirstOrDefault(option => group.Selected.Contains(option.Name));
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(group.Name);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(Math.Min(180f, ImGui.GetContentRegionAvail().X));
                if (ImGui.BeginCombo("##PoseKitLibrarySettingCombo", selected?.Name ?? "None"))
                {
                    foreach (var option in setting.Options)
                    {
                        if (ImGui.Selectable(option.Name, ReferenceEquals(option, selected)) && collectionId is { } cid &&
                            !ReferenceEquals(option, selected))
                            PlayDispatch.ApplyGroupChange(plugin, mod.Mod, group, [option.Name], cid, enabled: mod.Mod.Enabled);
                    }
                    ImGui.EndCombo();
                }
            }
            else
            {
                var option = setting.Options[0];
                ImGui.PushID(option.Name);
                var isOn = group.Selected.Contains(option.Name);
                if (ImGui.Checkbox($"{group.Name}: {option.Name}", ref isOn) && collectionId is { } cid)
                {
                    var selection = new HashSet<string>(group.Selected);
                    if (isOn) selection.Add(option.Name);
                    else selection.Remove(option.Name);
                    PlayDispatch.ApplyGroupChange(plugin, mod.Mod, group, selection, cid, enabled: mod.Mod.Enabled);
                }
                if (!mod.Mod.Enabled && ImGui.IsItemHovered())
                    ImGui.SetTooltip("Takes effect once you play an animation from this mod.");
                ImGui.PopID();
            }
            ImGui.PopID();
        }
        ImGui.Spacing();
    }

    private const float MinTile = 90f, MaxTile = 320f;
    private const float PictureHeight = 0.78f;

    private void ResizeTilesOnCtrlWheel()
    {
        var io = ImGui.GetIO();
        if (!io.KeyCtrl || io.MouseWheel == 0 || !ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)) return;
        plugin.Configuration.LibraryTileSize = Math.Clamp(plugin.Configuration.LibraryTileSize + io.MouseWheel * 15f, MinTile, MaxTile);
        plugin.Configuration.Save();
    }

    /// Tiles as wide as the setting asks, stretched to fill the row. Rows out of view only hold their place, so
    /// only the tiles on screen have their previews made.
    private void DrawGrid(List<LibraryView.Row> rows, Guid? collectionId, bool underHeading = false)
    {
        if (rows.Count == 0) return;

        var scale = ImGuiHelpers.GlobalScale;
        var gap = MathF.Round(8f * scale);
        var wanted = Math.Clamp(plugin.Configuration.LibraryTileSize, MinTile, MaxTile) * scale;
        var width = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((width + gap) / (wanted + gap)));
        var side = MathF.Max(32f, MathF.Floor((width - gap * (columns - 1)) / columns));
        // The picture is a little lower than it is wide, so more rows fit.
        var picture = MathF.Round(side * PictureHeight);
        var size = new Vector2(side, picture + MathF.Round(ImGui.GetTextLineHeight() * 2 + 12f * scale));

        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap));
        for (var first = 0; first < rows.Count; first += columns)
        {
            if (!ImGui.IsRectVisible(new Vector2(MathF.Max(1f, width), size.Y)))
            {
                ImGui.Dummy(new Vector2(1f, size.Y));
                continue;
            }
            for (var i = first; i < Math.Min(rows.Count, first + columns); i++)
            {
                if (i > first) ImGui.SameLine();
                DrawTile(rows[i], size, picture, collectionId, underHeading);
            }
        }
    }

    private static readonly Vector4 TileBack = new(0.105f, 0.090f, 0.140f, 1f);
    private static readonly Vector4 StageTop = new(0.060f, 0.052f, 0.082f, 1f);
    private static readonly Vector4 StageBottom = new(0.165f, 0.130f, 0.225f, 1f);
    private static readonly Vector4 StageFloor = new(1f, 1f, 1f, 0.055f);
    private static readonly Vector4 TileBorder = new(0.43f, 0.32f, 0.58f, 0.30f);
    private static readonly Vector4 TileBorderHovered = new(0.78f, 0.65f, 1f, 0.65f);
    private const float TileRounding = 4f;

    /// One colour a figure, in the option's trigger order: PoseKit's own accents.
    private static readonly Vector4[] FigureColors =
        [new(0.80f, 0.68f, 1f, 1f), new(0.38f, 0.84f, 0.76f, 1f), new(0.99f, 0.63f, 0.50f, 1f), new(0.45f, 0.70f, 0.98f, 1f)];

    /// A tile's back: the card, and on it a stage lit from below with a line in <paramref name="line"/>'s colour under it.
    private static void DrawTileBack(ImDrawListPtr drawList, Vector2 min, Vector2 max, float picture, Vector4 line)
    {
        var scale = ImGuiHelpers.GlobalScale;
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(TileBack), TileRounding * scale);
        var inset = new Vector2(MathF.Round(2f * scale));
        var (top, bottom) = (ImGui.GetColorU32(StageTop), ImGui.GetColorU32(StageBottom));
        var stageMax = new Vector2(max.X - inset.X, min.Y + picture);
        drawList.AddRectFilledMultiColor(min + inset, stageMax, top, top, bottom, bottom);
        drawList.AddRectFilled(new Vector2(min.X + inset.X, stageMax.Y), stageMax + new Vector2(0, MathF.Round(2f * scale)), ImGui.GetColorU32(line));
    }

    /// One option as a tile: its stick figures, its name, and what plays it. A click picks it, which puts its play
    /// buttons under the tiles; an option with one way to play it also plays on a double click.
    private void DrawTile(LibraryView.Row row, Vector2 size, float picture, Guid? collectionId, bool underHeading)
    {
        var entry = row.Entry;
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.PushID(entry.Id);
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##PoseKitLibraryTile", size);
        var hovered = ImGui.IsItemHovered();
        OpenTagMenuOnRightClick();
        DrawTagMenu(entry);

        var max = min + size;
        var isPicked = ReferenceEquals(selected, entry);
        var drawList = ImGui.GetWindowDrawList();
        var side = size.X;
        var pairingColor = PoseKitUi.PairingColor(entry.Pairing);
        DrawTileBack(drawList, min, max, picture, pairingColor with { W = 0.85f });
        DrawPreview(entry, min + new Vector2((side - picture) / 2, 0), picture, hovered || isPicked);

        var line = ImGui.GetTextLineHeight();
        var text = new Vector2(MathF.Round(min.X + 8f * scale), MathF.Round(max.Y - 2 * line - 6f * scale));
        var wide = MathF.Max(1f, side - 16f * scale);
        CutText(drawList, text, wide, underHeading ? entry.DisplayName : TileTitle(entry), row.Favorite ? PoseKitUi.Favorite : Vector4.One);
        // The pairing tag, in words at the end of the second line.
        var tag = entry.Pairing.TagText();
        var tagWide = ImGui.CalcTextSize(tag).X;
        drawList.AddText(text + new Vector2(wide - tagWide, line), ImGui.GetColorU32(Vector4.Lerp(pairingColor, Vector4.One, 0.35f)), tag);
        CutText(drawList, text + new Vector2(0, line), MathF.Max(1f, wide - tagWide - 8f * scale),
            tileTriggers.GetValue(row, r => string.Join(" + ", r.Triggers.Select(PlayDispatch.TriggerButtonText))), PoseKitUi.Muted);

        // A pick waiting in the queue outlines its tile in the pick's colour.
        var border = TilePick(row) switch
        {
            PoseKitUi.PickState.Own => PoseKitUi.Accent,
            PoseKitUi.PickState.Partner => PoseKitUi.Info,
            PoseKitUi.PickState.Both => PoseKitUi.Good,
            _ => isPicked ? PoseKitUi.Accent : hovered ? TileBorderHovered : TileBorder,
        };
        drawList.AddRect(min, max, ImGui.GetColorU32(border), TileRounding * scale, ImDrawFlags.None, isPicked || border.W >= 1f ? 2f : 1f);

        // The star answers clicks itself, so it doesn't also pick the tile.
        var starSize = new Vector2(ImGui.GetFrameHeight());
        var starMin = new Vector2(max.X - starSize.X - 4f * scale, min.Y + 4f * scale);
        var overStar = hovered && ImGui.IsMouseHoveringRect(starMin, starMin + starSize);
        if (hovered || row.Favorite)
        {
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            {
                var star = FontAwesomeIcon.Star.ToIconString();
                drawList.AddText(starMin + (starSize - ImGui.CalcTextSize(star)) / 2,
                    ImGui.GetColorU32(row.Favorite ? PoseKitUi.Favorite : Vector4.One with { W = overStar ? 1f : 0.55f }), star);
            }
        }

        if (clicked && overStar)
        {
            Favorites.Toggle(plugin.Configuration, entry.Mod, entry.Group, entry.Option);
        }
        else if (clicked)
        {
            if (!isPicked) detailHeight = ImGui.GetTextLineHeightWithSpacing() * 3;
            selected = entry;
            selectedVersion = plugin.LibraryIndexVersion;
        }

        if (hovered && !overStar)
        {
            if (row.Triggers.Count == 1 && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                Play(entry, row.Triggers[0], collectionId);
            DrawTileTooltip(row);
        }
        else if (overStar)
        {
            ImGui.SetTooltip(row.Favorite ? "Remove from favorites" : "Add to favorites");
        }
        ImGui.PopID();
    }

    /// Outside its group's heading, a short option name ("Dom", "Option 2") says little without the group.
    private static string TileTitle(LibraryEntry entry) =>
        entry.Group.IsImplicit || entry.DisplayName.Length >= 12 || entry.Group.Name == entry.DisplayName
            ? entry.DisplayName
            : $"{entry.Group.Name}: {entry.DisplayName}";

    private void DrawTileTooltip(LibraryView.Row row)
    {
        var entry = row.Entry;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 26f);
        ImGui.TextUnformatted(entry.DisplayName);
        ImGui.TextColored(PoseKitUi.Muted, Favorites.Context(entry.Mod, entry.Group));
        if (entry.Option.Description.Trim() is { Length: > 0 } description)
            ImGui.TextUnformatted(description);
        ImGui.TextColored(PoseKitUi.Muted, row.Triggers.Count == 1
            ? "Click for its play button, or double-click to play. Right-click to tag or share."
            : "Click for its play buttons. Right-click to tag or share.");
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    /// The strongest pick among the tile's triggers. Only a pairing queues picks.
    private PoseKitUi.PickState TilePick(LibraryView.Row row)
    {
        if (!plugin.PairingState.Active) return PoseKitUi.PickState.None;
        var queue = plugin.CoupleQueueService;
        if (queue.QueuedSelectionName == null && !queue.Picks.Any()) return PoseKitUi.PickState.None;

        var best = PoseKitUi.PickState.None;
        foreach (var trigger in row.Triggers)
        {
            var pick = PoseKitUi.GetPickState(plugin, PlayDispatch.DescribeTriggerLabel(row.Entry.Mod, row.Entry.Option, trigger));
            if (pick > best) best = pick;
        }
        return best;
    }

    /// The option's figures at a still moment, moving under the mouse or when picked; an hourglass while they are made.
    private void DrawPreview(LibraryEntry entry, Vector2 at, float side, bool move)
    {
        if (plugin.Configuration.LibraryPreviews) DrawWire(plugin.Previews.Get(entry), at, side, move);
    }

    private static void DrawWire(Wires.Wire? wire, Vector2 at, float side, bool move)
    {
        var drawList = ImGui.GetWindowDrawList();
        if (wire is not { Figures.Count: > 0 })
        {
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            {
                var icon = (wire == null ? FontAwesomeIcon.HourglassHalf : FontAwesomeIcon.Question).ToIconString();
                drawList.AddText(at + (new Vector2(side) - ImGui.CalcTextSize(icon)) / 2, ImGui.GetColorU32(PoseKitUi.Muted with { W = 0.5f }), icon);
            }
            return;
        }

        var longest = 0f;
        foreach (var figure in wire.Figures) longest = MathF.Max(longest, figure.Duration);
        var time = move ? (float)ImGui.GetTime() : longest * 0.35f;
        // The floor they stand on.
        var metre = side / wire.Fit.Side;
        var floor = at + Wires.WireView.Floor(wire.Fit) * side;
        for (var step = 0; step < 28; step++)
        {
            var angle = step * MathF.Tau / 28;
            drawList.PathLineTo(floor + new Vector2(MathF.Cos(angle) * 0.75f, MathF.Sin(angle) * 0.2f) * metre);
        }
        drawList.PathFillConvex(ImGui.GetColorU32(StageFloor));

        var thick = MathF.Max(1.5f, side / 80f);
        var inside = ImGui.GetColorU32(StageTop);
        for (var i = 0; i < wire.Figures.Count; i++)
        {
            var figure = wire.Figures[i];
            var color = ImGui.GetColorU32(FigureColors[i % FigureColors.Length]);
            for (var l = 0; l < Wires.WireClip.Lines.Length; l++)
            {
                var (from, to) = Wires.WireClip.Lines[l];
                var (a, b) = (at + Wires.WireView.Point(figure, from, time, wire.Fit) * side, at + Wires.WireView.Point(figure, to, time, wire.Fit) * side);
                // The spine is the thick line, and a dot rounds each joint.
                var width = l < Wires.WireClip.SpineLines ? thick * 1.8f : thick;
                drawList.AddLine(a, b, color, width);
                drawList.AddCircleFilled(b, width * 0.75f, color);
            }
            // The head is a ring, so a figure behind another still reads.
            var head = at + Wires.WireView.Point(figure, Wires.WireClip.Head, time, wire.Fit) * side - new Vector2(0, 0.05f * metre);
            drawList.AddCircleFilled(head, 0.1f * metre, inside);
            drawList.AddCircle(head, 0.1f * metre, color, 0, thick * 1.3f);
        }
    }

    private static void CutText(ImDrawListPtr drawList, Vector2 at, float width, string text, Vector4 color)
    {
        drawList.PushClipRect(at, at + new Vector2(width, ImGui.GetTextLineHeight()), true);
        drawList.AddText(at, ImGui.GetColorU32(color), text);
        drawList.PopClipRect();
    }

    /// The picked tile's option. Kept by entry, so it survives the list being filtered and sorted.
    private LibraryEntry? selected;
    private int selectedVersion;
    private float detailHeight;

    /// The picked option with what can play it here; null when nothing is picked or nothing of it can play here.
    private LibraryView.Row? SelectedRow(ILibraryContext context)
    {
        if (selected == null) return null;
        if (selectedVersion != plugin.LibraryIndexVersion)
        {
            // A rescan made new entries: the same option, if it is still there.
            var id = selected.Id;
            selected = plugin.LibraryIndex.FirstOrDefault(entry => entry.Id == id);
            selectedVersion = plugin.LibraryIndexVersion;
            if (selected == null) return null;
        }

        var triggers = selected.Option.Triggers.Where(trigger => context.Sections.Any(section => section.Includes(trigger))).ToList();
        return triggers.Count == 0
            ? null
            : new LibraryView.Row(selected, triggers, Favorites.IsFavorite(plugin.Configuration, selected.Mod, selected.Group, selected.Option));
    }

    private static readonly Vector4 RowPanel = new(1f, 1f, 1f, 0.035f);
    private static readonly Vector4 FavoritePanel = new(1f, 0.8f, 0.3f, 0.09f);

    /// The picked option under the tiles: where it's from, its tag, its scene and its play buttons.
    private void DrawDetail(LibraryView.Row row, Guid? collectionId)
    {
        var top = ImGui.GetCursorPosY();
        ImGui.PushID("PoseKitLibraryDetail");
        ImGui.PushID(row.Entry.Id);
        PoseKitUi.Panel(row.Favorite ? FavoritePanel : RowPanel, () => DrawRowBody(row, collectionId, Favorites.Context(row.Entry.Mod, row.Entry.Group)));
        ImGui.PopID();
        ImGui.PopID();
        detailHeight = ImGui.GetCursorPosY() - top - ImGui.GetStyle().ItemSpacing.Y;
    }

    private void Play(LibraryEntry entry, PoseTriggerHint trigger, Guid? collectionId)
    {
        // Selection is read at click time, since a play may have just changed it.
        var beforePlay = PlayDispatch.SelectOptionBeforePlay(plugin, entry.Mod, entry.Group, entry.Option, collectionId);
        PlayDispatch.ClickTrigger(plugin, entry.Mod, entry.Group, entry.Option, trigger, collectionId, beforePlay);
    }

    /// The star and the option's name as the mod has it, then its play buttons indented under the name. The
    /// author's description is in the name's tooltip.
    /// <param name="groupName">Shown above the name: the mod and group it is from.</param>
    private void DrawRowBody(LibraryView.Row row, Guid? collectionId, string? groupName)
    {
        var entry = row.Entry;
        var rowRight = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X - 4;

        // Indented past the star, so the name's wrapped lines and the buttons line up under the name.
        var starStart = ImGui.GetCursorPosX();
        if (PoseKitUi.FavoriteStar("LibraryOption", row.Favorite))
            Favorites.Toggle(plugin.Configuration, entry.Mod, entry.Group, entry.Option);
        ImGui.SameLine(0, 4);
        var indent = ImGui.GetCursorPosX() - starStart;
        ImGui.Indent(indent);
        ImGui.SetCursorPosX(starStart + indent);

        ImGui.PushTextWrapPos(ImGui.GetContentRegionMax().X - 4);
        if (groupName != null)
        {
            ImGui.TextColored(PoseKitUi.Muted, groupName);
            ImGui.SetCursorPosX(starStart + indent);
        }
        DrawChip(entry);
        ImGui.SameLine(0, RowItemSpacing);
        using (ImRaii.PushColor(ImGuiCol.Text, PoseKitUi.Favorite, row.Favorite))
            ImGui.TextUnformatted(entry.DisplayName);
        ImGui.PopTextWrapPos();
        if (ImGui.IsItemHovered() && entry.Option.Description.Trim() is { Length: > 0 } description)
            ImGui.SetTooltip(description);
        OpenTagMenuOnRightClick();
        DrawTagMenu(entry);

        if (entry.Scene is { } scene) DrawScene(row, scene, rowRight);
        else if (entry.GroupScene is { } roles) DrawGroupScene(row, roles, rowRight);

        for (var t = 0; t < row.Triggers.Count; t++)
        {
            var trigger = row.Triggers[t];
            var pick = PoseKitUi.GetPickState(plugin, PlayDispatch.DescribeTriggerLabel(entry.Mod, entry.Option, trigger));
            var text = PlayDispatch.TriggerButtonText(trigger);
            if (t > 0) SameLineIfFits(ImGui.CalcTextSize(text).X + ImGui.GetStyle().FramePadding.X * 2, rowRight);
            using (PoseKitUi.PushPickButtonStyle(pick))
            {
                if (ImGui.SmallButton($"{text}##PoseKitLibraryPlay{t}"))
                    Play(entry, trigger, collectionId);
            }
            PoseKitUi.DrawPickBadge(pick);
        }

        const string close = "Close";
        SameLineIfFits(ImGui.CalcTextSize(close).X + ImGui.GetStyle().FramePadding.X * 2, rowRight, 12);
        using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero).Push(ImGuiCol.Text, PoseKitUi.Muted))
        {
            if (ImGui.SmallButton($"{close}##PoseKitLibraryCloseDetail")) selected = null;
        }
        ImGui.Unindent(indent);
    }

    private const string TagMenuId = "##PoseKitTagMenu";

    private static void OpenTagMenuOnRightClick()
    {
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup(TagMenuId);
    }

    /// The animation's pairing as a chip in front of its name. Clicking it opens the tag menu.
    private static void DrawChip(LibraryEntry entry)
    {
        if (PoseKitUi.PairingChip("PoseKitLibraryChip", entry.Pairing))
            ImGui.OpenPopup(TagMenuId);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(entry.PairingSource switch
            {
                PairingSource.Player => "You set this. Click to change it.",
                PairingSource.Alignment => "From the body parts you aligned on this animation. Click to change it.",
                PairingSource.ActWords => "Its name states the act. Click to change it.",
                PairingSource.ReliableWords => "Read from its name. Click to change it.",
                PairingSource.Author => "Declared by the mod's author. Click to change it.",
                PairingSource.IdenticalAnimation => "Declared by the mod's author for the same animation in another mod. Click to change it.",
                PairingSource.Name => "Stated in the animation's name. Click to change it.",
                _ => "Assumed from its name, which doesn't say for sure. Click to change it.",
            });
        }
        OpenTagMenuOnRightClick();
    }

    private static readonly (string Label, CouplePairing State)[] TagChoices =
    [
        ("FxF", CouplePairing.FxF),
        ("MxF", CouplePairing.MxF),
        ("M/F x F", CouplePairing.Either),
        ("Solo", CouplePairing.Solo),
    ];

    private void DrawTagMenu(LibraryEntry entry)
    {
        if (!ImGui.BeginPopup(TagMenuId)) return;

        if (entry.AnimationKey == null)
        {
            ImGui.TextColored(PoseKitUi.Muted, "Still reading this animation's files...");
        }
        else
        {
            if (plugin.ContactObservations.TryGet(entry.AnimationKey) is { } measured && measured.Suggestion.TagText() is var suggested)
            {
                ImGui.TextColored(PoseKitUi.Muted,
                    $"Measured: {BodyParts.DisplayName(measured.A)} near {BodyParts.DisplayName(measured.B)}");
                if (ImGui.Selectable($"Use suggested tag: {suggested}"))
                    plugin.PairingTags.SetPlayerTag(entry, measured.Suggestion);
                ImGui.Separator();
            }

            foreach (var (label, state) in TagChoices)
            {
                if (ImGui.Selectable(label, entry.Pairing == state && entry.PairingSource == PairingSource.Player))
                    plugin.PairingTags.SetPlayerTag(entry, state);
            }
            using (ImRaii.Disabled(entry.PairingSource != PairingSource.Player))
            {
                if (ImGui.Selectable("Clear my tag"))
                    plugin.PairingTags.SetPlayerTag(entry, null);
            }
        }
        ImGui.Separator();
        ShareMenu.DrawItems(plugin, entry.Mod);
        ImGui.EndPopup();
    }

    /// Scenes the player swapped this session, so a choice survives the list redrawing.
    private readonly HashSet<string> swappedScenes = [];

    /// Who plays what, with one click to offer it. The trigger buttons below stay for playing along
    /// the usual way.
    private void DrawScene(LibraryView.Row row, Scene scene, float rowRight)
    {
        var pairing = plugin.PairingState;
        if (!pairing.Active || pairing.SoloPlayEnabled || pairing.Peer is not { } peer) return;

        var entry = row.Entry;
        var swapped = swappedScenes.Contains(entry.Id);
        var own = swapped ? scene.Other : scene.Dominant;
        var theirs = swapped ? scene.Dominant : scene.Other;

        ImGui.TextColored(PoseKitUi.Muted, $"You: {own.Label} ({PlayDispatch.TriggerButtonText(own.Trigger)})");
        const float gap = 8;
        var partnerText = $"{peer.Name}: {theirs.Label} ({PlayDispatch.TriggerButtonText(theirs.Trigger)})";
        SameLineIfFits(ImGui.CalcTextSize(partnerText).X, rowRight, gap);
        ImGui.TextColored(PoseKitUi.Muted, partnerText);

        var canPlay = row.Triggers.Contains(own.Trigger);
        using (ImRaii.Disabled(!canPlay || plugin.CoupleRelayOutbox.PendingPresetName != null))
        {
            if (ImGui.SmallButton("Play together##PoseKitLibraryPlayTogether"))
                PlayDispatch.OfferScene(plugin, entry.Mod, entry.Group, entry.Option, own, theirs);
        }
        if (!canPlay && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Your side of this animation can't play from where you are. Try swapping.");

        ImGui.SameLine(0, RowItemSpacing);
        if (ImGui.SmallButton("Swap##PoseKitLibrarySwapScene"))
        {
            if (!swappedScenes.Add(entry.Id))
                swappedScenes.Remove(entry.Id);
        }
    }

    /// Which role of a scene for three or four the player took, when not the first.
    private readonly Dictionary<string, int> groupSceneRole = [];

    /// A scene for three or four: this side's role (click to take the next), who gets the others, and one click to
    /// offer it to them all. Shown only with enough members for its roles.
    private void DrawGroupScene(LibraryView.Row row, IReadOnlyList<SceneRole> roles, float rowRight)
    {
        var pairing = plugin.PairingState;
        if (!pairing.Active || pairing.SoloPlayEnabled || pairing.Members.Count < roles.Count - 1) return;

        var entry = row.Entry;
        var own = groupSceneRole.GetValueOrDefault(entry.Id) % roles.Count;
        ImGui.TextColored(PoseKitUi.Muted, $"You: {roles[own].Label} ({PlayDispatch.TriggerButtonText(roles[own].Trigger)})");
        var next = 0;
        foreach (var member in pairing.Members.Take(roles.Count - 1))
        {
            if (next == own) next++;
            var text = $"{member.Name}: {roles[next].Label} ({PlayDispatch.TriggerButtonText(roles[next].Trigger)})";
            SameLineIfFits(ImGui.CalcTextSize(text).X, rowRight, 8);
            ImGui.TextColored(PoseKitUi.Muted, text);
            next++;
        }

        var canPlay = row.Triggers.Contains(roles[own].Trigger);
        using (ImRaii.Disabled(!canPlay || plugin.CoupleRelayOutbox.PendingPresetName != null))
        {
            if (ImGui.SmallButton("Play together##PoseKitLibraryPlayGroupScene"))
                PlayDispatch.OfferGroupScene(plugin, entry.Mod, entry.Group, entry.Option, roles, own);
        }
        if (!canPlay && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Your role of this animation can't play from where you are. Try another role.");

        ImGui.SameLine(0, RowItemSpacing);
        if (ImGui.SmallButton("Other role##PoseKitLibraryGroupSceneRole"))
            groupSceneRole[entry.Id] = (own + 1) % roles.Count;
    }

    private const float RowItemSpacing = 6;

    /// Continues the line only when an item this wide still fits before the row's right edge.
    private static void SameLineIfFits(float width, float rowRight, float spacing = RowItemSpacing)
    {
        if (ImGui.GetItemRectMax().X + spacing + width <= rowRight)
            ImGui.SameLine(0, spacing);
    }

}
