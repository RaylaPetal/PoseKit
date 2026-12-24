using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using PoseKit.Body.Climax;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using HousingFurnitureSheet = Lumina.Excel.Sheets.HousingFurniture;
using HousingYardObjectSheet = Lumina.Excel.Sheets.HousingYardObject;
using TerritoryType = Lumina.Excel.Sheets.TerritoryType;

namespace PoseKit.Body.Wash;

/// <summary>Washing off: once a second, every body this screen keeps cum on is looked at (swimming or diving, in a placed
/// bath or shower, out in the rain) and its <see cref="WashClock"/> stepped; a rinse goes to <see cref="Cum.Rinse"/>. The
/// floor's cum goes with the rain too (PoseKit's own). Each screen sees these things for itself, as with the sweep, so
/// nothing is sent. Framework thread.</summary>
/// <remarks>The detection is Cummy's WashOffService (same author, AGPL-3.0), which looks at the wearer only.</remarks>
public sealed unsafe class WashWatch
{
    /// Weather sheet rows (language-independent): Rain, Showers, Thunderstorms. 9 "Thunder" is dry lightning.
    private static readonly HashSet<byte> RainWeathers = [7, 8, 10];

    /// Territories open to the sky: cities, the open world, housing wards and the Island. Inns, housing interiors and
    /// duties report the zone's weather too, but nobody gets rained on there.
    private static readonly HashSet<TerritoryIntendedUse> OutdoorUses =
    [
        TerritoryIntendedUse.Town, TerritoryIntendedUse.Overworld, TerritoryIntendedUse.HousingOutdoor,
        TerritoryIntendedUse.IslandSanctuary,
    ];

    /// Furnishings that count as water (item ids): the Riviera, Glade, Oasis, Oriental and Carbuncle Bathtubs and the
    /// Shower Stand indoors; the Alpine Open-air Bath and Hingan Hot Spring in yards.
    private static readonly HashSet<uint> BathItemIds = [6591, 6592, 6593, 9719, 21833, 8783, 37397, 21866];

    /// How close counts as in a bath: across from the item's centre, and up or down (so the tub upstairs doesn't).
    private const float BathRadius = 1.2f, BathHeight = 1f;

    private readonly Configuration config;
    /// The bath furnishings' sheet rows, by their low 16 bits (what placed furniture's id carries).
    private readonly HashSet<ushort> indoorBaths, yardBaths;
    private readonly Dictionary<uint, WashClock> clocks = [];
    private readonly WashClock floor = new();
    private readonly List<Vector3> baths = [];
    private volatile HashSet<nint> inWater = [];
    private DateTime nextTick = DateTime.MinValue;

    public WashWatch(Configuration config)
    {
        this.config = config;
        indoorBaths = Plugin.DataManager.GetExcelSheet<HousingFurnitureSheet>()
            .Where(r => BathItemIds.Contains(r.Item.RowId)).Select(r => (ushort)r.RowId).ToHashSet();
        yardBaths = Plugin.DataManager.GetExcelSheet<HousingYardObjectSheet>()
            .Where(r => BathItemIds.Contains(r.Item.RowId)).Select(r => (ushort)r.RowId).ToHashSet();
        Plugin.Log.Debug($"[wash] bath furniture rows: indoor {string.Join(", ", indoorBaths)}; yard {string.Join(", ", yardBaths)}.");
    }

    /// That body is in water or a bath as of the last look (any thread): nothing drips from it meanwhile.
    public bool Washing(nint actor) => inWater.Contains(actor);

    /// Once a second while any cum is kept: <paramref name="owners"/> is who's around, by what cum is kept by.
    public void Tick(Cum cum, IReadOnlyDictionary<uint, nint> owners, nint me)
    {
        if (DateTime.UtcNow < nextTick) return;
        nextTick = DateTime.UtcNow + TimeSpan.FromSeconds(1);
        var wet = new HashSet<nint>();
        if (cum.KeptCount == 0 || !(config.WashInWater || config.WashInRain))
        {
            clocks.Clear();
            inWater = wet;
            return;
        }
        var raining = config.WashInRain && IsRaining();
        var outdoors = raining && IsOutdoors();
        if (config.WashInWater) FindBaths();
        var dirty = cum.KeptOwners;
        foreach (var owner in dirty)
        {
            // Not around: it keeps its cum, and its clock, until it is.
            if (!owners.TryGetValue(owner, out var actor) || actor == 0) continue;
            if (!clocks.TryGetValue(owner, out var clock)) clocks[owner] = clock = new WashClock();
            var swims = config.WashInWater && Swimming(actor, me);
            var bathes = config.WashInWater && !swims && InBath(((GameObject*)actor)->Position);
            if (swims || bathes) wet.Add(actor);
            switch (clock.Step(swims || bathes, raining, outdoors, true, config.WashInWater, config.WashInRain, config.RainWashMinutes, out var index))
            {
                case WashRinse.Water: cum.Rinse(owner, index, swims ? CleanCause.Water : CleanCause.Bath); break;
                case WashRinse.Rain: cum.Rinse(owner, index, CleanCause.Rain); break;
            }
        }
        // Whoever came clean starts afresh next time.
        if (clocks.Count > dirty.Count)
            foreach (var owner in clocks.Keys.ToList())
                if (!dirty.Contains(owner)) clocks.Remove(owner);
        if (floor.Step(false, raining, outdoors, cum.KeptOnFloor, false, config.WashInRain, config.RainWashMinutes, out var floorIndex) == WashRinse.Rain)
            cum.RinseFloor(floorIndex);
        inWater = wet;
    }

    /// Debug: what the watch makes of one character just now.
    public string Describe(nint actor, nint me)
    {
        if (actor == 0) return "nobody";
        FindBaths();
        return $"{(Swimming(actor, me) ? "swimming" : "not swimming")}, {(InBath(((GameObject*)actor)->Position) ? "in a bath" : "no bath")} ({baths.Count} placed here), " +
               $"{(IsRaining() ? "raining" : "no rain")}, {(IsOutdoors() ? "outdoors" : "not outdoors")}";
    }

    /// Swimming or diving: the player by the game's own conditions, anyone else by their character's state.
    private static bool Swimming(nint actor, nint me)
    {
        if (actor == me) return Plugin.Condition[ConditionFlag.Swimming] || Plugin.Condition[ConditionFlag.Diving];
        var character = (GameCharacter*)actor;
        return character->IsSwimming;
    }

    /// Where the placed baths and showers are: the current house's furniture indoors, the ward's yard objects outdoors.
    private void FindBaths()
    {
        baths.Clear();
        var housing = HousingManager.Instance();
        if (housing == null || housing->CurrentTerritory == null) return;
        HousingFurnitureManager* furniture;
        HashSet<ushort> rows;
        switch (housing->CurrentTerritory->GetTerritoryType())
        {
            case HousingTerritoryType.Indoor when housing->IndoorTerritory != null:
                furniture = &housing->IndoorTerritory->FurnitureManager;
                rows = indoorBaths;
                break;
            case HousingTerritoryType.Outdoor when housing->OutdoorTerritory != null:
                furniture = &housing->OutdoorTerritory->FurnitureManager;
                rows = yardBaths;
                break;
            default:
                return;
        }
        foreach (var item in furniture->FurnitureVector.AsSpan())
        {
            var f = item.Value;
            if (f != null && rows.Contains((ushort)f->Id)) baths.Add(f->Position);
        }
    }

    private bool InBath(Vector3 at)
    {
        foreach (var bath in baths)
        {
            var (dx, dz) = (bath.X - at.X, bath.Z - at.Z);
            if (dx * dx + dz * dz <= BathRadius * BathRadius && MathF.Abs(bath.Y - at.Y) <= BathHeight) return true;
        }
        return false;
    }

    private static bool IsRaining()
    {
        var weather = WeatherManager.Instance();
        return weather != null && RainWeathers.Contains(weather->GetCurrentWeather());
    }

    private static bool IsOutdoors()
    {
        if (Plugin.Condition[ConditionFlag.BoundByDuty] || Plugin.Condition[ConditionFlag.BoundByDuty56]
            || Plugin.Condition[ConditionFlag.BoundByDuty95])
            return false;
        var territory = Plugin.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(Plugin.ClientState.TerritoryType);
        return territory is { } t && OutdoorUses.Contains((TerritoryIntendedUse)t.TerritoryIntendedUse.RowId);
    }
}
