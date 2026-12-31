using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string DarkEffigyEffect = "SummonDarkEffigy";
    const string DarkEffigyVariety = "Metadata/Monsters/VoodooPole/VoodooPolePlayerSkill_";
    const ushort SoulSplittingNode = 45727;
    const ushort DarkEffigyBeamRow = 500; // MiscBeams.ArchnemesisVoodooDollBeam
    const double DarkEffigyTetherRange = 1000 / WorldUnits.PerCell;

    sealed record DarkEffigy(Player Owner, GameArea Area, uint Id, SpawnedMonster Body, uint Beam,
        int RedirectToEffigy, int RedirectToOwner);
    static readonly RuleTable<Player, DarkEffigy> DarkEffigies = new();
    static readonly RuleTable<SpawnedMonster, DarkEffigy> DarkEffigyBodies = new();

    static async Task<bool> ReleaseDarkEffigy(Player player, ushort skillId, (int X, int Y) aim, Func<bool> current)
    {
        if (!current() || Monsters.Find(DarkEffigyVariety) is not { Supported: true } variety) return false;
        var supported = SupportedSkill(player, skillId);
        if (!supported.RequirementsMet || SkillsFor(player).EffectId(supported.Effect) != DarkEffigyEffect) return false;
        int maxLevel = supported.Stats.GetValueOrDefault(Stat.MinionActorLevelIsUserLevelUpToMaximum);
        byte level = (byte)Math.Clamp(player.Pools.Level, 1, Math.Clamp(maxLevel, 1, 100));
        if (Monsters.BaseLife(variety, level) is not int life) return false;
        int size = Math.Clamp(variety.ObjectSize - 1, 0, 127);
        if (!player.Layout.WalkableFor(aim.X, aim.Y, size) || player.Barrier.Contains(aim))
            aim = NextToPlayer(player, size);
        int toEffigy = Math.Clamp(supported.Stats.GetValueOrDefault(Stat.ShamanVoodooPoleRedirectDamageToPoleAtPctValue), 0, 100);
        int toOwner = Math.Max(0, supported.Stats.GetValueOrDefault(Stat.ShamanVoodooPoleRedirectDamageToPlayerAtPctValue));
        // A friendly scripted actor is not a minion. Its life comes from its native body and the owner's level.
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, aim.X, aim.Y,
            friendly: true, scripted: true, nonBlocking: true, unrisen: false, instanceOwned: true,
            mods: MonsterModSet.None, ownedMaximumLife: (uint)life, ownedCurrent: current,
            owned: (id, body) =>
            {
                if (DarkEffigies.TryGetValue(player, out var previous)) RetireDarkEffigyLocked(previous);
                body.NoRewards = true;
                body.Attack = null;
                var effigy = new DarkEffigy(player, player.Area, id, body, player.TakeObjectId(), toEffigy, toOwner);
                DarkEffigies.AddOrUpdate(player, effigy);
                DarkEffigyBodies.AddOrUpdate(body, effigy);
                var at = body.Walk.Position(AreaTime(player));
                var ownerAt = player.Walk.Position(AreaTime(player));
                var beam = new BeamEffectObject(at.X, at.Y, id,
                    ownerAt.X * BeamEffectObject.WorldPerCell, ownerAt.Y * BeamEffectObject.WorldPerCell,
                    player.Id, DarkEffigyBeamRow);
                byte[] create = InstanceEntities.CreateObject(effigy.Beam, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob());
                player.Minions.OutputQueue.Add(new(create, "Dark Effigy tether created", id, body, WorldId: effigy.Beam, CreatesObject: true));
                player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(effigy.Beam), null, id, body, WorldId: effigy.Beam));
            });
        return id != 0;
    }

    static bool DarkEffigyCurrent(DarkEffigy effigy, double now)
    {
        var player = effigy.Owner;
        return !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && player.Frames.Area == effigy.Area
            && !effigy.Body.Dead && effigy.Body.Life > 0 && effigy.Area.Monsters.GetValueOrDefault(effigy.Id) == effigy.Body
            && Dist(player.Walk.Position(now), effigy.Body.Walk.Position(now)) <= DarkEffigyTetherRange;
    }

    static void TickDarkEffigyLocked(Player player, double now)
    {
        if (DarkEffigies.TryGetValue(player, out var effigy)
            && (!DarkEffigyCurrent(effigy, now) || !player.Character.DescendancyNodes.Contains(SoulSplittingNode)))
            RetireDarkEffigyLocked(effigy);
    }

    static void ClearDarkEffigyForLeaving(Player player)
    {
        if (DarkEffigies.TryGetValue(player, out var effigy)) RetireDarkEffigyLocked(effigy, leaving: true);
    }

    static void RetireDarkEffigyLocked(DarkEffigy effigy, bool leaving = false)
    {
        var player = effigy.Owner;
        DarkEffigies.Remove(player);
        DarkEffigyBodies.Remove(effigy.Body);
        effigy.Body.Dead = true;
        effigy.Body.Life = 0;
        if (effigy.Area.Monsters.GetValueOrDefault(effigy.Id) == effigy.Body)
        {
            effigy.Area.Monsters.Remove(effigy.Id);
            player.Instance.World.MonsterOrigins.TryRemove(effigy.Id, out _);
        }
        if (leaving)
        {
            player.RetiredCombatObjects.Add(effigy.Id);
            player.RetiredCombatObjects.Add(effigy.Beam);
            return;
        }
        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(effigy.Beam), "Dark Effigy tether removed",
            WorldId: effigy.Beam, RemovesObject: true));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(effigy.Id), "Dark Effigy removed",
            WorldId: effigy.Id, RemovesObject: true));
    }

    static int DamageDarkEffigyLocked(DarkEffigy effigy, int damage)
    {
        int loss = (int)Math.Min(damage, (long)effigy.Body.Life);
        if (loss <= 0) return 0;
        effigy.Body.Life -= (uint)loss;
        if (effigy.Body.Life == 0) RetireDarkEffigyLocked(effigy);
        else effigy.Owner.Minions.OutputQueue.Add(new([], "Dark Effigy life", effigy.Id, effigy.Body, PlayerMinions.OutputKind.Life));
        return loss;
    }

    static int DarkEffigyTakeOwnerHitLocked(Player player, int damage, double now)
    {
        if (damage <= 0 || !DarkEffigies.TryGetValue(player, out var effigy) || !DarkEffigyCurrent(effigy, now)) return 0;
        return DamageDarkEffigyLocked(effigy, (int)((long)damage * effigy.RedirectToEffigy / 100));
    }

    /// <summary>Area-hazard contact (ArenaHazards.Hit): the effigy inside the hazard takes the hit as minions do.</summary>
    internal static bool ArenaHazardDarkEffigyHit(Player player, uint attacker, SpawnedMonster source, MonsterAttack attack,
        Func<(int X, int Y), bool> inside, Func<uint, bool>? contact, double now)
    {
        if (!DarkEffigies.TryGetValue(player, out var effigy) || !DarkEffigyCurrent(effigy, now)
            || !inside(effigy.Body.Walk.Position(now)) || contact?.Invoke(effigy.Id) == false) return false;
        return DarkEffigyEnemyHitLocked(effigy, attacker, source, attack, now);
    }

    static bool DarkEffigyEnemyHitLocked(DarkEffigy effigy, uint attacker, SpawnedMonster source, MonsterAttack attack, double now,
        ushort sequence = MonsterActionSequence) =>
        DarkEffigyEnemyHitLocked(effigy, attacker, source, attack, now, sequence, out _);

    // hitRolled: the effigy passed every refusal that comes before the hit's rolls.
    static bool DarkEffigyEnemyHitLocked(DarkEffigy effigy, uint attacker, SpawnedMonster source, MonsterAttack attack, double now,
        ushort sequence, out bool hitRolled)
    {
        hitRolled = false;
        if (!source.Hostile || !DarkEffigyCurrent(effigy, now)) return false;
        // Another player's copy of this shot already made the contact: this one only stops here.
        if (!SharedContactDue(attack, effigy.Body)) return true;
        var player = effigy.Owner;
        if (MercenaryChainHookContact(player, attacker, source, attack, effigy.Body.Walk.Position(now), now)) return false;
        var random = player.IncomingHitRandom;
        var body = effigy.Body;
        if (FriendlyCastShieldBlocksLocked(player, source, body.Walk.Position(now), now)) return false;
        hitRolled = true;
        ApplyMercenaryStrikeContact(player, attacker, source, attack, effigy.Id, body.Walk.Position(now), now, sequence);
        bool spell = attack.Spell && !attack.Secondary;
        int baseCrit = attack.Secondary ? 0 : spell
            ? attack.Effect is int effect ? SkillsFor(player).SpellCritChance(effect, source.Level) ?? 0 : 0
            : MonsterBaseCritChancePermyriad;
        var rolled = MonsterModHit(source, ApplyEnemyAttackResources(player.Area, attacker, source, attack, MonsterTemporaryHit(source, attack.Damage, random, attack: false, spell: false, altarAura: EldritchAltarAuraStats(player, source, PlayerStatValues(player), now)), now).Roll(random),
            body.Life, body.MaxLife, random, out bool critical, now: now,
            cannotCrit: MonsterAttackCannotCrit(player, source, attack), baseCritPermyriad: baseCrit)
            .Scale(SappedDamageFactor(source, now) * source.Ailments.ChillDamageDealtFactor(now));
        int fireConversion = source.Ignites.ActivePhysicalConversion(now);
        int coldConversion = source.Effects[Stat.BaseFromEnemyPhysicalDamagePctToConvertToCold];
        int lightningConversion = source.Ailments.ShockPhysicalConversion(now);
        if (fireConversion > 0 || coldConversion > 0 || lightningConversion > 0)
        {
            var conversions = new Dictionary<uint, int>();
            AddAilmentConversions(conversions, fireConversion, coldConversion, lightningConversion);
            rolled = MonsterModEffects.ConvertHit(rolled,
                DamageStats.Conversion(conversions, Stats, attack: true));
        }
        rolled = LimitMonsterHitTypes(rolled, attack, source.Effects);
        var unimmune = PlayerDamageTaken.ShiftMonsterHit(body.Effects, rolled).Select((type, range) => body.Effects.IsImmuneTo(type) ? default : range);
        var taken = DamageModel.Mitigate(unimmune, type =>
            MonsterHitResistance(body, type, default, now) with { Penetration = body.Effects.PreventsPenetration(type) ? 0 : Math.Max(0, MonsterPenetration(source.Effects, type)) });
        taken = taken.Scale(MonsterDamageTaken(body, spell, now, hit: true));
        int damage = (int)Math.Clamp(taken.MinTotal, 0, int.MaxValue);
        if (!attack.Spell && !attack.Secondary && !MonsterDamageSuppressed(source, now))
        {
            MercenaryRelicOnAttackHitLocked(player, source, now);
            GainEnemyTraumaLocked(player, attacker, source, attack, now);
            GainMercenaryChainRage(player, attacker, source, attack, effigy.Id, body.Walk.Position(now), now);
        }
        if (damage == 0) return true;
        int diverted = 0;
        if (effigy.RedirectToOwner > 0 && !player.Immune)
        {
            var stats = PlayerStatValues(player);
            if (stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) <= 0)
            {
                int redirected = (int)Math.Min(int.MaxValue, (long)damage * effigy.RedirectToOwner / 100);
                int lifeDamage = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, redirected, now, stats);
                lifeDamage = VaalImmortalCallHitLife(player, lifeDamage, now);
                int applied = (int)Math.Min(player.PlayerLife, lifeDamage);
                player.PlayerLife -= (uint)applied;
                RecordRechargeLifeDamage(player, applied, now, stats);
                TrimLeechLocked(player);
                if (player.PlayerLife == 0)
                {
                    int epoch = player.IncomingHitEpoch;
                    ProjectilesFor(player).EnqueueLater(() => PlayerDiedAtEpoch(player,
                        "death from Dark Effigy damage", epoch, cause: DeathCause.DarkEffigy));
                }
                else effigy.Area.Life.Changed(player);
                diverted = (int)Math.Min(damage, (long)lifeDamage * 100 / effigy.RedirectToOwner);
            }
        }
        var from = source.Walk.Position(now);
        var to = body.Walk.Position(now);
        player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionHit(attacker, 0xffff, effigy.Id,
            flags: MonsterHitFlags(blocked: false, critical), kind: 0x03, code: HitCode(taken),
            angle: HitAngle(to.X - from.X, to.Y - from.Y)), "Dark Effigy enemy hit", effigy.Id, body, WorldId: attacker));
        DamageDarkEffigyLocked(effigy, damage - diverted);
        return true;
    }
}
