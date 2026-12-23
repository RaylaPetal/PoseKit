using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace PoseKit.Body.Dps;

/// <summary>
/// The pucker while kissing: the face pose the game's own Pucker Up emote plays, put straight on the face slot of both
/// characters on this screen (no emote is sent to the game), played again if something else takes the face, and taken
/// off when the kiss is over: every slot showing it stopped, then the game's Straight Face over it for half a second,
/// which is what takes an expression off by hand. Framework thread only.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Expressions.cs, the kiss's part.</remarks>
public sealed unsafe class KissFace
{
    /// The timeline sequencer's facial slot.
    private const int FaceSlot = 2;

    private sealed class Hold
    {
        public ushort Seen = ushort.MaxValue;
        public bool Played;
    }

    private readonly Dictionary<nint, Hold> holds = [];
    private readonly Dictionary<nint, int> resets = [];
    private readonly HashSet<nint> wanted = [];
    private ushort pucker, straight;
    private bool looked;

    /// The two face poses, found once by their emotes (by command, so any client language).
    private void Find()
    {
        if (looked) return;
        looked = true;
        try
        {
            foreach (var emote in Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>())
            {
                if (emote.TextCommand.ValueNullable is not { } said) continue;
                var command = said.Command.ExtractText();
                var alias = said.Alias.ExtractText();
                var isPucker = command.Equals("/puckerup", StringComparison.OrdinalIgnoreCase) || alias.Equals("/puckerup", StringComparison.OrdinalIgnoreCase);
                var isStraight = command.Equals("/straightface", StringComparison.OrdinalIgnoreCase) || alias.Equals("/straightface", StringComparison.OrdinalIgnoreCase);
                if (!isPucker && !isStraight) continue;
                foreach (var t in emote.ActionTimeline)
                {
                    if (t.RowId is 0 or > ushort.MaxValue || t.ValueNullable is not { } row
                        || !row.Key.ExtractText().StartsWith("facial/pose/", StringComparison.Ordinal)) continue;
                    if (isPucker) pucker = (ushort)t.RowId;
                    else straight = (ushort)t.RowId;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.Warning($"[body] couldn't read the kiss's face pose: {e.Message}");
        }
        Plugin.Log.Debug($"[body] kiss face pose {pucker}, straight face {straight}");
    }

    private static bool Player(nint who) => DpsState.Alive(who) && ((GameObject*)who)->ObjectKind == ObjectKind.Pc;

    /// Every framework tick: who's kissing now (0: nobody).
    public void Tick(nint kisser, nint target)
    {
        Find();
        wanted.Clear();
        if (pucker != 0)
        {
            if (kisser != 0 && Player(kisser)) wanted.Add(kisser);
            if (target != 0 && Player(target)) wanted.Add(target);
        }
        if (holds.Count > 0)
            foreach (var who in new List<nint>(holds.Keys))
            {
                if (wanted.Contains(who)) continue;
                if (Player(who)) Off(who, holds[who], true);
                holds.Remove(who);
            }
        // Straight faces put on to take a pucker off: let go of after half a second, the game's own face back.
        if (resets.Count > 0)
            foreach (var who in new List<nint>(resets.Keys))
            {
                if (wanted.Contains(who) || !Player(who))
                {
                    resets.Remove(who);
                    continue;
                }
                var left = resets[who] - 1;
                if (left > 0)
                {
                    resets[who] = left;
                    continue;
                }
                resets.Remove(who);
                var seq = &((Character*)who)->Timeline.TimelineSequencer;
                var ids = seq->TimelineIds;
                for (var s = 0; s < ids.Length; s++)
                    if (ids[s] != 0 && ids[s] == straight) seq->SetSlotTimeline((uint)s, 0);
                seq->SetSlotTimeline(FaceSlot, 0);
            }
        foreach (var who in wanted)
        {
            var seq = &((Character*)who)->Timeline.TimelineSequencer;
            if (!holds.TryGetValue(who, out var hold)) holds[who] = hold = new Hold();
            var now = seq->TimelineIds[FaceSlot];
            if (!hold.Played || (hold.Seen != ushort.MaxValue && now != hold.Seen))
            {
                seq->PlayTimeline(pucker, null);
                hold.Played = true;
                // What the slot shows for it is seen next tick.
                hold.Seen = ushort.MaxValue;
            }
            else if (hold.Seen == ushort.MaxValue) hold.Seen = now;
        }
    }

    /// The pucker off, wherever it's got to: every slot that shows it stopped, the face's own too; then, in play, the
    /// straight face over it for a moment.
    private void Off(nint who, Hold hold, bool thenStraight)
    {
        var seq = &((Character*)who)->Timeline.TimelineSequencer;
        var ids = seq->TimelineIds;
        for (var s = 0; s < ids.Length; s++)
            if (ids[s] != 0 && (ids[s] == pucker || ids[s] == hold.Seen)) seq->SetSlotTimeline((uint)s, 0);
        seq->SetSlotTimeline(FaceSlot, 0);
        if (!thenStraight || straight == 0) return;
        seq->PlayTimeline(straight, null);
        resets[who] = 30;
    }

    /// Unload: every pucker and every straight face after one let go of now.
    public void Release()
    {
        foreach (var (who, hold) in holds)
            if (Player(who)) Off(who, hold, false);
        foreach (var who in resets.Keys)
        {
            if (!Player(who)) continue;
            var seq = &((Character*)who)->Timeline.TimelineSequencer;
            var ids = seq->TimelineIds;
            for (var s = 0; s < ids.Length; s++)
                if (ids[s] != 0 && ids[s] == straight) seq->SetSlotTimeline((uint)s, 0);
            seq->SetSlotTimeline(FaceSlot, 0);
        }
        holds.Clear();
        resets.Clear();
    }
}
