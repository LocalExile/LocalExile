using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string ElementalWardingEffect = "ElementalWarding";
    // BuffDefinitions row 1114 (elemental_warding_buff, Stats=['immune_to_curses'], Visual=868).
    public const ushort ElementalWardingBuffRow = 1114;

    sealed class ElementalWardingState
    {
        public double ImmuneUntil = double.NegativeInfinity;
        public ulong Generation;
    }

    static readonly RuleTable<Player, ElementalWardingState> ElementalWardingStates = new();

    /// <summary>Whether the player currently holds Elemental Warding's curse-immunity buff.</summary>
    public static bool ElementalWardingImmunityActive(Player player, double now) =>
        player.PlayerLife > 0
        && ElementalWardingStates.TryGetValue(player, out var state)
        && state.ImmuneUntil > now;

    internal static void ClearElementalWarding(Player player)
    {
        if (!ElementalWardingStates.TryGetValue(player, out var state)) return;
        state.Generation++;
        state.ImmuneUntil = double.NegativeInfinity;
        ElementalWardingStates.Remove(player);
        player.Area?.Buffs.Clear(player.Id, ElementalWardingBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
    }

    internal static void ClearAllElementalWarding()
    {
        foreach (var (player, _) in ElementalWardingStates) ClearElementalWarding(player);
    }

    /// <summary>Whether the player is currently affected by at least one active curse (not merely an enemy being cursed).</summary>
    public static bool PlayerIsCursedAt(Player player, double now)
    {
        if (DebuffsOf.TryGetValue(player, out var set) && ReferenceEquals(set.Area, player.Layout))
        {
            foreach (var debuff in set.Active)
                if (debuff.Until > now && IsPlayerCurseRow(debuff.Row))
                    return true;
        }
        var stats = CharacterPlayerStats(player);
        return stats.GetValueOrDefault(Stat.SelfCursedWithLevelXVulnerability) > 0
            && stats.GetValueOrDefault(Stat.YouAreCursedWithVulnerability) > 0
            && !PlayerRejectsCurse(player, now, stats);
    }

    static void ClearPlayerCursesForWardingLocked(Player player) => RemovePlayerCurses(player);

    // Geofri's Devotion: "Trigger Level 20 Elemental Warding when you Hit an Enemy while Cursed" (melee hit only,
    // 1000 ms cooldown, removes curses, grants 3s curse immunity, and fires a 17-projectile elemental nova).
    internal static bool ReleaseElementalWardingLocked(Player player, ProjectileSession session, ushort skillId,
        uint hostId, (int X, int Y) hitAt, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || !session.Active)
            return false;
        if (IsInactive(player, hostId) || !PlayerIsCursedAt(player, now)) return false;

        var gem = SupportedSkill(player, skillId);
        if (gem.WornGrant is not { EffectId: ElementalWardingEffect } grant || grant.Host != hostId) return false;
        int chance = gem.Stats.GetValueOrDefault(Stat.CastOnMeleeHitIfCursedPct);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is not null)
            return false;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return false;

        var cooldown = CooldownForSkill(player, skillId);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault)
            / RecipientEffectTime.Rate(1, playerStats.GetValueOrDefault);
        if (duration > 0)
        {
            ClearPlayerCursesForWardingLocked(player);
            var state = ElementalWardingStates.GetOrCreateValue(player);
            state.ImmuneUntil = Math.Max(state.ImmuneUntil, now + duration);
            ulong gen = ++state.Generation;
            player.Area.Buffs.Set(player.Id, new(ElementalWardingBuffRow, player.Id, skillId,
                U68: Buff.Seconds(duration)));
            MarkPlayerStats(player, PlayerStatStep.Sources);
            MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
            var area = player.Area;
            AfterSeconds(player, duration + 0.05, () =>
            {
                if (!CurrentGameWork || state.Generation != gen || player.Closed || !ReferenceEquals(player.Area, area)) return;
                using (ProjectileMutation(player, advance: false))
                {
                    if (state.Generation != gen || !ReferenceEquals(player.Area, area)) return;
                    area.Buffs.Clear(player.Id, ElementalWardingBuffRow, player.Id);
                }
                MarkPlayerStats(player, PlayerStatStep.Sources);
                MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
            });
        }

        // Convert 100% of spell base physical damage to a chosen element (Fire / Cold / Lightning) per nova trigger.
        var rng = AreaRng(player);
        var chosenElement = rng.Next(3) switch
        {
            0 => DamageType.Fire,
            1 => DamageType.Cold,
            _ => DamageType.Lightning,
        };
        int minPhys = gem.Stats.GetValueOrDefault(Stat.SpellMinimumBasePhysicalDamage);
        int maxPhys = gem.Stats.GetValueOrDefault(Stat.SpellMaximumBasePhysicalDamage);
        int convertPct = Math.Clamp(gem.Stats.GetValueOrDefault(Stat.ElementalStrikePhysicalDamagePctToConvert), 0, 100);
        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);
        double addedEffectiveness = AddedEffectiveness(player, gem.Effect, gem.Level);
        var basePacket = DamageStats.RawAdded(DamagePacket.Of(DamageType.Physical, minPhys, maxPhys),
            Get, spell: true, addedEffectiveness);
        var conversion = DamageStats.Conversion(combined, Stats, attack: null)
            .AddSkill(DamageType.Physical, chosenElement, convertPct);
        var modifiers = gem.Supports.SelectMany(s => s.Stats)
            .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
            .Select(s => (s.Key, s.Value)).ToList();
        var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
        var packet = PlayerHitDamage.Resolve(basePacket, Get, conversion,
            spell: true, area: false, projectile: true, supportModifiers: modifiers, skillTypes: types);

        if (!packet.IsZero)
        {
            var context = new AilmentPanelStats.Context("spell", Spell: true);
            var ignite = WithIgniteSpread(
                IgniteWithTargetCondition(AilmentPanelStats.Ignite(context, basePacket, conversion, Get, 0),
                    context, basePacket, conversion, Get, Get, 0, player: player),
                playerStats, gem.Stats, spell: true, "spell");
            string projectile = chosenElement switch
            {
                DamageType.Fire => "Metadata/Projectiles/CurseNovaFirePlayer",
                DamageType.Cold => "Metadata/Projectiles/CurseNovaColdPlayer",
                _ => "Metadata/Projectiles/CurseNovaLightningPlayer",
            };
            var centre = player.Walk.Position(now);
            var aim = hitAt == centre ? (X: centre.X + 1, Y: centre.Y) : hitAt;
            var actor = new ProjectileActorKey(player.Id, player.ProjectileEpoch);
            double speed = ProjectileSpeed.CellsPerSecond(600, playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
            var profile = GatewayProjectileDefaults.Resolve(projectile, Get, speed, attack: false) with
            {
                SpreadRadians = Math.Tau,
            };
            session.ReleaseNow(new(profile, actor, actor, 1, new(centre.X, centre.Y), new(aim.X, aim.Y))
            {
                EnemyContactsFrom = Get(Stat.CloseRangeEnemiesAvoidYourProjectiles) != 0
                    ? TargetAccuracy.CloseRangeCells : 0,
                Payload = new ProjectileOffense(packet, true, 0,
                    SupportedCriticalChanceFor(player, gem, release: true, extraIncrease: 0, weaponCritical: null,
                        extraBaseCrit: 0, caster: playerStats),
                    SupportedCriticalMultiplier(player, gem, null, playerStats), "Elemental Warding")
                {
                    SourceSkill = skillId,
                    Effect = gem.Effect,
                    Level = gem.Level,
                    SkillStats = gem.Stats,
                    Ignite = ignite,
                    Leech = HitLeechSources(playerStats, attack: false, gem.Stats),
                    CriticalRoll = CaptureSkillCriticalRoll(player, skillId),
                    Penetration = Penetration.Of(playerStats, Stats, attack: false, gem.Stats),
                    ResistanceMods = HitResistMods(playerStats, gem.Stats),
                    ReturnMultiplier = ProjectileReturn.DamageMore(Get),
                },
            });
        }

        var action = InstanceProtocol.InstantAction(player.Id, skillId, hitAt.X, hitAt.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Elemental Warding triggered on melee hit while cursed"));
        return true;
    }
}
