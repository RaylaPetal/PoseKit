using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace PoseKit;

/// <summary>The couple tools (loop sync, line up) leave Lalafells out: they're made for couple animations.</summary>
public static unsafe class Lalafells
{
    private const byte Race = 3;

    /// Both the drawn body and the character's own race count, so a glamour can't turn this off either way.
    public static bool Is(IPlayerCharacter player) =>
        player.Customize[(int)CustomizeIndex.Race] == Race || DrawnRace(player) == Race;

    private static byte? DrawnRace(IPlayerCharacter player)
    {
        var character = (Character*)player.Address;
        if (character == null || character->DrawObject == null) return null;
        if (character->DrawObject->GetObjectType() != ObjectType.CharacterBase) return null;
        if (((CharacterBase*)character->DrawObject)->GetModelType() != CharacterBase.ModelType.Human) return null;
        return ((Human*)character->DrawObject)->Customize.Race;
    }
}
