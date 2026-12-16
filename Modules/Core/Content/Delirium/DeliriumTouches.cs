using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// The Touch modifiers of the fog. A few of the map's own Normal and Magic monsters in it carry one (Mods
/// <c>MonsterAfflictionMagicRewardDebuff*</c>) and their hits put the matching debuff on a Delirious player
/// (BuffDefinitions 1496-1499). Monsters that the fog spawned never carry one.
/// <para>Measured in the official recordings (5 areas): 15 of 2045 Normal and 15 of 256 Magic monsters, no Rare or
/// Unique one, and one kind in each area. The time is the wiki's (three seconds since 3.10.0c), the limit the buff's.</para>
/// </summary>
static class DeliriumTouches
{
    sealed record Kind(ModCatalog.Mod Mod, ushort Debuff);

    const double DebuffSeconds = 3;
    const ushort LightVisual = 1310, LightTag = 1496;

    static readonly (string Mod, string Debuff)[] Names =
    [
        ("MonsterAfflictionMagicRewardDebuffRecoveryRate__", "affliction_debuff_life_and_es_recovery_rate"),
        ("MonsterAfflictionMagicRewardDebuffActionSpeed", "affliction_debuff_action_speed"),
        ("MonsterAfflictionMagicRewardDebuffDamageTaken", "affliction_debuff_damage_taken"),
        ("MonsterAfflictionMagicRewardDebuffFlaskEffect_", "affliction_debuff_flask_effect_and_charge_gain"),
    ];

    // What each stat of the modifier does to the player: the stat of the debuff, and its sign there.
    static readonly Dictionary<uint, (uint Stat, int Sign)> OnPlayer = new()
    {
        [Stat.AfflictionMonsterDebuffLifeRecoveryRatePlusPctOnHit] = (Stat.LifeRecoveryRatePlusPct, 1),
        [Stat.AfflictionMonsterDebuffEnergyShieldRecoveryRatePlusPctOnHit] = (Stat.EnergyShieldRecoveryRatePlusPct, 1),
        [Stat.AfflictionMonsterDebuffActionSpeedPlusPctOnHit] = (Stat.ActionSpeedMinusPct, -1),
        [Stat.AfflictionMonsterDebuffDamageTakenPlusPctOnHit] = (Stat.BaseDamageTakenPlusPct, 1),
        [Stat.AfflictionMonsterDebuffFlaskEffectPlusPctOnHit] = (Stat.FlaskEffectPlusPct, 1),
        [Stat.AfflictionMonsterDebuffFlaskChargesGainedPlusPctOnHit] = (Stat.ChargesGainedPlusPct, 1),
    };

    static Kind[] kinds = [];
    static ushort light;
    // Each monster is rolled once, when the fog first reaches it. One that carries a modifier shows it itself.
    static readonly ConditionalWeakTable<SpawnedMonster, object> Rolled = [];

    public static void Load()
    {
        light = BuffRows.Find("visual_display_buff_not_hidden");
        kinds = [.. Names.Select(name => (Mod: Items.Mods.ById(name.Mod), Debuff: BuffRows.Find(name.Debuff)))
            .Where(found => found.Mod is not null && found.Debuff != 0).Select(found => new Kind(found.Mod!, found.Debuff))];
    }

    static (Kind Kind, ItemMod Mod)? Of(SpawnedMonster monster)
    {
        foreach (var mod in monster.Mods.Mods)
            foreach (var kind in kinds)
                if (mod.Hash == kind.Mod.Hash) return (kind, mod);
        return null;
    }

    static bool InFog(DeliriumMirrorEncounter.MirrorState state, SpawnedMonster monster, double now)
    {
        var at = monster.Walk.Position(now);
        return state.IsCellInFog(at.X, at.Y);
    }

    /// <summary>The monsters the fog has newly reached are rolled, and those with a modifier shine while they stand in
    /// it. Under the area's frame and the state's lock.</summary>
    public static void Update(Player player, DeliriumMirrorEncounter.MirrorState state, double now, Func<SpawnedMonster, bool> fogBorn)
    {
        if (kinds.Length == 0) return;
        var area = player.Area;
        var random = AreaRng(player);
        int chosen = (state.Touch ??= random.Next(kinds.Length)) % kinds.Length;
        foreach (var (id, monster) in area.Monsters)
        {
            if (monster is not { Hostile: true, Dead: false, Life: > 0, Rarity: MonsterRarity.Normal or MonsterRarity.Magic }) continue;
            bool touched = Of(monster) is not null;
            if (!touched)
            {
                if (Rolled.TryGetValue(monster, out _) || fogBorn(monster) || !InFog(state, monster, now)) continue;
                Rolled.Add(monster, Rolled);
                if (random.Next(monster.Rarity == MonsterRarity.Magic ? 256 : 2045) >= 15) continue;
                Give(player, id, monster, kinds[chosen].Mod.Roll(ModSection.Explicit, random));
            }
            if (InFog(state, monster, now)) area.Buffs.Keep(id, new(light, id, Visual: LightVisual, Tag: LightTag));
            else if (area.Buffs.Has(id, light, id, tag: LightTag)) area.Buffs.Clear(id, light, id, tag: LightTag);
        }
    }

    // The modifier joins the monster's list on its name plate, for the clients that see it and for later ones.
    static void Give(Player player, uint id, SpawnedMonster monster, ItemMod mod)
    {
        monster.Mods = monster.Mods with { Mods = [.. monster.Mods.Mods, mod] };
        var origins = player.Instance.World.MonsterOrigins;
        if (!origins.TryGetValue(id, out var origin)) return;
        origins[id] = origin with { Object = origin.Object with { Mods = monster.Mods.Mods } };
        var magic = new BlobWriter();
        MagicProperties.Write(magic, (byte)monster.Rarity, identified: true, monster.Mods.Mods, monster.Mods.NameWords, origin.Object.Name);
        magic.U8(0);
        player.Area.Delta.Add(id, InstanceEntities.ComponentUpdate(id, 2, magic.ToArray()), $"Delirium touch on monster 0x{id:x}");
    }

    /// <summary>A hit that landed and was not blocked adds one to the player's debuff and starts its time again.</summary>
    public static void OnHit(Player player, DeliriumMirrorEncounter.MirrorState state, SpawnedMonster monster)
    {
        if (Of(monster) is not var (kind, mod) || !InFog(state, monster, AreaTime(player))) return;
        var stats = new Dictionary<uint, int>();
        for (int i = 0; i < kind.Mod.Stats.Count && i < mod.Values.Count; i++)
            if (OnPlayer.TryGetValue(kind.Mod.Stats[i].Id, out var to)) stats[to.Stat] = mod.Values[i] * to.Sign;
        Observe(AddCountedPlayerDebuff(player, kind.Debuff, monster.ObjectId, stats, DebuffSeconds));
    }

    /// <summary>The encounter is over: the monsters stop shining. Under the area's frame.</summary>
    public static void End(Player player)
    {
        foreach (var (id, monster) in player.Area.Monsters)
            if (Of(monster) is not null) player.Area.Buffs.Clear(id, light, id, tag: LightTag);
    }

    /// <summary>The player is not Delirious any more, which ends the debuffs.</summary>
    public static async Task Release(Player player)
    {
        foreach (var kind in kinds) await RemoveTimedPlayerDebuff(player, kind.Debuff);
    }

    static void Observe(Task task)
    {
        if (!task.IsCompletedSuccessfully)
            task.ContinueWith(t => Console.WriteLine($"[delirium] a touch debuff failed: {t.Exception?.GetBaseException().Message}"),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
