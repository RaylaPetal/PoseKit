using System;
using System.Collections.Generic;
using System.Linq;
using PoseKit.Pairing;
using PoseKit.Penumbra;

namespace PoseKit.Library;

/// <summary>One side of a mix: a name for it and the animation it plays, by the names the scan gives.</summary>
public sealed class MixRole
{
    public string Label { get; set; } = "";
    public string ModDirectory { get; set; } = "";

    /// Empty for a mod's always-active files.
    public string Group { get; set; } = "";
    public string Option { get; set; } = "";

    /// PlayDispatch.TriggerText of the trigger that plays it.
    public string Trigger { get; set; } = "";

    public MixRole Clone() => (MixRole)MemberwiseClone();
}

/// <summary>
/// A scene the player put together: an animation for each of two people, from any mods. Saved in Configuration.
/// A saved one is never changed in place; an edit replaces it, so what is kept by its identity (previews) is made again.
/// </summary>
public sealed class Mix
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<MixRole> Roles { get; set; } = [];

    public Mix Clone() => new() { Id = Id, Name = Name, Roles = Roles.Select(role => role.Clone()).ToList() };
}

public static class Mixes
{
    public const int RoleCount = 2;

    public static Mix New() => new()
    {
        Roles = [new MixRole { Label = "Dom" }, new MixRole { Label = "Sub" }],
    };

    /// The role's animation among the scanned mods; null when the mod, the option or its trigger is gone.
    public static (PoseModInfo Mod, PoseModGroup Group, PoseModOption Option, PoseTriggerHint Trigger)? Find(IEnumerable<PoseModInfo> mods, MixRole role)
    {
        foreach (var mod in mods)
        {
            if (mod.ModDirectory != role.ModDirectory) continue;
            foreach (var group in mod.Groups)
            {
                if (role.Group.Length == 0 ? !group.IsImplicit : group.IsImplicit || group.Name != role.Group) continue;
                foreach (var option in group.Options)
                {
                    if (option.Name != role.Option || !LibraryIndex.Plays(option)) continue;
                    foreach (var trigger in option.Triggers)
                        if (PlayDispatch.TriggerText(trigger) == role.Trigger) return (mod, group, option, trigger);
                }
            }
        }
        return null;
    }

    /// Plays <paramref name="own"/> on this side. While paired (and not solo) the partner is offered the other role
    /// first, the way a scene's Play together does, and this side plays once they accept. Their side finds the
    /// animation among their own mods, so they need the mod it is from.
    public static void Play(Plugin plugin, Mix mix, int own)
    {
        if (mix.Roles.Count != RoleCount || Find(plugin.DiscoveredPoses, mix.Roles[own]) is not { } mine)
        {
            Plugin.ChatGui.PrintError($"[PoseKit] \"{mix.Name}\" can't play: your side's animation isn't in your selected mods anymore.");
            return;
        }

        void PlayOwn()
        {
            // Selection is read when it plays, since a play may have just changed it.
            var collectionId = plugin.PenumbraIpc.TryGetLocalPlayerCollectionId();
            PlayDispatch.PlayOptionTrigger(plugin, mine.Mod, mine.Group, mine.Option, mine.Trigger, collectionId,
                PlayDispatch.SelectOptionBeforePlay(plugin, mine.Mod, mine.Group, mine.Option, collectionId));
        }

        var pairing = plugin.PairingState;
        if (!pairing.Active || pairing.SoloPlayEnabled || pairing.Peer == null)
        {
            PlayOwn();
            return;
        }

        var other = mix.Roles[1 - own];
        if (Find(plugin.DiscoveredPoses, other) is not { } theirs)
        {
            Plugin.ChatGui.PrintError($"[PoseKit] \"{mix.Name}\" can't play together: {other.Label}'s animation isn't in your selected mods anymore.");
            return;
        }
        var name = $"{mix.Name} (you: {other.Label}, {PlayDispatch.TriggerButtonText(theirs.Trigger)})";
        plugin.CoupleRelayOutbox.StartRole(name, PlayDispatch.HashesFor(theirs.Mod, theirs.Group, theirs.Option, theirs.Trigger), PlayOwn);
    }
}
