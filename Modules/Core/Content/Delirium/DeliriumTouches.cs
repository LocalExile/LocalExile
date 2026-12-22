using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// The modifiers of the fog. A few of the map's own Normal and Magic monsters in it carry one, never two: a Touch (Mods
/// <c>MonsterAfflictionMagicRewardDebuff*</c>), whose hits put the matching debuff on a Delirious player
/// (BuffDefinitions 1496-1499), Vengeful Blast (<see cref="DeliriumDeathBlast"/>), Vengeful Grip
/// (<see cref="DeliriumDeathGrip"/>), Vengeful Bones (<see cref="DeliriumDeathBones"/>), Vengeful Stalker
/// (<see cref="DeliriumDeathStalker"/>), Vengeful Pack or Vengeful Gang (<see cref="DeliriumDeathPack"/>), Spatial Distortion
/// (<see cref="DeliriumPackTeleport"/>), Banishing Flame (<see cref="DeliriumFireBeam"/>), Crushing Terror
/// (<see cref="DeliriumSlam"/>), Cascading Storm (<see cref="DeliriumStorm"/>), Vengeful Chase (<see cref="DeliriumDeathChase"/>),
/// Vengeful Skyfire (<see cref="DeliriumDeathSkyfire"/>), Vengeful Soul (<see cref="DeliriumDeathSoul"/>). Monsters that the
/// fog spawned never carry one.
/// <para>Measured in the official recordings (5 areas): a Touch on 15 of 2045 Normal and 15 of 256 Magic monsters, no Rare
/// or Unique one, and one kind in each area; Vengeful Blast in 2 of the 5 areas, there on 16 of 837 Normal and 7 of 103
/// Magic monsters; Vengeful Grip in 4 of the 5, there on 4 of 1426 and 7 of 191; Vengeful Bones in 1 of the 5,
/// there on 7 of 331 and 2 of 78; Vengeful Stalker in 2 of the 5, there on 14 of 877 and 8 of 75; Vengeful Pack or Gang in
/// all 5, on 8 of 2045 and 2 of 256. Of 10 such monsters and 10 daemons seen, 16 were Pack and 4 Gang. The Touch's time is
/// the wiki's (three seconds since 3.10.0c), the limit the buff's. Spatial Distortion in 3 of the 5, there on 5 of 1671
/// Normal and Magic monsters (the rarity of two of them was not seen), Banishing Flame in 2 of the 5, there on 5 of 1003
/// (again two not seen). Vengeful Chase in 1 of 6 recordings, there on 10 of 320 Normal and 3 of 74 Magic monsters; the
/// two of them whose light the recording holds wear visual 1309.</para>
/// <para>Own choice: Crushing Terror, Cascading Storm, Vengeful Skyfire and Vengeful Soul are in none of the recordings. One
/// encounter in five has each, there with the share of Banishing Flame. Their lights are the client's BuffTemplates rows for
/// their modifiers: Skyfire visual 1309, Soul visual 1308.</para>
/// </summary>
static class DeliriumTouches
{
    sealed record Kind(ModCatalog.Mod Mod, ushort Debuff, ushort Light);

    const double DebuffSeconds = 3;
    const ushort TouchLight = 1310, BlastLight = 1306, GripLight = 1305, BonesLight = 1309, StalkerLight = 1307, DistortionLight = 1313, FlameLight = 1311, TerrorLight = 1314, StormLight = 1313, ChaseLight = 1309, SkyfireLight = 1309, SoulLight = 1308, LightTag = 1496;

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
    static Kind? blast, grip, bones, stalker, distortion, flame, terror, storm, chase, skyfire, soul, pack, gang;
    static Dictionary<ushort, Kind> byHash = [];
    static ushort light;
    // Each monster is rolled once, when the fog first reaches it. One that carries a modifier shows it itself.
    static readonly ConditionalWeakTable<SpawnedMonster, object> Rolled = [];
    static readonly object Miss = new();
    static readonly ConditionalWeakTable<GameArea, Candidates> ByArea = new();

    // Preserve table order for RNG and watchers. A failed roll is final, including across dormancy.
    // Carriers stay in the list even outside the disk so their visuals and watchers can end.
    sealed class Candidates
    {
        int version = -1;
        readonly List<(uint Id, SpawnedMonster Monster)> entries = [];

        public List<(uint Id, SpawnedMonster Monster)> For(GameArea area)
        {
            if (version == area.MonstersVersion) return entries;
            entries.Clear();
            foreach (var (id, m) in area.Monsters)
                if (m.Rarity is MonsterRarity.Normal or MonsterRarity.Magic
                    && (!Rolled.TryGetValue(m, out var result) || result != Miss))
                    entries.Add((id, m));
            version = area.MonstersVersion;
            return entries;
        }
    }

    public static void Load()
    {
        light = BuffRows.Find("visual_display_buff_not_hidden");
        kinds = [.. Names.Select(name => (Mod: Items.Mods.ById(name.Mod), Debuff: BuffRows.Find(name.Debuff)))
            .Where(found => found.Mod is not null && found.Debuff != 0).Select(found => new Kind(found.Mod!, found.Debuff, TouchLight))];
        blast = Items.Mods.ById("MonsterAfflictionFlameblastOnDeath") is { } mod ? new(mod, 0, BlastLight) : null;
        grip = Items.Mods.ById("MonsterAfflictionAnomalyOnDeath") is { } slow ? new(slow, 0, GripLight) : null;
        bones = Items.Mods.ById("MonsterAfflictionMagicRewardSpineCascadeOnDeath") is { } spikes ? new(spikes, 0, BonesLight) : null;
        stalker = Items.Mods.ById("MonsterAfflictionHasTeleportAndExplodeOnDeathDaemon") is { } hunter ? new(hunter, 0, StalkerLight) : null;
        distortion = Items.Mods.ById("MonsterAfflictionMagicRandomPackTeleport") is { } rift ? new(rift, 0, DistortionLight) : null;
        flame = Items.Mods.ById("MonsterAfflictionMagicRewardFireSnap") is { } beam ? new(beam, 0, FlameLight) : null;
        terror = Items.Mods.ById("MonsterAfflictionMagicRewardSlamma") is { } slam ? new(slam, 0, TerrorLight) : null;
        storm = Items.Mods.ById("MonsterAfflictionMagicRewardLightningBolt") is { } bolt ? new(bolt, 0, StormLight) : null;
        chase = Items.Mods.ById("MonsterAfflictionVolatileOnDeath") is { } volatileCore ? new(volatileCore, 0, ChaseLight) : null;
        skyfire = Items.Mods.ById("MonsterAfflictionFirestormOnDeath") is { } firestorm ? new(firestorm, 0, SkyfireLight) : null;
        soul = Items.Mods.ById("MonsterAfflictionMagicRewardSoulMortarOnDeath") is { } mortar ? new(mortar, 0, SoulLight) : null;
        pack = Items.Mods.ById("MonsterAfflictionSpawnDemonPackOnDeath__") is { } demons ? new(demons, 0, TouchLight) : null;
        gang = Items.Mods.ById("MonsterAfflictionSpawnDemonPackOnDeathMagic") is { } magicDemons ? new(magicDemons, 0, TouchLight) : null;

        Kind?[] all = [.. kinds, blast, grip, bones, stalker, distortion, flame, terror, storm, chase, skyfire, soul, pack, gang];
        var lookup = new Dictionary<ushort, Kind>(all.Length);
        foreach (var kind in all)
            if (kind is not null) lookup.TryAdd(kind.Mod.Hash, kind);
        byHash = lookup;
    }

    static (Kind Kind, ItemMod Mod)? Of(SpawnedMonster monster)
    {
        var mods = monster.Mods.Mods;
        for (int i = 0; i < mods.Count; i++)
        {
            var mod = mods[i];
            if (byHash.TryGetValue(mod.Hash, out var kind)) return (kind, mod);
        }
        return null;
    }

    static bool InFog(DeliriumMirrorEncounter.MirrorState state, SpawnedMonster monster, double now)
    {
        var at = monster.Walk.Position(now);
        return state.IsCellInFog(at.X, at.Y);
    }

    /// <summary>The monsters the fog has newly reached are rolled, and those with a modifier shine while they stand in
    /// it. Under the area's frame and the state's lock. True when it rolled the encounter's choices for the first time.</summary>
    public static bool Update(Player player, DeliriumMirrorEncounter.MirrorState state, double now, Func<SpawnedMonster, bool> fogBorn)
    {
        if (kinds.Length == 0 || light == 0) return false;
        var area = player.Area;
        var random = AreaRng(player);
        bool fresh = state.Touch is null || state.Blasts is null || state.Grips is null || state.Bones is null || state.Stalkers is null
            || state.Distortions is null || state.Flames is null || state.Terrors is null || state.Storms is null || state.Chases is null
            || state.Skyfires is null || state.Souls is null;
        int chosen = (state.Touch ??= random.Next(kinds.Length)) % kinds.Length;
        bool blasts = (state.Blasts ??= random.Next(5) < 2) && blast is not null;
        bool grips = (state.Grips ??= random.Next(5) < 4) && grip is not null;
        bool cascades = (state.Bones ??= random.Next(5) < 1) && bones is not null;
        bool stalkers = (state.Stalkers ??= random.Next(5) < 2) && stalker is not null;
        bool distortions = (state.Distortions ??= random.Next(5) < 3) && distortion is not null;
        bool flames = (state.Flames ??= random.Next(5) < 2) && flame is not null;
        bool terrors = (state.Terrors ??= random.Next(5) < 1) && terror is not null;
        bool storms = (state.Storms ??= random.Next(5) < 1) && storm is not null;
        bool chases = (state.Chases ??= random.Next(6) < 1) && chase is not null;
        bool skyfires = (state.Skyfires ??= random.Next(5) < 1) && skyfire is not null;
        bool souls = (state.Souls ??= random.Next(5) < 1) && soul is not null;
        var candidates = ByArea.GetOrCreateValue(area).For(area);
        int retained = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            var (id, monster) = candidates[i];
            candidates[retained++] = (id, monster);
            if (monster is not { Hostile: true, Dead: false, Life: > 0, Rarity: MonsterRarity.Normal or MonsterRarity.Magic }
                || monster.ExcludedFromRemaining || monster.Scripted) continue;
            var carried = Of(monster)?.Kind;
            if (carried is null)
            {
                if (Rolled.TryGetValue(monster, out _) || fogBorn(monster) || !InFog(state, monster, now)) continue;
                bool magic = monster.Rarity == MonsterRarity.Magic;
                if (random.Next(magic ? 256 : 2045) < 15) carried = kinds[chosen];
                else if (blasts && random.Next(magic ? 103 : 837) < (magic ? 7 : 16)) carried = blast!;
                else if (grips && random.Next(magic ? 191 : 1426) < (magic ? 7 : 4)) carried = grip!;
                else if (cascades && random.Next(magic ? 78 : 331) < (magic ? 2 : 7)) carried = bones!;
                else if (stalkers && random.Next(magic ? 75 : 877) < (magic ? 8 : 14)) carried = stalker!;
                else if (distortions && random.Next(1671) < 5) carried = distortion!;
                else if (flames && random.Next(1003) < 5) carried = flame!;
                else if (terrors && random.Next(1003) < 5) carried = terror!;
                else if (storms && random.Next(1003) < 5) carried = storm!;
                else if (chases && random.Next(magic ? 74 : 320) < (magic ? 3 : 10)) carried = chase!;
                else if (skyfires && random.Next(1003) < 5) carried = skyfire!;
                else if (souls && random.Next(1003) < 5) carried = soul!;
                else if (pack is not null && gang is not null && random.Next(magic ? 256 : 2045) < (magic ? 2 : 8)) carried = random.Next(5) < 4 ? pack : gang;
                else
                {
                    Rolled.Add(monster, Miss);
                    retained--;
                    continue;
                }
                Rolled.Add(monster, Rolled);
                Give(player, id, monster, carried.Mod.Roll(ModSection.Explicit, random));
            }
            bool inFog = InFog(state, monster, now);
            if (carried == stalker) DeliriumDeathStalker.Watch(player, state, id, monster, inFog, now);
            else if (carried == distortion)
            {
                DeliriumPackTeleport.EnsureMod(monster);
                DeliriumApparitions.Watch(DeliriumPackTeleport.Kind, player, state, id, monster, inFog, now);
            }
            else if (carried == flame) DeliriumApparitions.Watch(DeliriumFireBeam.Kind, player, state, id, monster, inFog, now);
            else if (carried == terror) DeliriumApparitions.Watch(DeliriumSlam.Kind, player, state, id, monster, inFog, now);
            else if (carried == storm) DeliriumApparitions.Watch(DeliriumStorm.Kind, player, state, id, monster, inFog, now);
            if (inFog) area.Buffs.Keep(id, new(light, id, Visual: carried.Light, Tag: LightTag));
            else if (area.Buffs.Has(id, light, id, tag: LightTag)) area.Buffs.Clear(id, light, id, tag: LightTag);
        }
        if (retained < candidates.Count) candidates.RemoveRange(retained, candidates.Count - retained);
        return fresh;
    }

    // The modifier joins the monster's list on its name plate, for the clients that see it and for later ones.
    static void Give(Player player, uint id, SpawnedMonster monster, ItemMod mod)
    {
        monster.Mods = monster.Mods with { Mods = [.. monster.Mods.Mods, mod] };
        global::Game.InvalidateRemnantAuraRoster(player.Area);
        var origins = player.Instance.World.MonsterOrigins;
        if (!origins.TryGetValue(id, out var origin)) return;
        origins[id] = origin with { Object = origin.Object with { Mods = monster.Mods.Mods } };
        var magic = new BlobWriter();
        MagicProperties.Write(magic, (byte)monster.Rarity, identified: true, monster.Mods.Mods, monster.Mods.NameWords, origin.Object.Name);
        magic.U8(0);
        player.Area.Delta.Add(id, InstanceEntities.ComponentUpdate(id, 2, magic.ToArray()), $"Delirium modifier on monster 0x{id:x}");
    }

    /// <summary>A hit that landed and was not blocked adds one to the player's debuff and starts its time again.</summary>
    public static void OnHit(Player player, DeliriumMirrorEncounter.MirrorState state, SpawnedMonster monster)
    {
        if (Of(monster) is not var (kind, mod) || kind.Debuff == 0 || !InFog(state, monster, AreaTime(player))) return;
        var stats = new Dictionary<uint, int>();
        for (int i = 0; i < kind.Mod.Stats.Count && i < mod.Values.Count; i++)
            if (OnPlayer.TryGetValue(kind.Mod.Stats[i].Id, out var to)) stats[to.Stat] = mod.Values[i] * to.Sign;
        Observe(AddCountedPlayerDebuff(player, kind.Debuff, monster.ObjectId, stats, DebuffSeconds));
    }

    /// <summary>A monster that dies in the fog with a Vengeful modifier leaves its blast, ground, bones, core, storm, mortar or demons there, whoever killed it.</summary>
    public static void OnKill(KillContext kill, DeliriumMirrorEncounter.MirrorState state,
        Func<Player, DeliriumMirrorEncounter.MirrorState, (int X, int Y), DeliriumVolatiles.PodSummonSpec, Task> summon)
    {
        var kind = Of(kill.Monster)?.Kind;
        if (ReferenceEquals(kind, stalker)) DeliriumDeathStalker.Release(kill.Monster);
        else if (ReferenceEquals(kind, distortion) || ReferenceEquals(kind, flame) || ReferenceEquals(kind, terror)
            || ReferenceEquals(kind, storm)) DeliriumApparitions.Release(kill.Monster);
        if (kind is not null && light != 0)
        {
            var area = kill.Player.Area;
            if (area.Buffs.Has(kill.Monster.ObjectId, light, kill.Monster.ObjectId, tag: LightTag))
                area.Buffs.Clear(kill.Monster.ObjectId, light, kill.Monster.ObjectId, tag: LightTag);
        }
        if (kill.Monster.CreatedAsCorpse || !state.IsCellInFog(kill.At.X, kill.At.Y) || kind is not { } carried) return;
        if (carried == blast) kill.Later(() => DeliriumDeathBlast.Leave(kill.Player, state, kill.Monster.Level, kill.Monster.ObjectId, kill.At));
        else if (carried == grip) kill.Later(() => DeliriumDeathGrip.Leave(kill.Player, kill.Monster.ObjectId, kill.Monster.Level, kill.At));
        else if (carried == bones) kill.Later(() => DeliriumDeathBones.Leave(kill.Player, state, kill.Monster.Level, kill.Monster.ObjectId, kill.At));
        else if (carried == chase) kill.Later(() => DeliriumDeathChase.Leave(kill.Player, state, kill.Monster.Level, kill.Monster.ObjectId, kill.At));
        else if (carried == skyfire) kill.Later(() => DeliriumDeathSkyfire.Leave(kill.Player, state, kill.Monster.Level, kill.Monster.ObjectId, kill.At));
        else if (carried == soul) kill.Later(() => DeliriumDeathSoul.Leave(kill.Player, state, kill.Monster.Level, kill.Monster.ObjectId, kill.At));
        else if (carried == pack || carried == gang) kill.Later(() => DeliriumDeathPack.Leave(kill.Player, state, kill.Monster.Level, kill.Monster.ObjectId, kill.At, carried == gang, summon));
    }

    /// <summary>The encounter is over: the monsters stop shining. Under the area's frame.</summary>
    public static void End(Player player)
    {
        foreach (var (id, monster) in player.Area.Monsters)
        {
            if (Of(monster) is null) continue;
            player.Area.Buffs.Clear(id, light, id, tag: LightTag);
            DeliriumDeathStalker.Release(monster);
            DeliriumApparitions.Release(monster);
        }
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
