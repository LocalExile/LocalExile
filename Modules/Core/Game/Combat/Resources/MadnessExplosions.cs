using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // PoB other.lua EnemyExplode uses 22 cells. This separate profile has not had its retail radius/art measured;
    // the measured Crusader physical explosion's fixed 25-cell radius does not establish this mechanic's geometry.
    public const int MadnessExplosionBaseRadius = 22;
    const uint MadnessExplosionChance =
        Stat.ExplodeEnemiesFor25PctLifeAsChaosOnKillWhileAffectedByGloriousMadnessChancePct;

    sealed record CapturedMadnessWeapons(WeaponProfile Weapons);
    static readonly RuleTable<MadnessExplosion, CapturedMadnessWeapons> MadnessExplosionWeapons = new();

    static void CaptureMadnessExplosionLocked(Player player, SpawnedMonster corpse)
    {
        if (!corpse.Hostile || player.PlayerLife == 0 || !CurrentGameRules || !MadnessAt(player).Active) return;
        using var scope = new PlayerStatScope(player, fresh: true);
        var playerStats = new Dictionary<uint, int>(CharacterPlayerStats(player));
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        if (!RandomRolls.Chance(Get(MadnessExplosionChance), 100, player.Madness.Random)) return;
        var weapons = WeaponProfileFor(player, activeSet: true);
        var raw = DamagePacket.Of(DamageType.Chaos, corpse.MaxLife * .25, corpse.MaxLife * .25);
        foreach (var type in DamageTypes.ConversionOrder)
        {
            string slug = type.ToString().ToLowerInvariant();
            raw = raw.Add(type, new(Get(Stat.Of($"global_minimum_added_{slug}_damage")), Get(Stat.Of($"global_maximum_added_{slug}_damage"))));
        }
        var receipt = new MadnessExplosion(CombatLifetime!, player, playerStats, raw,
            SkillArea.Radius(MadnessExplosionBaseRadius, Get, spell: false), corpse.Walk.Position(ProjectileWorldTime(player)));
        MadnessExplosionWeapons.AddOrUpdate(receipt, new(weapons));
        corpse.MadnessExplosion = receipt;
    }

    public static void QueueMadnessExplosionLocked(Player player, uint id, SpawnedMonster corpse)
    {
        var receipt = corpse.MadnessExplosion;
        corpse.MadnessExplosion = null;
        if (receipt is not null && ReferenceEquals(receipt.Killer, player)
            && ReferenceEquals(receipt.Owner, CombatLifetime) && CurrentGameRules
            && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && corpse.Hostile && corpse.Life == 0 && corpse.Variety is { } variety && !KingInMists.IsFetish(variety))
            player.Madness.Explosions.Enqueue((id, corpse, receipt));
    }

    public static void MadnessExplosionsLocked(Player player, double now)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Paused) return;
        // Chained explosions enqueue more primitive receipts. Iteration avoids a recursive kill/notification stack.
        while (player.Madness.Explosions.TryDequeue(out var pending))
        {
            var (corpseId, corpse, receipt) = pending;
            if (!ReferenceEquals(receipt.Owner, CombatLifetime) || !ReferenceEquals(receipt.Killer, player)
                || player.Area.Monsters.TryGetValue(corpseId, out var replacement) && !ReferenceEquals(replacement, corpse)) continue;
            var at = receipt.At;
            var playerStats = receipt.Player;
            int Get(uint key) => playerStats.GetValueOrDefault(key);
            var conversion = DamageStats.Conversion(playerStats, Stats, attack: null);
            bool contactDamage = HasContactDamage(Get);
            ReservationDamageProfile Profile(long increased, int webs = 0, bool ignited = false, bool bleeding = false,
                bool lowLife = false, TargetContact contact = default)
            {
                int TargetStat(uint name) => TypedTargetDamageStat(Get, name, ignited, bleeding, lowLife, attack: false);
                int HitStat(uint name) => TargetHitStat(name, TargetStat(name), contact);
                var target = TargetModifiers(Get, lowLife, contact: contact);
                increased += SpiderDamageIncrease(Get, webs);
                var woven = SpiderRawDamage(receipt.Raw, Get, webs);
                var hit = PlayerHitDamage.Resolve(woven.Add(DamageType.Physical, contact.AddedPhysical),
                    HitStat, conversion, spell: false, area: true,
                    secondary: true, additionalIncreased: increased + target.HitIncrease);
                var rows = AilmentPanelStats.Compute(new("secondary", false) { CapturePoisonAgainstVines = true }, woven, conversion, TargetStat,
                    increased + target.AilmentIncrease);
                var ignite = VoraciousFlame(IgniteSettingsFrom(rows, "secondary", TargetStat, player), TargetStat);
                var poison = PoisonSettingsFrom(rows, "secondary", TargetStat, player: player);
                if (target.HitMore != 1) hit = hit.Scale(target.HitMore);
                return target.AilmentMore == 1 ? new(hit, ignite, MonsterIgnites.Settings.None, poison)
                    : new(hit, RepeatAilment(ignite, target.AilmentMore), MonsterIgnites.Settings.None,
                        RepeatAilment(poison, target.AilmentMore));
            }
            var normal = Profile(0);
            var blinded = Get(PlayerHitDamage.VsBlindedDamageStat) is var increased && increased != 0
                ? Profile(increased) : normal;
            var penetration = Penetration.Of(playerStats, Stats, attack: false);
            var resistanceMods = HitResistMods(playerStats);
            var hitRolls = HitRollsFor(playerStats) with { AreaHit = true };
            var weapons = MadnessExplosionWeapons.TryGetValue(receipt, out var capturedWeapons)
                ? capturedWeapons.Weapons : WeaponProfileFor(player, activeSet: true);
            MadnessExplosionWeapons.Remove(receipt);
            int critChance = SecondaryCriticalChance(0, weapons, Get);
            int baseCritMultiplier = CriticalHitMultiplier(150L + GlobalCriticalMultiplierBonus(weapons, Get), playerStats);
            bool previousSecondary = player.Reservations.Secondary;
            player.Reservations.Secondary = true;
            try
            {
                foreach (var (id, target) in player.Area.Monsters.ToArray())
                {
                    if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.NonTargetable || target.Asleep
                        || MonsterAsleep(player, id) || Dist(at, target.Walk.Position(now)) > receipt.Radius) continue;
                    int webs = target.SpiderWebs.Count(now);
                    bool ignited = target.Ignites.IgnitedAt(now), bleeding = target.Bleeds.IgnitedAt(now);
                    bool lowLife = EnemyOnLowLife(target), isBlinded = Blinded(player, id, now);
                    var added = PoachersAddedPhysical(target, now);
                    var profile = !added.IsZero || contactDamage || webs > 0 || ignited || bleeding
                        || lowLife && (Get(DamageVsLowLifePerFrenzy) != 0 || HasLowLifeDamage(Get))
                        ? Profile(isBlinded ? Get(PlayerHitDamage.VsBlindedDamageStat) : 0,
                            webs, ignited, bleeding, lowLife,
                            (contactDamage ? ContactDamage(player, target, now, playerStats) : default)
                            with { AddedPhysical = added })
                        : isBlinded ? blinded : normal;
                    bool critical = CanCritTarget(target, playerStats, now)
                        && RollCriticalStrikeCore(player, critChance, out _, own: null, attack: false, spell: false,
                            skillRoll: null, playerStats, forced: false, random: player.Madness.Random);
                    var rolled = GameEvents.WithOutgoingDamage(player, playerStats, target,
                        hitRolls.Against(target, now).ForCriticalStrike(critical, playerStats, null).RollOutgoingHit(profile.Hit, player.Madness.Random));
                    rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, playerStats);
                    var strike = new HitResistances.Strike(Critical: critical, Attack: false);
                    bool invert = hitRolls.InvertsResistance(player.Madness.Random);
                    var defenses = MonsterHitResistanceRules(target, now, resistanceMods);
                    var shifted = PlayerDamageTaken.ShiftMonsterHit(target.Effects, rolled);
                    var elemental = ReadElementalHitResistances(target, shifted, now, penetration, strike, defenses);
                    var mitigated = shifted.Select((type, range) =>
                    {
                        if (range.IsZero || target.Effects.IsImmuneTo(type)) return default;
                        var (resistanceType, value) = ElementalHitResistance(target, type, penetration, now, strike, defenses, elemental);
                        return range.Scale(Math.Max(0, 1 - HitResistances.FinalValue(resistanceType, value, strike, defenses, invert) / 100));
                    });
                    int witheredElemental = WitheredElementalHitTaken(target, player.Id, now, playerStats);
                    int damage = MonsterTakesMitigated(target, mitigated, spell: false, now, additionalElementalTakenPct: witheredElemental,
                        secondary: true);
                    int criticalMultiplier = critical ? CriticalMultiplierOn(target, baseCritMultiplier, now, playerStats, null, player) : 100;
                    if (critical) damage = DamageModel.CriticalDamage(damage, criticalMultiplier);
                    int chaosDamage = MonsterHitChaosDamage(target, mitigated, false, now, damage,
                        new HitTakenRules(0, witheredElemental, false, Secondary: true));
                    if (ApplyTypedMonsterHitLocked(player, target, damage, chaosDamage, playerStats: playerStats,
                        cull: new Cull(0, 0, CannotKill: playerStats.GetValueOrDefault(Stat.HitsCannotKillEnemies) != 0)
                        { OnlyKillsFrozen = playerStats.GetValueOrDefault(Stat.HitsCanOnlyKillFrozenEnemies) > 0 }) is not { } hit) continue;
                    if (hit.StageStarts)
                    {
                        CommitBossStage(player, id, target, now);
                        hit = hit with { StageStarts = false };
                    }
                    AilmentsOnHitLocked(player, id, target, mitigated, false, critical, criticalMultiplier, playerStats, null, now,
                        player.Madness.Random, sourceEffect: -1, poison: profile.Poison,
                        blind: BlindHitInput.CaptureSecondary(playerStats, null), secondaryHit: true);
                    if (target.Life == 0)
                        KillIgnitedLocked(player, target, profile.Ignite, critical, now, playerStats: playerStats);
                    if (target.Life > 0 && (critical ? profile.Ignite.CriticalMax : profile.Ignite.Max) > 0
                        && IgniteOnHitLocked(player, id, target, profile.Ignite, critical, now) is { } ignite)
                        foreach (var packet in ignite) player.Minions.OutputQueue.Add(new(packet, null, id, target, WorldId: id));
                    // The ordinary accepted-hit path owns rewards, boss phases and further on-kill receipts.
                    CommitAcceptedHitLocked(player, id, target, hit, damage, now, "Madness chaos explosion", playerKill: true);
                }
            }
            finally { player.Reservations.Secondary = previousSecondary; }
            corpse.CorpseConsumed = true;
            player.Area.Monsters.Remove(corpseId);
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(corpseId), "Madness explosion consumes corpse",
                TargetId: corpseId, Kind: PlayerMinions.OutputKind.Remove));
            if (TakeExplosionArt(player, now))
                QueueExplosionEffect(player, at, ChaosExplosionAo, "Madness chaos explosion");
        }
    }
}
