using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using PoseKit.Pairing;
using PoseKit.Presets;

namespace PoseKit.Body.Dps;

/// <summary>
/// The DPS with the partner: at most one at a time. Started from the library when an animation names the act, from the
/// Together panel's DPS row, or by the partner (being paired is the consent); this side waits for its pose, lines itself
/// up for a pussy or anus, then hands the link to the writers. Ends when the two are more than 5 m apart for 0.6 s, the
/// partner is gone for 6 s, the pairing ends or this player's pose changes; either side can end it, and an end is sent.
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
        // other hand join a hand DPS on the same shaft; still one DPS with one partner here).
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

    /// What the partner's profile says, each null for the default.
    private sealed class PartnerBody
    {
        public PenisMode? Mode;
        public readonly DpsHole?[] Holes = new DpsHole?[SpotEditor.Count];
        public (bool On, float AtCm, float GiveCm)? Knot;
    }

    private readonly Plugin plugin;
    private readonly BodyRegistry registry;
    private readonly BodyPipeline pipeline;
    private readonly DpsState state;
    private readonly DpsLineUp lineUp;
    private readonly PenisSoft penisSoft;
    private readonly BodySync sync;
    private readonly SpotEditor spots;
    private readonly PartnerBody partner = new();
    private Session? session;
    private nint partnerSentFor;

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

        sync.AddProfileKey("pm", OwnMode, value => partner.Mode = int.TryParse(value, out var m) && m is >= -1 and <= 1 ? (PenisMode)m : null);
        watchedKnot = sync.AddProfileKey("k", OwnKnot, value => partner.Knot = ParseKnot(value), ParseKnot);
        for (var i = 0; i < SpotEditor.Count; i++)
        {
            var which = i;
            watchedHoles[i] = sync.AddProfileKey($"h{i}", () => spots.Own((Spot)which)?.Encode(), value => partner.Holes[which] = value == null ? null : DpsHole.Decode(value),
                value => value == null ? (DpsHole?)null : DpsHole.Decode(value));
        }
        sync.OnEvent("start", OnPartnerStart);
        sync.OnEvent("end", OnPartnerEnd);
        sync.OnEvent("sh", OnPartnerSelf);
        // For those watching (seen-by-others): both hands as they are, since a watcher may arrive at any time.
        sync.AddSharedState("sh", () => ownSelf[0] == 0 && ownSelf[1] == 0 ? null : $"{ownSelf[0]},{ownSelf[1]}", (who, _, value) =>
        {
            var parts = value?.Split(',');
            if (parts is { Length: 2 } && int.TryParse(parts[0], out var l) && l is >= 0 and <= 2 && int.TryParse(parts[1], out var r) && r is >= 0 and <= 2 && (l | r) != 0)
                watchedSelf[who] = [l, r];
            else watchedSelf.Remove(who);
        });
    }

    // Each watched body's settings and hands on themselves, beside the partner's.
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
        // A new partner (or the same one back): told what this player's hands are at; theirs start from nothing.
        if (partnerSentFor != selfToldTo)
        {
            selfToldTo = partnerSentFor;
            Array.Clear(partnerSelf);
            if (partnerSentFor != 0)
                for (var side = 0; side < 2; side++)
                    if (ownSelf[side] != 0) sync.SendEvent("sh", side.ToString(), ownSelf[side].ToString());
        }
        if (!Config.DpsOn || me == 0) Array.Clear(ownSelf);
        var list = new List<(nint, int, bool)>(2);
        for (var side = 0; side < 2; side++)
        {
            if (me != 0 && ownSelf[side] != 0) list.Add((me, side, ownSelf[side] == 2));
            if (partnerSentFor != 0 && Config.DpsOn && partnerSelf[side] != 0) list.Add((partnerSentFor, side, partnerSelf[side] == 2));
        }
        if (Config.DpsOn)
            foreach (var (who, hands) in watchedSelf)
                for (var side = 0; side < 2; side++)
                    if (hands[side] != 0 && Roster?.IsWatched?.Invoke(who) == true && DpsState.Alive(who)) list.Add((who, side, hands[side] == 2));
        if (list.Count == 0 && state.SelfHands.Count == 0) return;
        var same = list.Count == state.SelfHands.Count;
        for (var i = 0; same && i < list.Count; i++) same = list[i] == state.SelfHands[i];
        if (!same) state.SelfHands = list;
    }

    public void Dispose() => End("", tell: false, say: false);

    private Configuration Config => plugin.Configuration;
    private static double Now => Environment.TickCount64 / 1000.0;

    /// Who the body features may touch, and who the player is with: set once by the plugin.
    public Bodies? Roster { get; set; }

    /// The other body in everything the player does: who they picked of their own (a companion, a GPose actor), else
    /// the partner's character as last found (0: none). The partner's sent settings apply to the partner only
    /// (<see cref="WhoseOf"/>).
    public nint PartnerActor => Roster?.With is { } with && with != 0 ? with : partnerSentFor;

    /// The player's own session is on this screen only (with a companion, forced in Debug).
    public bool Local => session?.Local == true;

    // ---------------------------------------------------------------- scenes between others

    /// A DPS between two bodies neither of which need be the player: companions, GPose actors. This screen only.
    /// <paramref name="Watched"/>: a sharing pair's own DPS as they published it (seen-by-others), not one the player
    /// set up; kept in step by <see cref="SetWatchedScenes"/> and left out of <see cref="Scenes"/>.
    public sealed record Scene(nint Giver, nint Receiver, Spot Spot, bool Anal, bool Watched = false);

    private readonly List<Scene> scenes = [];
    public IReadOnlyList<Scene> Scenes => scenes.FindAll(s => !s.Watched);

    /// The DPS of the sharing pairs being watched, as they are now: ones no longer there end, new ones begin. Nothing is
    /// said in chat and nothing is sent; a pair this screen can't draw (no shaft bones read yet, a Lalafell) waits.
    public void SetWatchedScenes(IReadOnlyList<Scene> wanted)
    {
        scenes.RemoveAll(s => s.Watched && !System.Linq.Enumerable.Contains(wanted, s));
        if (!Config.DpsOn) return;
        foreach (var w in wanted)
        {
            if (!w.Watched || scenes.Contains(w) || w.Giver == 0 || w.Receiver == 0 || w.Giver == w.Receiver) continue;
            if (w.Giver == LocalAddress || w.Receiver == LocalAddress || w.Giver == partnerSentFor || w.Receiver == partnerSentFor) continue;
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
        if (Roster.KindOf(giver) == BodyKind.Partner || Roster.KindOf(receiver) == BodyKind.Partner) return "A scene is between your own companions or the actors in GPose, not your partner.";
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

    public void EndScene(Scene scene) => scenes.Remove(scene);

    public void EndScenes() => scenes.RemoveAll(s => !s.Watched);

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
            var noShaft = s.Spot == Spot.Mouth ? OralLicks(s.Giver) : BodySpots.IsHand(s.Spot) && Fingered(s.Giver) == true;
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

    /// Whose settings move this character (S&amp;G's MineFor, StyleFor, PairSentNone): see <see cref="BodyWhose"/>.
    public BodyWhose WhoseOf(nint actor) =>
        actor != 0 && actor == LocalAddress ? BodyWhose.Mine
        : actor != 0 && actor == partnerSentFor ? sync.PartnerSent ? BodyWhose.Partner : BodyWhose.PartnerSentNone
        : actor != 0 && Roster?.IsWatched?.Invoke(actor) == true ? sync.HasWatchedProfile(actor) ? BodyWhose.Watched : BodyWhose.WatchedSentNone
        : BodyWhose.Anyone;

    /// True while a DPS (or its start) is going on.
    public bool Active => session != null;

    /// The DPS's spot and whether this player gives, for the panel; null when none.
    public (Spot Spot, bool IGive, bool On, string Partner, bool Anal, bool BothHands)? Current =>
        session is { } s ? (s.Spot, s.IGive, s.Phase == Phase.On, s.PartnerName, s.Anal, s.BothHands) : null;

    /// The running DPS in words ("your penis, their pussy"), and who asked for it; empty when none.
    public string Words => session is { } s ? Describe(s.Spot, s.IGive, s.Anal, s.IGive ? Plugin.ObjectTable.LocalPlayer?.Address ?? 0 : s.Partner) : "";
    public string StartedBy => session?.StartedBy ?? "";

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
        : actor == partnerSentFor && partner.Knot is { } k ? k
        : WhoseOf(actor) == BodyWhose.Watched && watchedKnot[actor] is { } w ? w : (false, 4f, 2.5f);

    // ---------------------------------------------------------------- starting

    /// From a library play: the spot the names state, if any; who gives from the bodies, then the role's words, then the
    /// row's choice. Only while paired (and not solo).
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

    /// The DPS row: this spot, this player giving or taking as the row says; <paramref name="anal"/>: the mouth or a hand
    /// on the anus. As S&amp;G's row: the running one again stops it, the same spot the other way switches it over, the
    /// other hand on the same shaft joins it.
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

    private void Start(IPlayerCharacter me, IPlayerCharacter other, Spot spot, bool iGive, bool anal, bool local, bool announce, bool fromRow, bool fromPlay = false)
    {
        fromPlay |= announce && !fromRow;
        var by = fromRow ? "you" : announce ? "the animation you played" : "your partner";
        if (Lalafells.Is(me) || Lalafells.Is(other))
        {
            Refuse("DPS isn't available for Lalafells.");
            return;
        }
        var giver = iGive ? me.Address : other.Address;
        var isHand = BodySpots.IsHand(spot);
        anal &= spot == Spot.Mouth || isHand;
        if (session is { } old && old.Partner == other.Address && old.IGive == iGive)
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
                return;
            }
            if (same && fromRow)
            {
                if (old.BothHands)
                {
                    old.BothHands = false;
                    old.Spot = spot == Spot.LeftHand ? Spot.RightHand : Spot.LeftHand;
                    old.StartedBy = by;
                    if (announce) SendStart(old);
                    return;
                }
                End("you ended it");
                return;
            }
            if (same) return;
            if (TwoHands && isHand && BodySpots.IsHand(old.Spot) && old.Anal == anal)
            {
                old.BothHands = true;
                old.StartedBy = by;
                if (announce) SendStart(old);
                return;
            }
        }
        // S&G's "has DPS off, or isn't on this version": their spot isn't known, so nothing goes into it.
        if (fromRow && !local && iGive && WhoseOf(other.Address) == BodyWhose.PartnerSentNone)
        {
            Refuse($"{NameOf(other)} has DPS off, or isn't on a version with it.");
            return;
        }
        // S&G: a mouth goes on anyone (no shaft: it licks); a hand needs a shaft or a pussy to finger (or the anus); the
        // rest need shaft bones to bend.
        var name = iGive ? "Your body has" : $"{NameOf(other)}'s body has";
        if (!isHand && spot != Spot.Mouth && !HasShaftBones(giver))
        {
            Refuse($"{name} no shaft bones to bend (it needs a body mod with them).");
            return;
        }
        if (isHand && !anal && !HasShaftBones(giver) && Fingered(giver) != true)
        {
            Refuse($"{name} no shaft bones (it needs a body mod with them).");
            return;
        }
        if (session != null) End("a new one started", tell: false, say: false);
        session = new Session
        {
            Peer = local ? null : plugin.PairingState.Peer,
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
        if (announce) SendStart(session);
        Plugin.ChatGui.Print($"[PoseKit] DPS with {NameOf(other)}: {Describe(spot, iGive, anal, giver)}.");
    }

    /// <c>start &lt;spot&gt; &lt;t|b&gt; &lt;anal 0|1&gt; &lt;both hands 0|1&gt; &lt;with an animation 0|1&gt;</c>: older builds read the first two only.
    private void SendStart(Session s) =>
        sync.SendEvent("start", ((int)s.Spot).ToString(), s.IGive ? "t" : "b", s.Anal ? "1" : "0", s.BothHands ? "1" : "0", s.FromPlay ? "1" : "0");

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

    private void OnPartnerStart(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[0], out var which) || which is < 0 or > 5) return;
        var theyGive = args[1] == "t";
        var anal = args.Length > 2 && args[2] == "1";
        var both = args.Length > 3 && args[3] == "1";
        var withPlay = args.Length > 4 && args[4] == "1";
        if (!Config.DpsOn)
        {
            sync.SendEvent("end", "off");
            return;
        }
        if (Plugin.ObjectTable.LocalPlayer is not { } me || plugin.PairingState.Peer is not { } peer) return;
        // The partner starts one: they come first again, over whoever of this screen's own was picked.
        if (Roster != null) Roster.With = 0;
        if (PartnerAnchor.TryFindLive(peer) is not { } other)
        {
            sync.SendEvent("end", "gone");
            return;
        }
        var spot = (Spot)which;
        if (session is { } s && s.Partner == other.Address && s.IGive == !theyGive &&
            (s.Spot == spot || (BodySpots.IsHand(s.Spot) && BodySpots.IsHand(spot))))
        {
            // The partner switched the one going over (front or anus, one hand or both): as they have it.
            s.Spot = spot;
            s.Anal = anal && (spot == Spot.Mouth || (Fingering && BodySpots.IsHand(spot)));
            s.BothHands = TwoHands && both && BodySpots.IsHand(spot);
            s.FromPlay |= withPlay;
            return;
        }
        Start(me, other, spot, !theyGive, anal, local: false, announce: false, fromRow: false, fromPlay: withPlay);
        if (session is { } started && started.Partner == other.Address) started.BothHands = TwoHands && both && BodySpots.IsHand(spot);
    }

    private void OnPartnerEnd(string[] args)
    {
        if (session == null || session.Local) return;
        var why = args.Length > 0 && args[0] == "off" ? $"{session.PartnerName} has DPS turned off"
            : args.Length > 0 && args[0] == "gone" ? $"{session.PartnerName} can't see you"
            : $"{session.PartnerName} ended it";
        End(why, tell: false, say: true);
    }

    // ---------------------------------------------------------------- ending

    /// Ends the DPS going on, if any; the line-up correction stays where it put this player.
    public void End(string why, bool tell = true, bool say = true)
    {
        if (session is not { } s) return;
        session = null;
        lineUp.Cancel();
        var link = state.OwnLinks.Count > 0 ? state.OwnLinks[0] : null;
        state.SetLinks([]);
        if (tell && !s.Local) sync.SendEvent("end");
        if (say && why.Length > 0) Plugin.ChatGui.Print($"[PoseKit] DPS ended: {why}.");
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
        var peerLive = pairing.Active && pairing.Peer is { } peer ? PartnerAnchor.TryFindLive(peer) : null;

        // The partner's genitals as they sent them, on whichever character they are now.
        var peerAddress = peerLive?.Address ?? 0;
        if (peerAddress != partnerSentFor)
        {
            if (partnerSentFor != 0) registry.SetSentMode(partnerSentFor, null);
            partnerSentFor = peerAddress;
        }
        if (partnerSentFor != 0) registry.SetSentMode(partnerSentFor, partner.Mode);

        lineUp.Update();
        state.InPlay = session?.FromPlay == true || plugin.PoseTrigger.HoldsIdlePlay;
        SetSelfHands(me?.Address ?? 0);
        if (me == null)
        {
            End("", tell: false, say: false);
            return;
        }

        // Bodies kept going: this player's and the partner's (their balls and soft penis), and a session's.
        var actors = new List<nint>(2);
        if (Config.DpsOn && !Lalafells.Is(me))
        {
            actors.Add(me.Address);
            if (peerLive != null && Vector3.Distance(peerLive.Position, me.Position) <= BodiesWithin && !Lalafells.Is(peerLive)) actors.Add(peerLive.Address);
        }
        if (session is { } s && !actors.Contains(s.Partner) && DpsState.Alive(s.Partner)) actors.Add(s.Partner);
        // Whoever the player picked of their own is kept going like a partner, and a scene's two.
        if (Config.DpsOn && Roster?.With is { } with && with != 0 && !actors.Contains(with) && DpsState.Alive(with) && !BodyRegistry.DrawnLalafell(with)) actors.Add(with);
        StepScenes(actors);
        foreach (var actor in actors)
        {
            pipeline.Want(actor);
            registry.Request(actor);
        }
        penisSoft.SetActors(actors);

        if (session != null) Step(me, session);
    }

    private void Step(IPlayerCharacter me, Session s)
    {
        var now = Now;
        if (!Config.DpsOn)
        {
            End("DPS was turned off");
            return;
        }
        if (!s.Local && (!plugin.PairingState.Active || !Equals(plugin.PairingState.Peer, s.Peer)))
        {
            End("the pairing ended", tell: false);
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
            state.SetLinks([]);
            if (now - s.GoneSince >= GoneFor) End($"{s.PartnerName} is gone");
            return;
        }
        s.GoneSince = -1;
        if (Lalafells.Is(me) || Lalafells.Is(other))
        {
            End("DPS isn't available for Lalafells");
            return;
        }
        if (Vector3.Distance(me.Position, other.Position) > FarApart)
        {
            if (s.FarSince < 0) s.FarSince = now;
            if (now - s.FarSince >= FarFor)
            {
                End("you're too far apart");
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
                if (now - s.Since > ArmFor) End("the pose didn't start");
                return;
            case Phase.LiningUp:
                if (!s.Local && pose != s.Pose)
                {
                    End("the pose changed");
                    return;
                }
                return;
            default:
                if (!s.Local && pose != s.Pose)
                {
                    End("the pose changed");
                    return;
                }
                SetLinks(me.Address, s);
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
            state.InPlay = s.FromPlay || plugin.PoseTrigger.HoldsIdlePlay;
            Begin(s);
            return;
        }
        if (!moves || s.Pose == null)
        {
            Begin(s);
            return;
        }
        s.Phase = Phase.LiningUp;
        lineUp.Start(other.Address, s.Spot, bottom: !s.IGive, (ok, why) =>
        {
            if (session != s) return;
            if (!ok) Plugin.ChatGui.PrintError($"[PoseKit] Couldn't line you up: {why} The DPS starts as you are.");
            Begin(s);
        });
    }

    private void Begin(Session s)
    {
        s.Phase = Phase.On;
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return;
        SetLinks(me.Address, s);
        if (state.OwnLinks.Count > 0) Started?.Invoke(state.OwnLinks[0]);
    }

    /// The links this session makes this frame (both hands: one per hand), replaced only when something changed. Whether
    /// the giver has a shaft for a mouth or a hand is worked out every frame, as S&amp;G does.
    private void SetLinks(nint me, Session s)
    {
        var giver = s.IGive ? me : s.Partner;
        var receiver = s.IGive ? s.Partner : me;
        var spots = s.BothHands ? new[] { Spot.LeftHand, Spot.RightHand } : new[] { s.Spot };
        var links = new List<DpsLink>(spots.Length);
        foreach (var spot in spots)
        {
            var noShaft = spot == Spot.Mouth ? OralLicks(giver) : BodySpots.IsHand(spot) && Fingered(giver) == true;
            links.Add(new DpsLink(giver, receiver, spot, HoleFor(receiver, me, spot), s.Anal, noShaft));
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

    /// The spot's placement on the receiver: this player's own, the partner's as sent, else the default (one instance
    /// each, so the links aren't replaced every frame).
    public DpsHole HoleOf(nint actor, Spot spot) => HoleFor(actor, LocalAddress, spot);

    private DpsHole HoleFor(nint receiver, nint me, Spot spot) =>
        ((int)spot >= SpotEditor.Count ? null : receiver == me || OwnCopy?.Invoke(receiver) == true ? spots.Own(spot) : receiver == partnerSentFor ? partner.Holes[(int)spot]
            : WhoseOf(receiver) == BodyWhose.Watched ? watchedHoles[(int)spot][receiver] : null) ??
        defaults[(int)spot];
}
