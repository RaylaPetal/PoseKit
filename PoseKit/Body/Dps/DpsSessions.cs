using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using PoseKit.Pairing;
using PoseKit.Presets;

namespace PoseKit.Body.Dps;

/// <summary>
/// This player's DPS: at most one with each other body, and several at once with different ones (a hand on one member,
/// the mouth on another). Started from the library when an animation names the act, from the Together panel's DPS row,
/// or by a member (being paired is the consent); this side waits for its pose, lines itself up for a pussy or anus when
/// it is in no other DPS, then hands the link to the writers. Each ends by itself when the two are more than 5 m apart
/// for 0.6 s, the other is gone for 6 s, they left the pairing or this player's pose changes; either side can end it,
/// and an end is sent. Each of a body's parts is in one DPS at a time (<see cref="PartsOf"/>).
/// </summary>
public sealed unsafe class DpsSessions : IDisposable
{
    private const float FarApart = 5f, FarFor = 0.6f, GoneFor = 6f, ArmFor = 30f, SteadyFor = 0.5f, BodiesWithin = 18f;

    private enum Phase { Arming, LiningUp, On }

    private sealed class Session
    {
        public PartnerIdentity? Peer;
        public nint Partner;
        public string PartnerName = "";
        /// Who asked for it, in words for the DPS window.
        public string StartedBy = "you";
        public Spot Spot;
        public bool IGive;
        // A mouth or a hand on the giver's anus instead (a rimjob, fingering it); both hands on the one shaft (S&G lets the
        // other hand join a hand DPS on the same shaft; still one DPS with that body here).
        public bool Anal;
        public bool BothHands;
        public bool Local;
        /// It came with an animation (a library play here or on the partner's side): nobody is moved or knelt for it.
        public bool FromPlay;
        public Phase Phase;
        public double Since;
        public PoseIdentifier? Pose;
        public double PoseSince;
        public double FarSince = -1, GoneSince = -1;
    }

    /// One of this player's DPS, for the window's list.
    public sealed record Running(nint Partner, string Name, Spot Spot, bool IGive, bool On, bool Anal, bool BothHands, string Words, string StartedBy, bool Local);

    private readonly Plugin plugin;
    private readonly BodyRegistry registry;
    private readonly BodyPipeline pipeline;
    private readonly DpsState state;
    private readonly DpsLineUp lineUp;
    private readonly PenisSoft penisSoft;
    private readonly BodySync sync;
    private readonly SpotEditor spots;
    private readonly List<Session> sessions = [];
    private readonly Dictionary<nint, PenisMode?> sentModes = [];
    private Session? lining;
    // The picked member's character as last found (0: none, or not here).
    private nint picked;

    /// A DPS has started (its link as this screen has it).
    public event Action<DpsLink>? Started;

    /// A DPS has ended, with why in words.
    public event Action<DpsLink, string>? Ended;

    public DpsSessions(Plugin plugin, BodyRegistry registry, BodyPipeline pipeline, DpsState state, DpsLineUp lineUp, PenisSoft penisSoft, BodySync sync,
        SpotEditor spots)
    {
        this.plugin = plugin;
        this.registry = registry;
        this.pipeline = pipeline;
        this.state = state;
        this.lineUp = lineUp;
        this.penisSoft = penisSoft;
        this.sync = sync;
        this.spots = spots;

        // A member's genitals as they sent them, on whichever character they are now (null: as it looks again).
        sync.AddProfileKey("pm", OwnMode, (actor, value) =>
        {
            if (value == null) sentModes.Remove(actor);
            else sentModes[actor] = int.TryParse(value, out var m) && m is >= -1 and <= 1 ? (PenisMode)m : null;
            registry.SetSentMode(actor, sentModes.GetValueOrDefault(actor));
        });
        watchedKnot = sync.AddProfileKey("k", OwnKnot, ParseKnot);
        for (var i = 0; i < SpotEditor.Count; i++)
        {
            var which = i;
            watchedHoles[i] = sync.AddProfileKey($"h{i}", () => spots.Own((Spot)which)?.Encode(), value => value == null ? (DpsHole?)null : DpsHole.Decode(value));
        }
        sync.OnEvent("start", OnPartnerStart);
        sync.OnEvent("end", OnPartnerEnd);
        sync.OnEvent("sh", OnPartnerSelf);
        sync.PartnerAway += () => Array.Clear(partnerSelf);
        sync.MemberDps += OnMemberDps;
        sync.MemberDpsState += OnMemberDpsState;
        sync.DpsWords = OwnDpsWords;
        // For those watching (seen-by-others) and the other members: both hands as they are, since a watcher may
        // arrive at any time.
        sync.AddSharedState("sh", () => ownSelf[0] == 0 && ownSelf[1] == 0 ? null : $"{ownSelf[0]},{ownSelf[1]}", (who, _, value) =>
        {
            var parts = value?.Split(',');
            if (parts is { Length: 2 } && int.TryParse(parts[0], out var l) && l is >= 0 and <= 2 && int.TryParse(parts[1], out var r) && r is >= 0 and <= 2 && (l | r) != 0)
                watchedSelf[who] = [l, r];
            else watchedSelf.Remove(who);
        });
    }

    // Each member's and each watched body's settings, and the others' hands on themselves.
    private readonly PerBody<(bool, float, float)?> watchedKnot;
    private readonly PerBody<DpsHole?>[] watchedHoles = new PerBody<DpsHole?>[SpotEditor.Count];
    private readonly Dictionary<nint, int[]> watchedSelf = [];

    // ---------------------------------------------------------------- a hand on oneself

    // Per side: 0 off, 1 on the front, 2 on the anus. S&amp;G's hand DPS with nobody targeted; needs no partner.
    private readonly int[] ownSelf = new int[2], partnerSelf = new int[2];
    private nint selfToldTo;

    /// This player's own hand on themselves: 0 off, 1 the front (stroking, or fingering with no penis), 2 the anus.
    public int SelfHand(int side) => ownSelf[side & 1];

    /// S&amp;G's DpsCommand for a hand with nobody targeted: pressed again it stops.
    public void SetSelfHand(int side, int way)
    {
        side &= 1;
        way = Math.Clamp(way, 0, 2);
        if (way != 0)
        {
            if (Plugin.ObjectTable.LocalPlayer is not { } me) return;
            if (!Config.DpsOn)
            {
                Refuse("DPS is turned off in the settings.");
                return;
            }
            if (Lalafells.Is(me))
            {
                Refuse("DPS isn't available for Lalafells.");
                return;
            }
            // Not known yet (the body still being read): the hand waits, and the row says so.
            if (way == 1 && !HasShaftBones(me.Address) && Fingered(me.Address) == false)
            {
                Refuse("Your body has no shaft bones (it needs a body mod with them).");
                return;
            }
            // The hand is one part: a DPS it was in with someone ends.
            foreach (var s in sessions.ToArray())
                if (!s.IGive && (s.BothHands || s.Spot == (side == 0 ? Spot.LeftHand : Spot.RightHand)) && BodySpots.IsHand(s.Spot))
                    End(s, "that hand went to yourself");
        }
        if (ownSelf[side] == way) return;
        ownSelf[side] = way;
        sync.SendEvent("sh", side.ToString(), way.ToString());
    }

    private void OnPartnerSelf(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[0], out var side) || side is < 0 or > 1 || !int.TryParse(args[1], out var way) || way is < 0 or > 2) return;
        partnerSelf[side] = way;
    }

    private void SetSelfHands(nint me)
    {
        // Another member picked (or the same one back): told what this player's hands are at; theirs start from nothing.
        if (picked != selfToldTo)
        {
            selfToldTo = picked;
            Array.Clear(partnerSelf);
            if (picked != 0)
                for (var side = 0; side < 2; side++)
                    if (ownSelf[side] != 0) sync.SendEvent("sh", side.ToString(), ownSelf[side].ToString());
        }
        if (!Config.DpsOn || me == 0) Array.Clear(ownSelf);
        var list = new List<(nint, int, bool)>(2);
        var pickedSays = partnerSelf[0] != 0 || partnerSelf[1] != 0;
        for (var side = 0; side < 2; side++)
        {
            if (me != 0 && ownSelf[side] != 0) list.Add((me, side, ownSelf[side] == 2));
            if (picked != 0 && Config.DpsOn && partnerSelf[side] != 0) list.Add((picked, side, partnerSelf[side] == 2));
        }
        if (Config.DpsOn)
            foreach (var (who, hands) in watchedSelf)
            {
                // The picked member's come by their events while they are with this player, by their state otherwise.
                if (who == me || (who == picked && pickedSays) || !sync.IsSeen(who) || !DpsState.Alive(who)) continue;
                for (var side = 0; side < 2; side++)
                    if (hands[side] != 0) list.Add((who, side, hands[side] == 2));
            }
        if (list.Count == 0 && state.SelfHands.Count == 0) return;
        var same = list.Count == state.SelfHands.Count;
        for (var i = 0; same && i < list.Count; i++) same = list[i] == state.SelfHands[i];
        if (!same) state.SelfHands = list;
    }

    public void Dispose() => EndAll("", tell: false, say: false);

    private Configuration Config => plugin.Configuration;
    private static double Now => Environment.TickCount64 / 1000.0;

    /// Who the body features may touch, and who the player is with: set once by the plugin.
    public Bodies? Roster { get; set; }

    /// The other body in everything the player does: who they picked of their own (a companion, a GPose actor), else
    /// the picked member's character as last found (0: none). A member's sent settings apply to that member only
    /// (<see cref="WhoseOf"/>).
    public nint PartnerActor => Roster?.With is { } with && with != 0 ? with : picked;

    private Session? Find(nint partner) => partner == 0 ? null : sessions.Find(s => s.Partner == partner);

    /// The DPS with the picked body; with none picked and one running, that one.
    private Session? Picked => Find(PartnerActor) ?? (PartnerActor == 0 && sessions.Count == 1 ? sessions[0] : null);

    /// The picked body's session is on this screen only (with a companion, forced in Debug).
    public bool Local => Picked?.Local == true;

    // ---------------------------------------------------------------- the parts

    /// What a DPS takes up of each body: one of each at a time.
    public enum Part { LeftHand, RightHand, Mouth, Breasts, Pussy, Anus, Shaft }

    private static string PartName(Part part) => part switch
    {
        Part.LeftHand => "left hand",
        Part.RightHand => "right hand",
        Part.Mouth => "mouth",
        Part.Breasts => "breasts",
        Part.Pussy => "pussy",
        Part.Anus => "anus",
        _ => "penis",
    };

    /// The parts a DPS uses: the giver's genitals (the anus when it is licked or fingered there, the pussy when there is
    /// no shaft for it), and the receiver's spot (both hands when both are on).
    public static List<(nint Body, Part Part)> PartsOf(nint giver, nint receiver, Spot spot, bool anal, bool bothHands, bool noShaft)
    {
        var parts = new List<(nint, Part)>(3) { (giver, anal ? Part.Anus : noShaft ? Part.Pussy : Part.Shaft) };
        if (BodySpots.IsHand(spot) && bothHands)
        {
            parts.Add((receiver, Part.LeftHand));
            parts.Add((receiver, Part.RightHand));
            return parts;
        }
        parts.Add((receiver, spot switch
        {
            Spot.Pussy => Part.Pussy,
            Spot.Anus => Part.Anus,
            Spot.Mouth => Part.Mouth,
            Spot.Breasts => Part.Breasts,
            Spot.LeftHand => Part.LeftHand,
            _ => Part.RightHand,
        }));
        return parts;
    }

    private bool NoShaftAt(nint giver, Spot spot) => spot == Spot.Mouth ? OralLicks(giver) : BodySpots.IsHand(spot) && Fingered(giver) == true;

    private List<(nint Body, Part Part)> PartsOf(Session s)
    {
        var giver = s.IGive ? LocalAddress : s.Partner;
        return PartsOf(giver, s.IGive ? s.Partner : LocalAddress, s.Spot, s.Anal, s.BothHands, NoShaftAt(giver, s.Spot));
    }

    /// Every part in a DPS now, and who the DPS is with: this player's own, and the ones between others.
    public List<(nint Body, Part Part, nint With)> PartsInUse()
    {
        var used = new List<(nint, Part, nint)>();
        var me = LocalAddress;
        foreach (var s in sessions)
            foreach (var (body, part) in PartsOf(s)) used.Add((body, part, body == me ? s.Partner : me));
        foreach (var scene in scenes)
            foreach (var (body, part) in PartsOf(scene.Giver, scene.Receiver, scene.Spot, scene.Anal, false, NoShaftAt(scene.Giver, scene.Spot)))
                used.Add((body, part, body == scene.Giver ? scene.Receiver : scene.Giver));
        return used;
    }

    /// Makes room for a new DPS with <paramref name="other"/>: a part of this player's own in a DPS with someone else
    /// is taken over when the player asked (that DPS ends); a part of theirs busy with someone else refuses. Null, or
    /// why not.
    private string? TakeParts(nint me, nint other, string otherName, Spot spot, bool iGive, bool anal, bool asked)
    {
        var giver = iGive ? me : other;
        var need = PartsOf(giver, iGive ? other : me, spot, anal, false, NoShaftAt(giver, spot));
        foreach (var scene in scenes)
        {
            if (scene.Watched) continue;
            foreach (var (body, part) in PartsOf(scene.Giver, scene.Receiver, scene.Spot, scene.Anal, false, NoShaftAt(scene.Giver, scene.Spot)))
                if (body == other && need.Contains((body, part)))
                    return $"{otherName}'s {PartName(part)} is busy with {Roster?.NameOf(body == scene.Giver ? scene.Receiver : scene.Giver) ?? "someone"}.";
        }
        foreach (var s in sessions.ToArray())
        {
            if (s.Partner == other) continue;
            var clash = PartsOf(s).FirstOrDefault(used => need.Contains(used));
            if (clash.Body == 0) continue;
            if (!asked) return $"your {PartName(clash.Part)} is busy with {s.PartnerName}";
            End(s, $"your {PartName(clash.Part)} went to {otherName}");
        }
        if (asked)
            for (var side = 0; side < 2; side++)
                if (ownSelf[side] != 0 && need.Contains((me, side == 0 ? Part.LeftHand : Part.RightHand))) SetSelfHand(side, 0);
        return null;
    }

    /// The last thing a row's Start was refused for, for the DPS window; empty after a few seconds.
    public string Refused => Now - refusedAt < 8 ? refused : "";

    private string refused = "";
    private double refusedAt = -100;

    // ---------------------------------------------------------------- scenes between others

    /// A DPS between two bodies neither of which need be the player: companions, GPose actors. This screen only.
    /// <paramref name="Watched"/>: a sharing pair's own DPS as they published it (seen-by-others);
    /// <paramref name="Member"/>: one between two other members of the group, as they said. Neither is the player's to
    /// change or end, and both are left out of <see cref="Scenes"/>.
    public sealed record Scene(nint Giver, nint Receiver, Spot Spot, bool Anal, bool Watched = false, bool Member = false);

    private readonly List<Scene> scenes = [];
    public IReadOnlyList<Scene> Scenes => scenes.FindAll(s => !s.Watched && !s.Member);

    /// The DPS between other members of the group, for the window: listed, with no End.
    public IReadOnlyList<Scene> MemberScenes => scenes.FindAll(s => s.Member);

    /// The DPS of the sharing pairs being watched, as they are now: ones no longer there end, new ones begin. Nothing is
    /// said in chat and nothing is sent; a pair this screen can't draw (no shaft bones read yet, a Lalafell) waits.
    public void SetWatchedScenes(IReadOnlyList<Scene> wanted) => SetShownScenes(wanted, s => s.Watched);

    private void SetShownScenes(IReadOnlyList<Scene> wanted, Predicate<Scene> kind)
    {
        scenes.RemoveAll(s => kind(s) && !wanted.Contains(s));
        if (!Config.DpsOn) return;
        foreach (var w in wanted)
        {
            if (!kind(w) || scenes.Contains(w) || w.Giver == 0 || w.Receiver == 0 || w.Giver == w.Receiver) continue;
            if (w.Giver == LocalAddress || w.Receiver == LocalAddress) continue;
            // A watched pair is never a member: theirs comes over the pairing.
            if (w.Watched && (sync.IsMember(w.Giver) || sync.IsMember(w.Receiver))) continue;
            if (BodyRegistry.DrawnLalafell(w.Giver) || BodyRegistry.DrawnLalafell(w.Receiver)) continue;
            var isHand = BodySpots.IsHand(w.Spot);
            if (!isHand && w.Spot != Spot.Mouth && !HasShaftBones(w.Giver)) continue;
            if (isHand && !w.Anal && !HasShaftBones(w.Giver) && Fingered(w.Giver) != true) continue;
            scenes.RemoveAll(s => (s.Giver == w.Giver && s.Receiver == w.Receiver) || (s.Giver == w.Receiver && s.Receiver == w.Giver));
            scenes.Add(w);
            penisSoft.SnapHard(w.Giver);
        }
    }

    /// Starts a scene, one for each two bodies (the same two again replaces theirs). Null, or why not.
    public string? AddScene(nint giver, nint receiver, Spot spot, bool anal)
    {
        if (!Config.DpsOn) return "DPS is turned off in the settings.";
        if (giver == 0 || receiver == 0 || giver == receiver) return "Pick two different characters.";
        if (Roster == null || Roster.KindOf(giver) == BodyKind.Unknown || Roster.KindOf(receiver) == BodyKind.Unknown) return "One of them is gone.";
        if (giver == LocalAddress || receiver == LocalAddress) return "A DPS of your own is started from the row above.";
        if (Roster.KindOf(giver) == BodyKind.Partner || Roster.KindOf(receiver) == BodyKind.Partner) return "A scene is between your own companions or the actors in GPose, not the players you're paired with.";
        if (BodyRegistry.DrawnLalafell(giver) || BodyRegistry.DrawnLalafell(receiver)) return "DPS isn't available for Lalafells.";
        var isHand = BodySpots.IsHand(spot);
        anal &= spot == Spot.Mouth || isHand;
        if (!isHand && spot != Spot.Mouth && !HasShaftBones(giver)) return $"{Roster.NameOf(giver)}'s body has no shaft bones to bend (it needs a body mod with them).";
        if (isHand && !anal && !HasShaftBones(giver) && Fingered(giver) != true) return $"{Roster.NameOf(giver)}'s body has no shaft bones (it needs a body mod with them).";
        scenes.RemoveAll(s => (s.Giver == giver && s.Receiver == receiver) || (s.Giver == receiver && s.Receiver == giver));
        scenes.Add(new Scene(giver, receiver, spot, anal));
        penisSoft.SnapHard(giver);
        return null;
    }

    public void EndScene(Scene scene)
    {
        if (!scene.Watched && !scene.Member) scenes.Remove(scene);
    }

    public void EndScenes() => scenes.RemoveAll(s => !s.Watched && !s.Member);

    /// Every tick: scenes whose bodies are gone dropped, their links made (replaced only on a change).
    private void StepScenes(List<nint> actors)
    {
        if (scenes.Count == 0)
        {
            if (sceneKeys.Count > 0)
            {
                sceneKeys.Clear();
                state.SetSceneLinks([]);
            }
            return;
        }
        scenes.RemoveAll(s => !Config.DpsOn || Roster == null || !DpsState.Alive(s.Giver) || !DpsState.Alive(s.Receiver)
                              || Roster.KindOf(s.Giver) == BodyKind.Unknown || Roster.KindOf(s.Receiver) == BodyKind.Unknown);
        var keys = new List<(nint, nint, Spot, bool, bool)>();
        foreach (var s in scenes)
        {
            var noShaft = NoShaftAt(s.Giver, s.Spot);
            keys.Add((s.Giver, s.Receiver, s.Spot, s.Anal, noShaft));
            foreach (var actor in new[] { s.Giver, s.Receiver })
                if (!actors.Contains(actor)) actors.Add(actor);
        }
        if (keys.Count == sceneKeys.Count && keys.TrueForAll(sceneKeys.Contains)) return;
        sceneKeys.Clear();
        sceneKeys.AddRange(keys);
        state.SetSceneLinks(keys.ConvertAll(k => new DpsLink(k.Item1, k.Item2, k.Item3, HoleFor(k.Item2, LocalAddress, k.Item3), k.Item4, k.Item5)));
    }

    private readonly List<(nint, nint, Spot, bool, bool)> sceneKeys = [];

    // ---------------------------------------------------------------- other members' DPS

    /// One DPS a member said they are in: with whom, the spot, whether they give.
    private sealed record MemberLink(PartnerIdentity With, Spot Spot, bool Gives, bool Anal);

    private readonly Dictionary<PartnerIdentity, List<MemberLink>> memberDps = [];

    private static bool ReadStart(string[] args, out Spot spot, out bool gives, out bool anal, out bool both, out bool withPlay)
    {
        (spot, gives, anal, both, withPlay) = (Spot.Pussy, false, false, false, false);
        if (args.Length < 2 || !int.TryParse(args[0], out var which) || which is < 0 or > 5) return false;
        spot = (Spot)which;
        gives = args[1] == "t";
        anal = args.Length > 2 && args[2] == "1";
        both = args.Length > 3 && args[3] == "1";
        withPlay = args.Length > 4 && args[4] == "1";
        return true;
    }

    /// A start or end between two other members, as the first says it: shown at once; their state lines put right
    /// whatever was missed.
    private void OnMemberDps(PartnerIdentity from, PartnerIdentity to, string verb, string[] args)
    {
        if (!memberDps.TryGetValue(from, out var list)) memberDps[from] = list = [];
        list.RemoveAll(l => l.With.Equals(to));
        if (verb == "end")
        {
            if (memberDps.TryGetValue(to, out var theirs)) theirs.RemoveAll(l => l.With.Equals(from));
            return;
        }
        if (ReadStart(args, out var spot, out var gives, out var anal, out _, out _)) list.Add(new MemberLink(to, spot, gives, anal));
    }

    /// A member's DPS whole, from their state line (null: none).
    private void OnMemberDpsState(PartnerIdentity from, string? words)
    {
        var list = new List<MemberLink>();
        foreach (var word in words?.Split(',') ?? [])
        {
            var parts = word.Split('.');
            // One with this player isn't listed here: that is a session of this player's own.
            if (parts.Length < 4 || sync.MemberOfHash(parts[0]) is not { } with || with.Equals(from)) continue;
            if (!int.TryParse(parts[1], out var which) || which is < 0 or > 5 || parts[2] is not ("t" or "b")) continue;
            list.Add(new MemberLink(with, (Spot)which, parts[2] == "t", parts[3] == "1"));
        }
        if (list.Count == 0) memberDps.Remove(from);
        else memberDps[from] = list;
    }

    /// This player's own DPS for the state line (<see cref="BodySync.DpsWords"/>).
    private string? OwnDpsWords()
    {
        var words = sessions.Where(s => !s.Local && s.Peer != null)
            .Select(s => $"{SyncOutbox.Hash(s.Peer!.Value)}.{(int)s.Spot}.{(s.IGive ? "t" : "b")}.{(s.Anal ? 1 : 0)}.{(s.BothHands ? 1 : 0)}");
        var text = string.Join(',', words);
        return text.Length > 0 ? text : null;
    }

    /// Every tick: what the members say they are in with each other, as scenes on this screen.
    private void StepMemberScenes()
    {
        if (memberDps.Count == 0 && !scenes.Exists(s => s.Member)) return;
        var pairing = plugin.PairingState;
        foreach (var gone in memberDps.Keys.Where(who => !pairing.Active || !pairing.IsMember(who)).ToList()) memberDps.Remove(gone);
        var wanted = new List<Scene>();
        foreach (var (who, list) in memberDps)
        {
            var a = sync.ActorOf(who);
            if (a == 0) continue;
            foreach (var link in list)
            {
                var b = pairing.IsMember(link.With) ? sync.ActorOf(link.With) : 0;
                if (b == 0 || b == a || wanted.Exists(s => (s.Giver == a && s.Receiver == b) || (s.Giver == b && s.Receiver == a))) continue;
                var anal = link.Anal && (link.Spot == Spot.Mouth || BodySpots.IsHand(link.Spot));
                // The same one as last tick stays the same record, so it isn't started over.
                var scene = new Scene(link.Gives ? a : b, link.Gives ? b : a, link.Spot, anal, Member: true);
                wanted.Add(scene);
            }
        }
        SetShownScenes(wanted, s => s.Member);
    }

    /// Whose settings move this character (S&amp;G's MineFor, StyleFor, PairSentNone): see <see cref="BodyWhose"/>. Every
    /// member is a partner here, picked or not.
    public BodyWhose WhoseOf(nint actor) =>
        actor == 0 ? BodyWhose.Anyone
        : actor == LocalAddress ? BodyWhose.Mine
        : sync.IsMember(actor) ? sync.HasProfile(actor) ? BodyWhose.Partner : BodyWhose.PartnerSentNone
        : sync.IsWatched(actor) ? sync.HasWatchedProfile(actor) ? BodyWhose.Watched : BodyWhose.WatchedSentNone
        : BodyWhose.Anyone;

    /// True while a DPS of this player's (or its start) is going on, with anyone.
    public bool Active => sessions.Count > 0;

    /// The DPS with the picked body: its spot and whether this player gives, for the row; null when none.
    public (Spot Spot, bool IGive, bool On, string Partner, bool Anal, bool BothHands)? Current =>
        Picked is { } s ? (s.Spot, s.IGive, s.Phase == Phase.On, s.PartnerName, s.Anal, s.BothHands) : null;

    /// Every DPS of this player's, for the window.
    public List<Running> All => sessions.ConvertAll(s =>
        new Running(s.Partner, s.PartnerName, s.Spot, s.IGive, s.Phase == Phase.On, s.Anal, s.BothHands, WordsOf(s), s.StartedBy, s.Local));

    private string WordsOf(Session s) => Describe(s.Spot, s.IGive, s.Anal, s.IGive ? LocalAddress : s.Partner);

    /// The picked body's DPS in words ("your penis, their pussy"), and who asked for it; empty when none.
    public string Words => Picked is { } s ? WordsOf(s) : "";
    public string StartedBy => Picked?.StartedBy ?? "";

    /// Whether a hand DPS on <paramref name="giver"/> fingers rather than strokes: no penis on them (S&amp;G's Fingered,
    /// a partner's as sent); null while not known.
    public bool? Fingered(nint giver)
    {
        if (giver == 0 || Body.ForReading(giver) == null) return null;
        if (BodyRegistry.DrawnLalafell(giver)) return false;
        return registry.KnownModeOf(giver) is { } mode ? mode == PenisMode.None : null;
    }

    private readonly Dictionary<nint, bool> penisWas = [];

    /// A mouth on <paramref name="giver"/> licks their pussy rather than a shaft (S&amp;G's OralLickOf): no shaft bones at
    /// all, or a woman with no penis drawn. A man with the bones has a shaft, shown or not. Being read again: as last read.
    public bool OralLicks(nint giver)
    {
        if (giver == 0) return false;
        var body = Body.ForReading(giver);
        if (body == null || !DpsState.Chain(body, out _, out _)) return true;
        var mode = registry.KnownModeOf(giver);
        bool? shown = mode is { } m ? m != PenisMode.None : null;
        if (shown is { } now)
        {
            if (penisWas.Count > 64) penisWas.Clear();
            penisWas[giver] = now;
        }
        else if (penisWas.TryGetValue(giver, out var was)) shown = was;
        return BodyRegistry.DrawnFemale(giver) && shown != true;
    }

    /// What the hands writer (DpsHands) can do: finger, and stroke with both hands at once.
    private static readonly bool Fingering = true, TwoHands = true;

    /// For words only (asked before the models are read): fingered, or not known yet and drawn as a woman.
    /// No penis on them, as far as can be told now: the row offers a hand or a mouth on them, not a shaft.
    public bool NoPenis(nint actor) => actor != 0 && FingeredInWords(actor);

    private bool FingeredInWords(nint giver) => Fingered(giver) ?? (giver != 0 && BodyRegistry.DrawnFemale(giver) && !BodyRegistry.DrawnLalafell(giver));

    /// The giver has shaft bones to bend (S&amp;G checks the bones, not what's drawn: a body mod with them).
    private static bool HasShaftBones(nint giver) => Body.ForReading(giver) is { } body && DpsState.Chain(body, out _, out _);

    // ---------------------------------------------------------------- the profile

    private string? OwnMode() => Plugin.ObjectTable.LocalPlayer is { } me ? ((int)registry.ReadModeOf(me.Address)).ToString() : null;

    private string? OwnKnot() => Config.DpsKnot
        ? $"1,{BodySync.Number(Config.DpsKnotAt)},{BodySync.Number(Config.DpsKnotGive)}"
        : null;

    private static (bool, float, float)? ParseKnot(string? value)
    {
        var parts = value?.Split(',');
        if (parts is not { Length: 3 } || !BodySync.TryNumber(parts[1], out var at) || !BodySync.TryNumber(parts[2], out var give)) return null;
        return (parts[0] == "1", Math.Clamp(at, 0f, 40f), Math.Clamp(give, 0.5f, 10f));
    }

    private static nint LocalAddress => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    public (bool On, float AtCm, float GiveCm) KnotOf(nint actor) =>
        actor == LocalAddress ? (Config.DpsKnot, Config.DpsKnotAt, Config.DpsKnotGive)
        : WhoseOf(actor) is BodyWhose.Partner or BodyWhose.Watched && watchedKnot[actor] is { } k ? k : (false, 4f, 2.5f);

    // ---------------------------------------------------------------- starting

    /// From a library play: the spot the names state, if any; who gives from the bodies, then the role's words, then the
    /// row's choice. Only while paired (and not solo), with the picked member.
    public void StartFromPlay(string optionName, string groupName, string modName, bool? roleGives)
    {
        var pairing = plugin.PairingState;
        if (Config.DpsOn && Roster?.With is { } with && with != 0 && Plugin.ObjectTable.LocalPlayer is { } self && Bodies.CharacterOf(with) is { } mine)
        {
            // With someone of this screen's own: the same, here only.
            if (DpsActs.Read(optionName, groupName, modName) is { } named && WhoGives(self.Address, with, named, roleGives) is { } gives)
                Start(self, mine, named.Spot, gives, named.Anal, local: true, announce: false, fromRow: false, fromPlay: true);
            return;
        }
        if (!Config.DpsOn || !pairing.Active || pairing.SoloPlayEnabled) return;
        if (DpsActs.Read(optionName, groupName, modName) is not { } act) return;
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return;
        if (PartnerFinder.Resolve(pairing, me, out _) is not { } other) return;
        if (WhoGives(me.Address, other.Address, act, roleGives) is not { } iGive) return;
        Start(me, other, act.Spot, iGive, act.Anal, local: false, announce: true, fromRow: false);
    }

    /// The DPS row: this spot, this player giving or taking as the row says, with the picked body; <paramref name="anal"/>:
    /// the mouth or a hand on the anus. As S&amp;G's row: the running one again stops it, the same spot the other way
    /// switches it over, the other hand on the same shaft joins it. A DPS with someone else goes on.
    public void StartFromRow(Spot spot, bool iGive, bool anal = false)
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return;
        if (!Config.DpsOn)
        {
            Refuse("DPS is turned off in the settings.");
            return;
        }
        if (Roster?.With is { } with && with != 0)
        {
            // With a companion or a GPose actor: on this screen only, nothing sent.
            if (Bodies.CharacterOf(with) is { } mine) Start(me, mine, spot, iGive, anal, local: true, announce: false, fromRow: true);
            else Refuse($"{Roster.NameOf(with)} isn't there any more.");
            return;
        }
        if (!plugin.PairingState.Active)
        {
            Refuse("Pair with someone first.");
            return;
        }
        if (PartnerFinder.Resolve(plugin.PairingState, me, out var failure) is not { } other)
        {
            Refuse(failure);
            return;
        }
        Start(me, other, spot, iGive, anal, local: false, announce: true, fromRow: true);
    }

    /// Debug: a DPS with someone on this screen only, nothing sent.
    public void ForceWith(IPlayerCharacter? target, Spot spot, bool iGive, bool anal = false)
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return;
        if (target == null)
        {
            Refuse("Target a player or create the test partner first.");
            return;
        }
        Start(me, target, spot, iGive, anal, local: true, announce: false, fromRow: true);
    }

    /// Who gives: for a shaft, the one with a penis showing; for licking or fingering a pussy, the one with none (the
    /// giver is whose genitals it is); both or neither, the role's words; else the row.
    private bool? WhoGives(nint me, nint other, DpsAct act, bool? roleGives)
    {
        bool mine = registry.HasPenis(me), theirs = registry.HasPenis(other);
        if (act.NoShaft) (mine, theirs) = (!mine, !theirs);
        if (!act.Anal && mine != theirs) return mine;
        return roleGives ?? Config.DpsRowTop;
    }

    /// False when it was refused outright (nothing changed).
    private bool Start(IPlayerCharacter me, IPlayerCharacter other, Spot spot, bool iGive, bool anal, bool local, bool announce, bool fromRow, bool fromPlay = false,
        PartnerIdentity? from = null)
    {
        fromPlay |= announce && !fromRow;
        var asked = fromRow || announce;
        var by = fromRow ? "you" : announce ? "the animation you played" : from?.Name is { Length: > 0 } member ? member : "your partner";
        if (Lalafells.Is(me) || Lalafells.Is(other))
        {
            Refuse("DPS isn't available for Lalafells.");
            return false;
        }
        var giver = iGive ? me.Address : other.Address;
        var isHand = BodySpots.IsHand(spot);
        anal &= spot == Spot.Mouth || isHand;
        // Each part is in one DPS: mine moves over when I asked, theirs busy with someone else refuses.
        if (TakeParts(me.Address, other.Address, NameOf(other), spot, iGive, anal, asked) is { } busy)
        {
            if (asked)
            {
                (refused, refusedAt) = (busy, Now);
                Refuse(busy);
            }
            return false;
        }
        var old = Find(other.Address);
        if (old != null && old.IGive == iGive)
        {
            // S&G's row: the same one again the other way switches it over, the same way stops it; the other hand on the
            // same shaft joins in, and a hand of two pressed again lets go, the other going on.
            var same = old.Spot == spot || (old.BothHands && isHand);
            old.FromPlay |= fromPlay;
            if (same && old.Anal != anal)
            {
                old.Anal = anal;
                old.StartedBy = by;
                if (announce) SendStart(old);
                return true;
            }
            if (same && fromRow)
            {
                if (old.BothHands)
                {
                    old.BothHands = false;
                    old.Spot = spot == Spot.LeftHand ? Spot.RightHand : Spot.LeftHand;
                    old.StartedBy = by;
                    if (announce) SendStart(old);
                    return true;
                }
                End(old, "you ended it");
                return true;
            }
            if (same) return true;
            if (TwoHands && isHand && BodySpots.IsHand(old.Spot) && old.Anal == anal)
            {
                old.BothHands = true;
                old.StartedBy = by;
                if (announce) SendStart(old);
                return true;
            }
        }
        // S&G's "has DPS off, or isn't on this version": their spot isn't known, so nothing goes into it.
        if (fromRow && !local && iGive && WhoseOf(other.Address) == BodyWhose.PartnerSentNone)
        {
            Refuse($"{NameOf(other)} has DPS off, or isn't on a version with it.");
            return false;
        }
        // S&G: a mouth goes on anyone (no shaft: it licks); a hand needs a shaft or a pussy to finger (or the anus); the
        // rest need shaft bones to bend.
        var name = iGive ? "Your body has" : $"{NameOf(other)}'s body has";
        if (!isHand && spot != Spot.Mouth && !HasShaftBones(giver))
        {
            Refuse($"{name} no shaft bones to bend (it needs a body mod with them).");
            return false;
        }
        if (isHand && !anal && !HasShaftBones(giver) && Fingered(giver) != true)
        {
            Refuse($"{name} no shaft bones (it needs a body mod with them).");
            return false;
        }
        if (old != null) End(old, "a new one started", tell: false, say: false);
        var session = new Session
        {
            Peer = local ? null : from ?? sync.MemberOf(other.Address) ?? plugin.PairingState.Peer,
            Partner = other.Address,
            PartnerName = NameOf(other),
            Spot = spot,
            IGive = iGive,
            Anal = anal,
            Local = local,
            Phase = Phase.Arming,
            Since = Now,
            PoseSince = Now,
            StartedBy = by,
            FromPlay = fromPlay,
        };
        sessions.Add(session);
        if (announce) SendStart(session);
        Plugin.ChatGui.Print($"[PoseKit] DPS with {NameOf(other)}: {Describe(spot, iGive, anal, giver)}.");
        return true;
    }

    /// <c>start &lt;spot&gt; &lt;t|b&gt; &lt;anal 0|1&gt; &lt;both hands 0|1&gt; &lt;with an animation 0|1&gt;</c>: older builds read the first two only.
    private void SendStart(Session s)
    {
        if (s.Local || s.Peer is not { } peer) return;
        sync.SendEventToMember(peer, "start", ((int)s.Spot).ToString(), s.IGive ? "t" : "b", s.Anal ? "1" : "0", s.BothHands ? "1" : "0", s.FromPlay ? "1" : "0");
    }

    private static string PlaceOf(Spot spot) => spot switch
    {
        Spot.Pussy => "pussy",
        Spot.Anus => "anus",
        Spot.Mouth => "mouth",
        Spot.Breasts => "breasts",
        Spot.LeftHand => "left hand",
        _ => "right hand",
    };

    /// S&amp;G's DpsBegin wording, from this player's side.
    private string Describe(Spot spot, bool iGive, bool anal, nint giver)
    {
        var place = PlaceOf(spot);
        if (spot == Spot.Mouth && anal) return iGive ? "their mouth on your anus" : "your mouth on their anus";
        if (BodySpots.IsHand(spot) && anal) return iGive ? $"they finger your anus with their {place}" : $"you finger their anus with your {place}";
        if (spot == Spot.Mouth && OralLicks(giver)) return iGive ? "their mouth on your pussy" : "your mouth on their pussy";
        if (BodySpots.IsHand(spot) && FingeredInWords(giver)) return iGive ? $"they finger you with their {place}" : $"you finger them with your {place}";
        if (spot == Spot.Breasts) return iGive ? "yours between their breasts" : "theirs between your breasts";
        return iGive ? $"your penis, their {place}" : $"their penis, your {place}";
    }

    /// A scene between two others in words, for the window ("Mira's penis, Tovi's mouth").
    public string Describe(Scene scene)
    {
        string giver = Roster?.NameOf(scene.Giver) ?? "someone", receiver = Roster?.NameOf(scene.Receiver) ?? "someone";
        var place = PlaceOf(scene.Spot);
        if (scene.Spot == Spot.Mouth && scene.Anal) return $"{receiver}'s mouth on {giver}'s anus";
        if (BodySpots.IsHand(scene.Spot) && scene.Anal) return $"{receiver} fingers {giver}'s anus";
        if (scene.Spot == Spot.Mouth && OralLicks(scene.Giver)) return $"{receiver}'s mouth on {giver}'s pussy";
        if (BodySpots.IsHand(scene.Spot) && FingeredInWords(scene.Giver)) return $"{receiver} fingers {giver}";
        return $"{giver}'s penis, {receiver}'s {place}";
    }

    /// A member starts one with this player (any member, picked or not).
    private void OnPartnerStart(string[] args)
    {
        if (!ReadStart(args, out var spot, out var theyGive, out var anal, out var both, out var withPlay)) return;
        if (sync.From is not { } from) return;
        if (!Config.DpsOn)
        {
            sync.SendEventToMember(from, "end", "off");
            return;
        }
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return;
        // The picked member starts one: they come first again, over whoever of this screen's own was picked.
        if (Roster != null && from.Equals(plugin.PairingState.Peer)) Roster.With = 0;
        if (PartnerAnchor.TryFindLive(from) is not { } other)
        {
            sync.SendEventToMember(from, "end", "gone");
            return;
        }
        if (Find(other.Address) is { } s && !s.Local && s.IGive == !theyGive &&
            (s.Spot == spot || (BodySpots.IsHand(s.Spot) && BodySpots.IsHand(spot))))
        {
            // They switched the one going over (front or anus, one hand or both): as they have it.
            s.Spot = spot;
            s.Anal = anal && (spot == Spot.Mouth || (Fingering && BodySpots.IsHand(spot)));
            s.BothHands = TwoHands && both && BodySpots.IsHand(spot);
            s.FromPlay |= withPlay;
            return;
        }
        if (!Start(me, other, spot, !theyGive, anal, local: false, announce: false, fromRow: false, fromPlay: withPlay, from: from))
        {
            // A part of this player's is in a DPS with someone else: theirs doesn't take it away.
            sync.SendEventToMember(from, "end", "busy");
            return;
        }
        if (Find(other.Address) is { } started) started.BothHands = TwoHands && both && BodySpots.IsHand(spot);
    }

    private void OnPartnerEnd(string[] args)
    {
        if (sync.From is not { } from || sessions.Find(s => !s.Local && from.Equals(s.Peer)) is not { } session) return;
        var why = args.Length > 0 && args[0] == "off" ? $"{session.PartnerName} has DPS turned off"
            : args.Length > 0 && args[0] == "gone" ? $"{session.PartnerName} can't see you"
            : args.Length > 0 && args[0] == "busy" ? $"{session.PartnerName} is busy there with someone else"
            : $"{session.PartnerName} ended it";
        End(session, why, tell: false, say: true);
    }

    // ---------------------------------------------------------------- ending

    /// Ends the DPS with the picked body, if any; the line-up correction stays where it put this player.
    public void End(string why, bool tell = true, bool say = true)
    {
        if (Picked is { } s) End(s, why, tell, say);
    }

    /// Ends the DPS with one body.
    public void EndWith(nint partner, string why, bool tell = true, bool say = true)
    {
        if (Find(partner) is { } s) End(s, why, tell, say);
    }

    /// Ends every DPS of this player's (unpaired, logged out, unload).
    public void EndAll(string why, bool tell = true, bool say = true)
    {
        foreach (var s in sessions.ToArray()) End(s, why, tell, say);
    }

    private void End(Session s, string why, bool tell = true, bool say = true)
    {
        if (!sessions.Remove(s)) return;
        if (lining == s)
        {
            lining = null;
            lineUp.Cancel();
        }
        DpsLink? link = null;
        foreach (var l in state.OwnLinks)
            if (l.Giver == s.Partner || l.Receiver == s.Partner) link ??= l;
        if (Plugin.ObjectTable.LocalPlayer is { } me) SetLinks(me.Address);
        else state.SetLinks([]);
        if (tell && !s.Local && s.Peer is { } peer) sync.SendEventToMember(peer, "end");
        if (say && why.Length > 0) Plugin.ChatGui.Print(sessions.Count > 0 ? $"[PoseKit] DPS with {s.PartnerName} ended: {why}." : $"[PoseKit] DPS ended: {why}.");
        if (link != null) Ended?.Invoke(link, why);
    }

    /// The Debug test partner has no name of its own.
    private string NameOf(IPlayerCharacter who) => who.Name.TextValue is { Length: > 0 } name ? name : Roster?.NameOf(who.Address) ?? "your companion";

    private static void Refuse(string text) => Plugin.ChatGui.PrintError($"[PoseKit] {text}");

    // ---------------------------------------------------------------- every frame

    private static PoseIdentifier? PoseOf(IPlayerCharacter me) =>
        PoseIdentifier.FromCharacter(me) ?? PoseIdentifier.StandingIdle((Character*)me.Address);

    public void Tick()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        var pairing = plugin.PairingState;
        picked = pairing.Active && pairing.Peer is { } peer ? PartnerAnchor.TryFindLive(peer)?.Address ?? 0 : 0;

        // Each member's genitals as they sent them: kept on, since a body read again starts from how it looks.
        foreach (var (actor, mode) in sentModes) registry.SetSentMode(actor, mode);

        lineUp.Update();
        state.InPlay = sessions.Exists(s => s.FromPlay) || plugin.PoseTrigger.HoldsIdlePlay;
        SetSelfHands(me?.Address ?? 0);
        if (me == null)
        {
            EndAll("", tell: false, say: false);
            return;
        }

        // Bodies kept going: this player's and every member's near (their balls and soft penis), and each session's.
        var actors = new List<nint>(4);
        if (Config.DpsOn && !Lalafells.Is(me))
        {
            actors.Add(me.Address);
            foreach (var member in sync.MemberActors)
                if (!actors.Contains(member) && Bodies.CharacterOf(member) is { } live && Vector3.Distance(live.Position, me.Position) <= BodiesWithin && !Lalafells.Is(live))
                    actors.Add(member);
        }
        foreach (var s in sessions)
            if (!actors.Contains(s.Partner) && DpsState.Alive(s.Partner)) actors.Add(s.Partner);
        // Whoever the player picked of their own is kept going like a partner, and a scene's two.
        if (Config.DpsOn && Roster?.With is { } with && with != 0 && !actors.Contains(with) && DpsState.Alive(with) && !BodyRegistry.DrawnLalafell(with)) actors.Add(with);
        StepMemberScenes();
        StepScenes(actors);
        foreach (var actor in actors)
        {
            pipeline.Want(actor);
            registry.Request(actor);
        }
        penisSoft.SetActors(actors);

        foreach (var s in sessions.ToArray())
            if (sessions.Contains(s)) Step(me, s);
        if (sessions.Count > 0) SetLinks(me.Address);
    }

    private void Step(IPlayerCharacter me, Session s)
    {
        var now = Now;
        if (!Config.DpsOn)
        {
            End(s, "DPS was turned off");
            return;
        }
        if (!s.Local && (!plugin.PairingState.Active || s.Peer is not { } member || !plugin.PairingState.IsMember(member)))
        {
            End(s, plugin.PairingState.Active ? $"{s.PartnerName} left" : "the pairing ended", tell: false);
            return;
        }
        IPlayerCharacter? other = null;
        foreach (var obj in Plugin.ObjectTable)
            if (obj.Address == s.Partner && obj is IPlayerCharacter pc)
            {
                other = pc;
                break;
            }
        if (other == null && s.Peer is { } peer && PartnerAnchor.TryFindLive(peer) is { } found)
        {
            // Redrawn or back in view: the same partner on a new character.
            other = found;
            s.Partner = found.Address;
        }
        if (other == null)
        {
            if (s.GoneSince < 0) s.GoneSince = now;
            if (now - s.GoneSince >= GoneFor) End(s, $"{s.PartnerName} is gone");
            return;
        }
        s.GoneSince = -1;
        if (Lalafells.Is(me) || Lalafells.Is(other))
        {
            End(s, "DPS isn't available for Lalafells");
            return;
        }
        if (Vector3.Distance(me.Position, other.Position) > FarApart)
        {
            if (s.FarSince < 0) s.FarSince = now;
            if (now - s.FarSince >= FarFor)
            {
                End(s, "you're too far apart");
                return;
            }
        }
        else s.FarSince = -1;

        var pose = PoseOf(me);
        switch (s.Phase)
        {
            case Phase.Arming:
                // This side's own pose first: a play started with the DPS takes a moment to run.
                if (pose != s.Pose)
                {
                    s.Pose = pose;
                    s.PoseSince = now;
                }
                if (s.Local || (pose != null && now - s.PoseSince >= SteadyFor))
                {
                    BeginLineUp(me, other, s);
                    return;
                }
                if (now - s.Since > ArmFor) End(s, "the pose didn't start");
                return;
            default:
                if (!s.Local && pose != s.Pose) End(s, "the pose changed");
                return;
        }
    }

    private void BeginLineUp(IPlayerCharacter me, IPlayerCharacter other, Session s)
    {
        var giver = s.IGive ? me.Address : other.Address;
        penisSoft.SnapHard(giver);
        // Only a pussy or an anus is lined up (S&G: a hand reaches, a mouth or the breasts lean to it). When SimpleHeels
        // shares offsets, only the side sorting first moves, or the two would swap places.
        var shared = Config.BridgeOffsetToSimpleHeels && plugin.SimpleHeelsBridge.IsLoaded;
        var moves = !shared || s.Local ||
                    string.CompareOrdinal(PartnerIdentity.FromCharacter(me).TellAddress, PartnerIdentity.FromCharacter(other).TellAddress) < 0;
        if (s.Spot is not (Spot.Pussy or Spot.Anus))
        {
            // Nobody is stepped into place for these (the old DpsPlace is gone): a DPS never moves the player or a
            // companion from where they stand.
            state.InPlay = sessions.Exists(x => x.FromPlay) || plugin.PoseTrigger.HoldsIdlePlay;
            Begin(s);
            return;
        }
        // A body already in a DPS isn't moved by a later one: this one begins as the player stands.
        var inAnother = sessions.Exists(x => x != s && x.Phase != Phase.Arming);
        if (!moves || s.Pose == null || inAnother)
        {
            Begin(s);
            return;
        }
        s.Phase = Phase.LiningUp;
        lining = s;
        lineUp.Start(other.Address, s.Spot, bottom: !s.IGive, (ok, why) =>
        {
            if (!sessions.Contains(s)) return;
            if (lining == s) lining = null;
            if (!ok) Plugin.ChatGui.PrintError($"[PoseKit] Couldn't line you up: {why} The DPS starts as you are.");
            Begin(s);
        });
    }

    private void Begin(Session s)
    {
        s.Phase = Phase.On;
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return;
        SetLinks(me.Address);
        foreach (var link in state.OwnLinks)
            if (link.Giver == s.Partner || link.Receiver == s.Partner)
            {
                Started?.Invoke(link);
                break;
            }
    }

    /// The links every running session makes this frame (both hands: one per hand), replaced only when something
    /// changed. Whether the giver has a shaft for a mouth or a hand is worked out every frame, as S&amp;G does.
    private void SetLinks(nint me)
    {
        var links = new List<DpsLink>(sessions.Count + 1);
        foreach (var s in sessions)
        {
            // One whose body is out of sight for now makes no link (and is given up after a while).
            if (s.Phase != Phase.On || s.GoneSince >= 0) continue;
            var giver = s.IGive ? me : s.Partner;
            var receiver = s.IGive ? s.Partner : me;
            foreach (var spot in s.BothHands ? [Spot.LeftHand, Spot.RightHand] : new[] { s.Spot })
                links.Add(new DpsLink(giver, receiver, spot, HoleFor(receiver, me, spot), s.Anal, NoShaftAt(giver, spot)));
        }
        var now = state.OwnLinks;
        var same = now.Count == links.Count;
        for (var i = 0; same && i < links.Count; i++)
            same = now[i].Giver == links[i].Giver && now[i].Receiver == links[i].Receiver && now[i].Spot == links[i].Spot &&
                   now[i].Anal == links[i].Anal && now[i].NoShaft == links[i].NoShaft && ReferenceEquals(now[i].Hole, links[i].Hole);
        if (!same) state.SetLinks(links);
    }

    // In the enum's own order: looked up by its number.
    private readonly DpsHole[] defaults = Array.ConvertAll([Spot.Pussy, Spot.Anus, Spot.Mouth, Spot.LeftHand, Spot.RightHand, Spot.Breasts], BodySpots.Default);

    /// A copy of the player's own body (a companion that isn't from a file): the player's own spots fit it.
    public Func<nint, bool>? OwnCopy { get; set; }

    /// The spot's placement on the receiver: this player's own, a member's or a watched body's as sent, else the default
    /// (one instance each, so the links aren't replaced every frame).
    public DpsHole HoleOf(nint actor, Spot spot) => HoleFor(actor, LocalAddress, spot);

    private DpsHole HoleFor(nint receiver, nint me, Spot spot) =>
        ((int)spot >= SpotEditor.Count ? null : receiver == me || OwnCopy?.Invoke(receiver) == true ? spots.Own(spot)
            : WhoseOf(receiver) is BodyWhose.Partner or BodyWhose.Watched ? watchedHoles[(int)spot][receiver] : null) ??
        defaults[(int)spot];
}
