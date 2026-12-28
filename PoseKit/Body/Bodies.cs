using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.SubKinds;

namespace PoseKit.Body;

public enum BodyKind
{
    Unknown,
    Self,
    Partner,
    /// One of the player's own, on this screen only.
    Companion,
    /// Someone else in a GPose scene (another plugin's actor, a bystander's copy).
    Actor,
    /// Another player who shares what their body does (seen-by-others): drawn here, never acted on or sent to.
    Watched,
}

/// <summary>
/// Who the body features may touch, in one place: this player, the members of the pairing or group (the picked one is
/// "the partner"), the player's companions and, in
/// GPose, the actors there. It answers the two questions everything asks: who is "the other body" now (the partner, or
/// whoever the player picked instead), and is what happens with them the partner's business (synced) or this screen's
/// only. In GPose it also knows each character's copy, which is what is drawn there.
/// </summary>
/// <remarks>
/// S&amp;G special-cased its actors as "a second partner" first, and its comments list the bugs that caused. Here every
/// "the partner" read goes through <see cref="Other"/> (`DpsSessions.PartnerActor`) and every send through
/// <see cref="Synced"/> (`BodySync`), so a companion is just another body. Framework thread, except
/// <see cref="Drawn"/>, which the render thread reads.
/// </remarks>
public sealed unsafe class Bodies
{
    private readonly Func<nint> self;
    private readonly Func<nint> partner;
    private readonly Companions.Companions companions;
    private readonly StandIns pool;
    private readonly BodyRegistry registry;
    // A GPose actor's genitals as set in the panel, while GPose lasts (0: as it looks).
    private readonly Dictionary<nint, int> genitals = [];

    // Original character to its GPose copy, while GPose lasts: replaced whole, never changed.
    private static volatile Dictionary<nint, nint> drawn = [];
    private readonly List<(nint Actor, string Name)> actors = [];
    private nint with;

    public Bodies(Func<nint> self, Func<nint> partner, Companions.Companions companions, StandIns pool, BodyRegistry registry)
    {
        this.registry = registry;
        this.self = self;
        this.partner = partner;
        this.companions = companions;
        this.pool = pool;
    }

    // As of the last tick: the writers ask from the render thread, where the object table isn't to be walked.
    private nint selfNow, partnerNow;
    private nint[] membersNow = [];

    /// Every member's character that is here, the picked one included (set by the plugin: the body channel knows them).
    public Func<nint[]>? MemberActors { get; set; }

    /// The members here now, as of the last tick.
    public nint[] Members => membersNow;

    public nint Self => selfNow;

    /// The picked member's character, 0 when not paired or not near.
    public nint Partner => partnerNow;

    /// Who the player picked to be with instead of the partner: a companion, or an actor in GPose. 0: the partner.
    /// Checked every tick, so someone gone is no longer picked.
    public nint With
    {
        get => with;
        set => with = value != 0 && KindOf(value) is BodyKind.Companion or BodyKind.Actor ? value : 0;
    }

    /// The other body in everything the player does: who they picked, else the partner.
    public nint Other => With is var w && w != 0 ? w : Partner;

    /// What happens with the other body is also the partner's to hear: false while someone of this screen's own is picked.
    public bool Synced => With == 0;

    public BodyKind KindOf(nint actor)
    {
        if (actor == 0) return BodyKind.Unknown;
        if (actor == Self) return BodyKind.Self;
        if (actor == Partner || Array.IndexOf(membersNow, actor) >= 0) return BodyKind.Partner;
        if (companions.Is(actor)) return BodyKind.Companion;
        foreach (var (other, _) in actors)
            if (other == actor) return BodyKind.Actor;
        return IsWatched?.Invoke(actor) == true ? BodyKind.Watched : BodyKind.Unknown;
    }

    /// Whether a character is one of the sharing players being watched (set by <c>BodySharing</c>).
    public Func<nint, bool>? IsWatched { get; set; }

    public string NameOf(nint actor)
    {
        if (actor == Self) return "You";
        if (companions.Of(actor) is { } c) return c.Name;
        foreach (var (other, name) in actors)
            if (other == actor) return name;
        return CharacterOf(actor)?.Name.TextValue is { Length: > 0 } n ? n : "someone";
    }

    /// Everyone but the player that a DPS can be with or between, as the DPS row lists them.
    public List<(nint Actor, string Name, BodyKind Kind)> Others()
    {
        var list = new List<(nint, string, BodyKind)>();
        if (Partner is var p && p != 0) list.Add((p, NameOf(p), BodyKind.Partner));
        foreach (var member in membersNow)
            if (member != 0 && member != Partner) list.Add((member, NameOf(member), BodyKind.Partner));
        foreach (var c in companions.All)
            if (c.Shown) list.Add((c.Address, c.Name, BodyKind.Companion));
        foreach (var (actor, name) in actors) list.Add((actor, name, BodyKind.Actor));
        return list;
    }

    /// A GPose actor's genitals as the player set them there: 0 as it looks, 1 none, 2 a penis, 3 a soft one.
    public int GenitalOf(nint actor) => genitals.GetValueOrDefault(actor);

    public void SetGenital(nint actor, int which)
    {
        if (KindOf(actor) != BodyKind.Actor) return;
        if (which <= 0) genitals.Remove(actor);
        else genitals[actor] = which;
        registry.SetSentMode(actor, which switch { 1 => PenisMode.None, 2 => PenisMode.Erect, 3 => PenisMode.Flaccid, _ => null });
    }

    public static IPlayerCharacter? CharacterOf(nint actor)
    {
        if (actor == 0) return null;
        foreach (var obj in Plugin.ObjectTable)
            if (obj.Address == actor) return obj as IPlayerCharacter;
        return null;
    }

    /// The character that is drawn for this one: its GPose copy while GPose lasts, else itself. Every skeleton read goes
    /// through here (<see cref="Bones.Pose"/>), so sessions, crouch levels and hands stay keyed by the character they
    /// began on, and go on with its copy on entering GPose and with itself on leaving.
    public static nint Drawn(nint actor) => drawn.Count > 0 && drawn.TryGetValue(actor, out var copy) ? copy : actor;

    public static bool InGpose => drawn.Count > 0 || Plugin.ClientState.IsGPosing;

    /// Every tick: GPose's copies matched to their characters by name, and whoever else is in the scene listed.
    public void Tick()
    {
        selfNow = self();
        partnerNow = partner();
        membersNow = MemberActors?.Invoke() ?? [];
        if (!Plugin.ClientState.IsGPosing)
        {
            if (drawn.Count > 0) drawn = [];
            if (actors.Count > 0) actors.Clear();
            foreach (var actor in genitals.Keys) registry.SetSentMode(actor, null);
            genitals.Clear();
            if (with != 0 && (KindOf(with) is not BodyKind.Companion || companions.Of(with) is not { Shown: true })) with = 0;
            return;
        }
        var map = new Dictionary<nint, nint>();
        actors.Clear();
        var copies = new List<IPlayerCharacter>();
        foreach (var obj in Plugin.ObjectTable)
            if (obj.ObjectIndex >= 200 && obj is IPlayerCharacter pc && !companions.Is(obj.Address) && !pool.Owns(obj.Address)) copies.Add(pc);
        var nameless = 0;
        foreach (var copy in copies)
        {
            var name = copy.Name.TextValue;
            IPlayerCharacter? original = null;
            if (name.Length > 0)
                foreach (var obj in Plugin.ObjectTable)
                    if (obj.ObjectIndex < 200 && obj is IPlayerCharacter pc && pc.Name.TextValue == name && pc.HomeWorld.RowId == copy.HomeWorld.RowId)
                    {
                        original = pc;
                        break;
                    }
            // The player's and the partner's copies stand in for them; anyone else in the scene is an actor of its own.
            if (original != null && (original.Address == Self || original.Address == Partner || Array.IndexOf(membersNow, original.Address) >= 0) && !map.ContainsKey(original.Address)) map[original.Address] = copy.Address;
            else actors.Add((copy.Address, name.Length > 0 ? name : $"Actor {++nameless}"));
        }
        var now = drawn;
        var same = now.Count == map.Count;
        if (same)
            foreach (var (from, to) in map)
                if (!now.TryGetValue(from, out var was) || was != to)
                {
                    same = false;
                    break;
                }
        if (!same) drawn = map;
        if (with != 0 && KindOf(with) is not (BodyKind.Companion or BodyKind.Actor)) with = 0;
    }

    /// Unload: nothing is drawn as anything else any more.
    public static void Forget() => drawn = [];
}
