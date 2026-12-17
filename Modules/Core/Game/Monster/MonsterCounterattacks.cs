using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int LightningReprisal = 2370;
    internal const int IceElementalColdThorns = 4675, GrennTempestShield = 1574, MercenaryTempestShield = 1572;
    internal const ushort ColdThornsBuffRow = 379;

    static bool MonsterBlocksPlayerHit(Player player, SpawnedMonster monster, Random random, bool spell, double now,
        IReadOnlyDictionary<uint, int>? skill, IReadOnlyDictionary<uint, int>? attacker, bool ownHit = true, bool projectile = false,
        SkillCatalog.Unarmed? weapon = null)
    {
        if (!MonsterBlocks(monster, random, spell, now, skill, attacker, projectile, player.Id, weapon)) return false;
        if (ownHit) QueueMonsterTempestShieldLocked(player, monster, AreaTime(player));
        return true;
    }

    static void QueueMonsterTempestShieldLocked(Player player, SpawnedMonster monster, double now)
    {
        int effect = MercenaryTempestShield;
        var buff = MonsterSkills.ActiveSkillBuff(monster, effect, now);
        if (buff is null)
        {
            effect = GrennTempestShield;
            buff = MonsterSkills.ActiveSkillBuff(monster, effect, now);
        }
        if (buff is null) return;
        int maximum = buff.GetValueOrDefault(Stat.SpellMaximumBaseLightningDamage);
        if (maximum <= 0) return;
        int minimum = Math.Clamp(buff.GetValueOrDefault(Stat.SpellMinimumBaseLightningDamage), 0, maximum);
        var payload = new MonsterAttack(0, 0, 0,
            DamagePacket.Of(DamageType.Lightning, minimum, maximum))
        {
            Effect = effect,
            Ranged = true,
            Spell = true,
        };
        EnqueueMonsterTempestShield(player, monster, payload, buff);
    }

    static void EnqueueMonsterTempestShield(Player player, SpawnedMonster monster, MonsterAttack payload,
        IReadOnlyDictionary<uint, int> buff)
    {
        var area = player.Area;
        uint source = monster.ObjectId;
        ushort sequence = monster.NextSequence();
        var session = ProjectilesFor(player);
        session.Enqueue(async () =>
        {
            bool Current(Player target) => session.Active && !target.Closed && !target.LeavingArea
                && ReferenceEquals(target.Area, area) && MonsterPresent(player, source, monster)
                && monster.Hostile && monster.CanFight(target);
            var centre = player.Walk.Position(AreaTime(player));
            var origin = monster.Walk.Position(AreaTime(player));
            if (!await Lash(player, origin)) return;
            if (buff.GetValueOrDefault(Stat.NumberOfChains) <= 0) return;
            const double reach = 60;
            var next = AreaPlayers(player)
                .Where(peer => peer != player && Current(peer) && !peer.Paused && peer.PlayerLife > 0 && !InGracePeriod(peer))
                .Select(peer => (Player: peer, Distance: Dist(centre, peer.Walk.Position(AreaTime(peer)))))
                .Where(target => target.Distance <= reach)
                .OrderBy(target => target.Distance).ThenBy(target => target.Player.Id).FirstOrDefault().Player;
            if (next is not null) await Lash(next, centre);

            async Task<bool> Lash(Player target, (int X, int Y) from)
            {
                MonsterHitOutcome? outcome = null;
                bool admitted = false;
                await SendWorldRecord(target, source, [], "monster Tempest Shield counterattack", atGate: () =>
                {
                    using (ProjectileMutation(target, phase: "send"))
                    {
                        if (!Current(target) || target.Paused || target.PlayerLife == 0 || InGracePeriod(target))
                            return null;
                        double at = AreaTime(target);
                        admitted = true;
                        return (outcome = CommitMonsterHitLocked(target, source, monster, payload, at,
                            target.Walk.Position(at), from, checkRange: false, sequence: sequence))?.HitPacket;
                    }
                });
                if (outcome is not null) await PresentMonsterHit(target, source, outcome);
                return admitted;
            }
        });
    }

    static void QueueMonsterThornsLocked(Player player, SpawnedMonster monster, double now)
    {
        if (StagedAttack.HeldGeneral(monster)) return;
        var cold = MonsterSkills.ActiveSkillBuff(monster, 2443, now)
            ?? MonsterSkills.ActiveSkillBuff(monster, IceElementalColdThorns, now);
        if (cold?.GetValueOrDefault(Stat.MaximumColdDamageToReturnWhenHit) is > 0 and var maximum)
        {
            int minimum = Math.Clamp(cold.GetValueOrDefault(Stat.MinimumColdDamageToReturnWhenHit), 0, maximum);
            EnqueueMonsterThorns(player, DamageType.Cold, minimum, maximum, "Cold Thorns");
        }
        // Fire Enrage burns whoever hits the monster while it stands.
        if (monster.Effects[Stat.MaximumFireDamageToReturnWhenHit] is > 0 and var most)
            EnqueueMonsterThorns(player, DamageType.Fire, Math.Clamp(monster.Effects[Stat.MinimumFireDamageToReturnWhenHit], 0, most), most, "Fire Enrage");
        if (MonsterSkills.ActiveSkillBuff(monster, 2442, now) is not null)
            QueueLightningReprisalLocked(player, monster, now);
    }

    static void QueueLightningReprisalLocked(Player player, SpawnedMonster monster, double now)
    {
        if (monster.KitReadyAt.GetValueOrDefault(LightningReprisal) > now) return;
        var catalog = SkillsFor(player);
        if (catalog.Projectile("Metadata/Projectiles/SnakeLightningSpray") is not { } art) return;
        var stats = GolemData.Skill(catalog, LightningReprisal, monster.Level).Stats;
        int maximum = stats.GetValueOrDefault(Stat.SpellMaximumBaseLightningDamage);
        if (maximum <= 0) return;
        int minimum = Math.Clamp(stats.GetValueOrDefault(Stat.SpellMinimumBaseLightningDamage), 0, maximum);
        var damage = monster.Mods.Effects.Hit(DamagePacket.Of(DamageType.Lightning, minimum, maximum), monster.Level);
        var shot = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, false, catalog.ProjectileContactCells(art.Id) ?? 2)
        {
            Count = Math.Clamp(1 + stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles), 1, 32),
        };
        var attack = new MonsterAttack(0, 0, 0, damage)
        {
            Effect = LightningReprisal, Spell = true, Ranged = true, Projectile = shot,
        };
        var origin = ProjectileSession.Vector(monster.Walk.Position(now));
        var aim = ProjectileSession.Vector(player.Walk.Position(now));
        var profile = MonsterProjectileProfile(shot,
            Math.Max(.1, ProjectileSpeed.CellsPerSecond(art.Speed, key => monster.Effects[key], stats.GetValueOrDefault)),
            0, 45) with
        {
            NativeVolley = new() { Nova = true },
            Pierce = -1, StopOnEnemy = false,
        };
        var session = ProjectilesFor(player);
        uint id = monster.ObjectId;
        if (!session.Active || !MonsterPresent(player, id, monster)) return;
        monster.KitReadyAt[LightningReprisal] = now + MonsterKits.NativeCooldown(player, LightningReprisal, monster.Level)
            / Math.Max(.01, 1 + monster.Effects[Stat.BaseCooldownSpeedPlusPct] / 100d);
        var owner = session.ActorKey(id, monster);
        ushort sequence = monster.NextSequence();
        session.Schedule(session.Runtime.Now, () => session.Active && MonsterPresent(player, id, monster) && !StagedAttack.HeldGeneral(monster),
            () => new ProjectileUse(profile, owner, owner, 2, origin, aim)
            {
                Sequence = sequence,
                Payload = new HostileProjectileOffense(id, monster, attack, monster.ActionGeneration, "Lightning Reprisal")
                    { Sequence = sequence },
            });
    }

    static void EnqueueMonsterThorns(Player player, DamageType type, int minimum, int maximum, string source)
    {
        int epoch = player.IncomingHitEpoch;
        var session = ProjectilesFor(player);
        session.Enqueue(async () =>
        {
            uint manaBefore;
            using (ProjectileMutation(player, advance: false))
            {
                if (!session.Active || player.IncomingHitEpoch != epoch || !StagedAttack.Eligible(player, player.Instance)) return;
                manaBefore = player.PlayerMana;
                int amount = minimum == maximum ? maximum
                    : (int)player.IncomingHitRandom.NextInt64(minimum, (long)maximum + 1);
                ApplySelfHitLocked(player, DamagePacket.Of(type, amount, amount),
                    AreaTime(player), reflectedElemental: true);
            }
            await SendPlayerEnergyShield(player);
            if (player.PlayerMana != manaBefore) await SendPlayerMana(player, $"mana after {source}");
            if (player.PlayerLife == 0)
            {
                await PlayerDied(player, $"death from {source}");
                await CampaignBossHelpers.OnPlayerDiedInBossArea(player);
            }
            else player.Area.Life.Resend(player);
        });
    }
}
