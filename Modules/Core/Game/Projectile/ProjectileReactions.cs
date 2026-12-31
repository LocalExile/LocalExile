using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public sealed partial class ProjectileSession
    {
        // A burst can roll charges thousands of times with the same equipped items. Re-read the
        // immutable inventory snapshot for each event. Transforms, manifested weapons, inactive requirements, formula
        // hooks and unarmed passives can change independently of that snapshot.
        sealed record ChargeWeapon(object Equipment, ItemCatalog Catalog, long Revision, object? Rules, WeaponProfile Profile);
        ChargeWeapon? chargeWeapon;

        internal WeaponProfile ChargeWeaponForHit()
        {
            if (Quantities.HasOverrides || GameEvents.ItemExtraMods.Any || CurrentEnergyBlade(Player) is not null
                || DancingDervishManifested(Player)
                || InactiveItems.GetValueOrDefault(CharacterName(Player)) is { Count: > 0 })
                return WeaponProfileFor(Player);
            var items = ItemsOf(Player).EquipmentSnapshot();
            var catalog = ItemsFor(Player);
            long revision = catalog.Revision;
            var rules = Program.GameLogicOrNull;
            if (chargeWeapon is { } cached && ReferenceEquals(cached.Equipment, items)
                && ReferenceEquals(cached.Catalog, catalog) && cached.Revision == revision
                && ReferenceEquals(cached.Rules, rules))
                return cached.Profile;
            var profile = WeaponProfileFor(Player);
            if (!profile.Unarmed)
                chargeWeapon = new(items, catalog, revision, rules, profile);
            return profile;
        }
    }

    // A transfer can invalidate the shooter's outbox after the stun cancelled the attack.
    // The visit, displacement and recovery still identify that stun even when the transfer
    // invalidates incoming attacks again. Do not keep a departed session alive for it.
    internal sealed class TravelFlinch(MonsterSkills.TravelMotion motion, int generation, double until,
        float seconds, ProjectileSession session)
    {
        readonly SpawnedMonster.AreaBinding binding = motion.Binding;
        readonly WeakReference<ProjectileSession> shooter = new(session);
        public GameArea Area => binding.Area;

        // A replacement may have started and ended between two sweeps. Once either
        // consumer rejects this recovery, the other cannot resurrect it.
        public bool Current(SpawnedMonster? m)
        {
            if (!ReferenceEquals(motion.PendingFlinch, this)) return false;
            if (m is not null && ReferenceEquals(m.Binding, binding) && !m.Dead && m.Life > 0
                && m.ActorActionGeneration == generation && m.FlinchUntil == until && !motion.NewerAction
                && m.Walk.DisplacementHistoryOwner == motion.Action) return true;
            motion.RetireFlinch();
            return false;
        }

        public byte[]? Present(Player viewer, SpawnedMonster m)
        {
            if (!Current(m)) return null;
            motion.RetireFlinch();
            var packet = ProjectileTakeHit(viewer, binding.Id, m, until, seconds);
            return m.WorldHidden ? null : packet;
        }

        public bool Finish(Player viewer)
        {
            binding.Area.Monsters.TryGetValue(binding.Id, out var m);
            if (!Current(m) || m is null) return true;
            if (shooter.TryGetTarget(out var owner) && owner.Active) return false;
            if (Present(viewer, m) is { } packet) binding.Area.Delta.Add(binding.Id, packet);
            return true;
        }
    }

    static readonly Store<GameArea, List<TravelFlinch>> PendingTravelFlinches = new();

    // The first surviving viewer due for a frame can publish a lost TakeHit to the area.
    static void FinishTravelFlinches(Player viewer)
    {
        if (!PendingTravelFlinches.TryGetValue(viewer.Area, out var pending) || !CurrentGameRules) return;
        for (int i = pending.Count - 1; i >= 0; i--)
            if (pending[i].Finish(viewer)) pending.RemoveAt(i);
    }

    static byte[] ProjectileTakeHit(Player player, uint id, SpawnedMonster target, double until, float stunSeconds)
    {
        StopForTakeHit(target, AreaTime(player));
        if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame
            && target.FlinchUntil == until)
            target.FlinchUntil = LockstepRecoveryEnds(frame, stunSeconds);
        return InstanceProtocol.ActorAnimation(id, stunSeconds, PlayerHitRecovery.TakeHitAnimation);
    }

    public static void CommitBossStage(Player player, uint id, SpawnedMonster monster, double at)
    {
        var session = ProjectilesFor(player);
        CommitProjectileBossStage(session, id, monster, Math.Max(session.Runtime.Now, ProjectileRuntime.Time(at)));
    }

    // Called synchronously under XP -> combat lock. The outbox contains notifications of committed results.
    public static void CommitProjectileHit(ProjectileSession session, ProjectileDamage contact, SpawnedMonster target,
        MonsterHit hit, int damage, ProjectileOffense shot, bool critical, StunHit stun) =>
        CommitProjectileHit(session, contact, target, hit, damage, shot, critical, stun, playerStats: null);

    public static void CommitProjectileHit(ProjectileSession session, ProjectileDamage contact, SpawnedMonster target,
        MonsterHit hit, int damage, ProjectileOffense shot, bool critical, StunHit stun,
        IReadOnlyDictionary<uint, int>? playerStats)
    {
        var player = session.Player;
        double now = contact.At / (double)ProjectileRuntime.QuantaPerSecond;
        if (shot.ActualCaster is null)
        {
            target.PlayerHitAt = Math.Max(target.PlayerHitAt, now);
            RecordOwnerEnemyHitLocked(player, target, now);
            // The "recently" stats (issue #504): a projectile hit is an enemy hit, and a critical one is a crit.
            player.RecentEvents.RecordHit(now, critical, attack: !shot.Spell && !shot.FromTrapOrMine && !shot.Mirage
                && (shot.Effect < 0 || SkillsFor(player).IsAttack(shot.Effect)));
        }
        uint id = contact.Target.Id;
        var random = contact.Projectile.ReactionRandomSource;
        if (hit.Life == 0)
            SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
        // Native Actor TakeHit recovery (0x1d1), as the melee path sends: a rig-only clip (0x1b2) leaves the client
        // monster walking while the server's estimate has stopped (11-skills.md "Hit reaction").
        // Built in the send gate, which places a lockstep client's recovery in its frames (TakeHitPacket).
        var interrupted = MonsterSkills.TravelForFlinch(target)?.CaptureInterruption();
        if (HitReaction.TryFlinch(target, stun, now, random))
        {
            double until = target.FlinchUntil;
            float stunSeconds = MathF.Max(0.05f, (float)(until - now));
            var travel = interrupted?.Queue(until, stunSeconds, session);
            if (travel is not null) PendingTravelFlinches.GetOrCreateValue(travel.Area).Add(travel);
            session.World(id, () => travel is null
                ? ProjectileTakeHit(player, id, target, until, stunSeconds) : travel.Present(player, target),
                GameServer.Core.Diagnostics.ServerTrace.Combat || GameServer.Core.Diagnostics.ServerTrace.Projectiles
                ? $"0x01d1 monster 0x{id:x} TakeHit recovery {stunSeconds:0.000} s (projectile {shot.Label})" : null);
        }
        // The life update follows its hit message in the attacker's turn (HitOrder); one with no hit message stays.
        (uint Key, ushort Hit, ushort Life) order = default;
        if (shot.HitPacket)
        {
            // S→C 0x1af before the life update, as the melee default attack sends it: an immediate package (kind 3) for the
            // shot's action with blood/weapon impact (0x0001 when physical damage is dealt, 0x0200/0x0100 main/off hand),
            // the generic particles and elemental impact sound (0x4000) of its largest damage type, and the critical bit
            // when it crit (3.29.3c FUN_141602cd0, Agents/docs/protocol/11-skills.md §17).
            // Derived byte 2 matches the retained projectile action in Actor +0x1e8..+0x1f0 after the root attack ends.
            var direction = contact.Projectile.Direction;
            var hitPacket = contact.IsArea ? shot.AreaHit ?? shot.Hit : shot.Hit;
            byte code = HitCode(hitPacket, damage, target.MaxLife, critical || hit.Life == 0);
            ushort flags = ProjectileHitFlags(shot, hitPacket, code, critical);
            byte kind = 0x03, angle = ProjectileAngle(direction);
            ConsumeNativeKnockbackLocked(target, ref flags, ref kind, ref angle, out ushort u3c, out ushort u3e);
            // The emitter is the attacker: the player, or his totem. Only the player's own hit goes into his turn of the frame
            // (HitOrder); a totem's stays at the frame's start, as monsters' and minions' hits do.
            uint attacker = contact.Projectile.Use.Emitter.Id;
            if (attacker == player.Id) order = HitOrder(player, player.Id);
            bool confirmedProvisional = false;
            if (session.TryTakeLanding(contact, out var queuedHit, out byte landingIndex) && queuedHit is not null)
            {
                if (kind == 0x03 && queuedHit.Matches(flags, code))
                {
                    queuedHit.Resolve(true);
                    confirmedProvisional = true;
                }
                else
                {
                    // Actual impact upgraded the hit (crit, killing-blow/size code, or native knockback): cancel the
                    // stale provisional kind-2 package and emit the exact confirmed ActionHit package.
                    queuedHit.Resolve(false);
                }
            }
            if (!confirmedProvisional)
            {
                byte derived = landingIndex != 0 ? landingIndex : shot.ActionSequence is not null && !shot.Spell ? (byte)2 : (byte)0;
                session.World(attacker, InstanceProtocol.ActionHit(attacker, shot.ActionSequence ?? 0xffff, id, skillIndex: derived,
                    flags: flags, kind: kind, code: code, angle: angle, u3c: u3c, u3e: u3e,
                    orderKey: order.Key, checkpoint: order.Hit));
            }
        }
        if (GameServer.Core.Diagnostics.ServerTrace.Projectiles)
            Note($"projectile {shot.Label} {contact.Stage} t={now:0.000000} use={contact.Projectile.UseId} entity={contact.Projectile.Id}"
                + $" phase={contact.Phase} form={contact.Projectile.Form} at={contact.Position}"
                + $" target=0x{id:x} damage={damage} life={hit.Life}/{target.MaxLife}");
        if (critical && shot.ActualCaster is null) CommitProjectileCritFlasks(session, now, random);
        if (hit.Life == 0 && shot.FromTotem)
        {
            TotemKillLocked(target, 0);
            TotemDevourOnKillLocked(target, shot.SkillStats);
        }
        // A mirage kill qualifies for owner-aware effects without counting as a direct player hit.
        else if (hit.Life == 0 && shot.Mirage && shot.ActualCaster is not null) OwnedKillLocked(target, 0);
        else if (hit.Life == 1 && shot.ActualCaster is not null) { if (shot.FromTotem) TotemKillLocked(target, 1); else OwnedKillLocked(target, 1); }   // marks a Final Gasp ghost's lethal source only
        if (hit.Life == 0) CommitProjectileKill(session, id, target, contact.At, contact.Projectile.RewardRandomSource, playerKill: shot.ActualCaster is null, skillStats: shot.SkillStats, meleeKill: false, killerId: shot.KillerId ?? contact.Projectile.Use.Emitter.Id);
        if (hit.StageStarts) CommitProjectileBossStage(session, id, target, contact.At);
        // Charges affect the next chronological hit/use, rather than waiting for the presentation ticker.
        var charges = ChargesOf(player);
        if (charges.Pending)
        {
            var final = playerStats ?? CharacterPlayerStats(player);
            int Get(uint key) => final.GetValueOrDefault(key);
            charges.Observe(final, PlayerStatVersion(player, final));
            var step = charges.StepWithActiveRules(now, Get, session.ChargeWeaponForHit, player.PlayerLife > 0,
                player.Walk.Moving(now), InTown(player), random, mineDetonatedRecently: false, channelling: false,
                activeRules: PlayerActiveEffectRulesOf(player));
            foreach (string line in step.Log) Console.WriteLine($"[gateway] {player.Connection.Remote} {line} (projectile hit)");
            ChargeSideEffectsLocked(player, charges, now);
            if (ChargePresentationPending(charges)) session.QueueChargePresentation();
            if (step.CountsChanged)
            {
                player.Pools = PoolsFor(player, player.Pools.Level); player.ApplyMovementSpeed();
                session.QueueChargeStats("projectile hit");
            }
        }
    }

    public static void CommitProjectileBossStage(ProjectileSession session, uint id, SpawnedMonster monster, long at)
    {
        if (monster.StageActionStarted) return;
        var stage = monster.Stage!;
        double now = at / (double)ProjectileRuntime.QuantaPerSecond;
        var pos = monster.Walk.Position(now);
        long recoveryAt = at + ProjectileRuntime.Time(stage.CastSeconds);
        long effectAt = at + ProjectileRuntime.Time(stage.EffectSeconds(monster.Variety is { } variety
            ? SkillsFor(session.Player).MonsterContact(variety.Id, "Throw", 0xffff) : null));
        monster.LastTarget = null;
        monster.BusyUntil = recoveryAt / (double)ProjectileRuntime.QuantaPerSecond;
        monster.StageEffectAt = effectAt / (double)ProjectileRuntime.QuantaPerSecond;
        monster.StageActionStarted = true;
        CampaignBossHelpers.SetInvulnerable(session.Player, id, monster, true, BossForms.CannotBeDamagedBuff);
        if (!session.Player.Connection.LockstepClient) monster.Walk.Order(pos.X, pos.Y, now);
        ushort stageSeq = monster.NextSequence();
        session.World(id, () =>
        {
            double gateAt = session.Player.Connection.LockstepClient && session.Player.Connection.LockstepFrame is { } frame
                ? frame.Start : AreaTime(session.Player);
            if (session.Player.Connection.LockstepClient)
            {
                StepWalkers(session.Player, gateAt);
                pos = monster.Walk.Position(gateAt);
                monster.Walk.Cancel(gateAt);
            }
            return [.. InstanceProtocol.ActionStarted(id, pos.X, pos.Y, pos.X, pos.Y, StageSkillId, stageSeq, session.Player.MonsterOrderFlags), .. InstanceProtocol.ActionEnded(id)];
        }, $"monster 0x{id:x} starts stage t={now:0.000000}; effect={monster.StageEffectAt:0.000000}, recovery={monster.BusyUntil:0.000000}");
        session.Runtime.Schedule(effectAt, Publish);
        session.Runtime.Schedule(recoveryAt, Publish);
        void Publish()
        {
            double time = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            if (AdvanceMonsterStageRecords(session.Player, id, monster, time) is { } bytes)
                session.WorldRecords(id, () => bytes, $"monster 0x{id:x} stage {(monster.StageRunning ? "effect" : "complete")} t={time:0.000000}; life={monster.Life}");
        }
    }

    public static void CommitProjectileKill(ProjectileSession session, uint id, SpawnedMonster monster, long at, Random random,
        bool playerKill = true, IReadOnlyDictionary<uint, int>? skillStats = null) =>
        CommitProjectileKill(session, id, monster, at, random, playerKill, skillStats, meleeKill: false);

    public static void CommitProjectileKill(ProjectileSession session, uint id, SpawnedMonster monster, long at, Random random,
        bool playerKill, IReadOnlyDictionary<uint, int>? skillStats, bool meleeKill) =>
        CommitProjectileKill(session, id, monster, at, random, playerKill, skillStats, meleeKill, killerId: 0);

    internal static void CommitProjectileKill(ProjectileSession session, uint id, SpawnedMonster monster, long at, Random random,
        bool playerKill, IReadOnlyDictionary<uint, int>? skillStats, bool meleeKill, uint killerId)
    {
        var player = session.Player;
        using var statScope = new PlayerStatScope(player);
        var recipients = GameEvents.TakeKillRecipients(player, monster);
        BeginPortTransition(player, id, monster);
        bool sharedWorldMonster = player.Instance?.World.MonsterOrigins.ContainsKey(id) == true;
        if (player.Area.Owned) player.Area.Delta.DiscardActions(id);
        ClearCorpseRarityLook(player, id, monster);
        double now = at / (double)ProjectileRuntime.QuantaPerSecond;
        var position = monster.Walk.Position(now);
        monster.RecordRitualTributeAtDeath(player, now);
        if (monster.ShockedAtDeath is null) CaptureLootAilmentsAtDeath(monster, now);
        bool creditedByGravebind = !playerKill && GravebindCreditsKill(player, position, now);
        if (playerKill) RecordVaalDeathFortification(player, monster);
        playerKill |= creditedByGravebind;
        SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        var gravebindRecipient = sharedWorldMonster && !creditedByGravebind
            ? GravebindPartyRecipient(player, id, position, now) : null;
        bool personalKill = playerKill && gravebindRecipient is null;
        // The projectile's lethal hit froze this decision before the output queue can publish it.
        TinctureKillBonus? tinctureKill;
        bool destroyCorpse;
        tinctureKill = playerKill ? TakeTinctureKill(player, monster) : null;
        destroyCorpse = playerKill && TakeUnhingedHitKillLocked(player, monster);
        QueueEssenceDeathSpawnLocked(player, id, monster);
        if (playerKill) QueueMadnessExplosionLocked(player, id, monster);
        if (!destroyCorpse || HardcoreProgressBlocked(player) || monster.Variety is null || !monster.Hostile)
            StopCorpseBlocking(player, id, monster);
        DetonateExplosiveFusesOnDeath(monster, session);
        QueueInfernalBlowDeath(monster, now, session);
        QueueInfernalCryDeath(id, monster, now, session);
        QueueVoltaxicBurstDeath(id, monster, now, session);
        SpreadPestilentStrike(player, id, monster, at / (double)ProjectileRuntime.QuantaPerSecond);
        if (SpreadContagionLocked(player, id, monster, now) is { } contagion)
            session.EnqueueLater(() => ShowContagionSpread(player, contagion.At, contagion.Radius, contagion.Ao));
        // A soul only moves on some kills: an unchanged balance must not take a gate turn through the presentation.
        if (VaalSoulsUnpresented(player))
            session.World(player.Id, () => VaalSoulPresentation(player), "Vaal souls after projectile kill");
        if (personalKill && monster.Hostile)
        {
            IndexExistingHitMarksLocked(player);
            if (HitMarkedMonsters.TryGetValue(monster, out _))
                HitSummonsOnDeathLocked(player, id, monster, now);
        }
        TransferCursesOnDeathLocked(player, monster, now);
        QueueDeathBurst(player, id, monster, position);
        // Match ordinary kills: corpses stay until area teardown, and impales retain their own expiry/hit state.
        if (HardcoreProgressBlocked(player) || monster.Variety is not { } variety || !monster.Hostile) return;
        uint slayer = killerId != 0 ? killerId : playerKill ? player.Id : 0;
        if (!KingInMists.IsFetish(variety) && TryBuildActorOnKill(player, id, monster, player.Id, slayer,
                KillOrder(player, slayer), out var effects) is { } onKill)
        {
            session.World(player.Id, onKill);
            if (effects != null)
                foreach (var effect in effects) session.World(player.Id, effect);
        }
        if (personalKill) QueueItemKillImpaleReflectionLocked(player, monster, now);
        // A shattered kill leaves no corpse: it goes with its burst (Shatter.cs).
        bool shattered = ShatterCorpseLocked(player, id, monster);
        if (shattered)
        {
            var shatterArea = player.Area;
            var shatterInstance = player.Instance;
            int shatterEpoch = player.ProjectileEpoch;
            session.Enqueue(() => SendShatter(player, id, monster, position, shatterArea, shatterInstance, shatterEpoch));
        }
        // Hit-kill corpse destruction (Axe Mastery, Kitava's Feast, Unhinged, Pyre, Cremator): remove the corpse before
        // death skills (e.g. Porcupine spines), corpse consumption, or targeting can observe it.
        bool corpseDestroyed = !shattered && destroyCorpse && DestroyHitKillCorpseLocked(player, id, monster);
        if (corpseDestroyed)
        {
            // The player's output queue drops its item once the player leaves (ProjectileEpoch++ at departure),
            // so the send goes on the area frame and re-selects a viewer still in the area the way DeathBursts
            // does: art and 0x02bd removal must reach a player still here when the killer has left (#2771).
            var corpseArea = player.Area;
            var corpseInstance = player.Instance;
            AreaFrames.Start(async () =>
            {
                // Not the killer's updates or queue guard: they must not drop sends meant for who is still here.
                AreaUpdateContext.Value = null;
                Program.ActingPlayer.Value = null;
                Program.ProjectileOutputGuard.Value = null;
                if (!CurrentGameRules) return;
                bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, corpseArea);
                if (DeathBursts.Actor(player, corpseInstance?.PlayersExcept(player.Id) ?? [], Here) is { } artActor)
                    await SendDestroyedCorpseArt(artActor, position);
                if (DeathBursts.Actor(player, corpseInstance?.PlayersExcept(player.Id) ?? [], Here) is { } removeActor)
                    await SendWorldRemoval(removeActor, id,
                        $"0x02bd corpse 0x{id:x} ({monster.Label}) destroyed on hit kill");
            });
        }
        // Devour consumes the killing blow's corpse: its object leaves before the kill's loot and quest work.
        bool devoured = !corpseDestroyed
            && ConsumeDevouredCorpseLocked(player, id, monster, now, playerConsumes: !IsTotemKill(monster));
        if (devoured)
            session.Enqueue(() => SendWorldRemoval(player, id,
                $"0x02bd corpse 0x{id:x} ({monster.Label}) devoured by the supported skill"));
        else if (!corpseDestroyed && ConsumeVoidSphereCorpseLocked(player, id, monster, now))
            session.WorldRecords(id, () => [InstanceProtocol.RemoveObject(id)], remove: true);
        // The mods (Program.Mods.cs) as in MonsterKilled: their modifiers here, inside the commit; the kill after it.
        var killer = PlayerOf(player);
        var modMonster = DescribeMonster(monster, position, recipients);
        var partyShares = PartyExperienceShares(player, position);
        ShareKillCore(player, id, monster, variety, position, partyShares, now, gravebindRecipient,
            sharedWorldMonster, modMonster);
        if (personalKill)
        {
            WitchbaneOnKill(player, monster, now);
            if (MapDeathMarkDuration(player, monster) is > 0 and var markMs)
                session.EnqueueLater(() => ApplyMapDeathMarkOnKill(player, markMs));
            // The kill's bookkeeping goes behind the presentation queued with it (EnqueueLater): queued in line, it ended
            // the projectile step's world group, and the first kill's life update went a frame before the others.
            if (GameEvents.MonsterKilled.Any)
                session.EnqueueLater(() => GameEvents.RunMonsterKilled(new(PlayerOf(killer), modMonster)));
            if (monster.TauntedAtDeath) RecordTauntedKillLocked(player, now);
            if (OnslaughtOnKill(player, now, monster.TauntedAtDeath, monster))
                session.EnqueueLater(() => SendKillOnslaught(player));
            GainChaoticMightOnKill(player, now);
            if (GrantKillBuffsLocked(player, monster, meleeKill, now, random))
                session.EnqueueLater(() => SendWardBreak(player));
            if (TryRollJewelRound5PunishmentOnKill(player, PlayerStatValues(player), now, random, out var punishment))
                session.EnqueueLater(() => AddPlayerDebuff(player, punishment.Buff, player.Id, punishment.Stats, punishment.BaseSeconds, endsOnDeath: true));
            var killSkill = skillStats ?? TakeAcceptedKillSkill(player);
            var killEvent = ChargesOnKillEvent(player, monster, killSkill);
            if (RecoverOnKill(player, monster, tinctureKill) is int deathEpoch)
                session.EnqueueLater(() => PlayerDiedAtEpoch(player, "death from life lost on kill", deathEpoch,
                    cause: DeathCause.LifeLostOnKill));
            else if (player.PlayerLife > 0)
            {
                if (killEvent is not null) GainAfterKillRecovery(player, killEvent);
                else GainPhasingOnKill(player);
            }
            QueueEquipmentKillTriggersLocked(player, monster, position);
            var explosionStats = PlayerStatValues(player);
            var explosionEquipment = CaptureKillEquipment(player, monster, position, now, explosionStats);
            SporeguardOnKillLocked(player, position, now);
            var explosionSkill = creditedByGravebind ? null : killSkill;
            if (MayExplodeOnKill(player, monster, explosionEquipment, explosionStats, explosionSkill))
                session.EnqueueLater(async () => await ExplodeOnKill(player, id, monster, position, explosionEquipment, explosionSkill));
        }
        else if (gravebindRecipient is null && IsTotemKill(monster)
            && PlayerStatValues(player).GetValueOrDefault(Stat.ExplodeEnemiesFor500PctLifeAsFireOnKillPctChance) > 0)
            session.EnqueueLater(async () => await ExplodeOnKill(player, id, monster, position, totemOnly: true));
        SoulEaterSoul(player, id, position);
        MinionSoulEaterSoulLocked(player, monster, position, now);
        MonsterKits.GrantKinDeathChargesLocked(player.Area, id, monster, now, player);
        session.EnqueueLater(() => MonsterKits.ExecuteDeathSkills(player, id, monster, position));
        bool firstBossKill = AnyFirstKill(player, variety.Id);
        // Queued on the player as a minion kill's flags are: a session item would be lost if an area change started
        // before it ran and then failed.
        if (CommitQuestFlags(player, QuestFlagsOnKill(player, variety.Id)) is { } quest)
            QueueKillQuestFlagsLocked(player, quest);
        var kill = new KillContext(player, monster, variety.Id, position)
        {
            PlayerKill = playerKill, CreditedByGravebind = creditedByGravebind,
            RecipientsAtDeath = recipients,
        };
        if (gravebindRecipient is null)
        {
            foreach (var run in GameEvents.Kill.For(player)) run(kill);
            foreach (var send in kill.Afterwards) session.EnqueueLater(send);
        }
        else if (playerKill && skillStats is null)
            TakeAcceptedKillSkill(player);
        uint xp = 0, gemXp = 0;
        if (!MonsterGivesNoRewards(monster) && player.PlayerLife > 0 && Dist(position, player.Walk.Position(now)) <= ExperienceRange)
            (xp, gemXp) = ComputeKillExperience(player, monster, variety, modMonster, PartyExperienceShareOf(partyShares, player));
        session.AddGemExperience(gemXp);
        if (player.PlayerLife > 0 && QuestsOf(player).LevelAfterKill(player.Layout.Id, variety.Id) is int required and > 1
            && required <= CharacterStats.LevelStarts.Count)
            xp = (uint)Math.Max(xp, Math.Max(0L, (long)CharacterStats.LevelStarts[required - 1] - player.Character.Experience));
        if (xp > 0 && RecordExperienceGain(player, xp) is { } change)
        {
            int level = Progression.LevelFor(change.After, CharacterStats.LevelStarts);
            session.PlayerExperience(change.After);
            if (level != player.Pools.Level)
            {
                int before = CommitExperienceLevel(player, level);
                player.PlayerLife = LifeCap(player); player.PlayerMana = (uint)UnreservedMana(player);
                RefillPlayerEnergyShield(player);
                TrimLeechLocked(player);
                session.Enqueue(() => SendCharacterStats(player, PlayerStatChange.Build));
                session.Enqueue(() => SendPlayerMana(player, "projectile kill level"));
                session.Packet(PassivesMessage(player).Bytes);
                session.Enqueue(() => BroadcastLevelChange(player, level));
                session.Enqueue(() => GameEvents.RunLevelUp(player, before, level));
                session.Enqueue(() => CheckLevelAchievements(player, level));
                session.Enqueue(() => GameEvents.RunPlayerLevelUp(player, level));
                // Account-level persistence is a projection of the committed XP ledger.
                session.Enqueue(async () => { await SynchronizeAccountLevel(player); });
            }
        }
        int speciesFlaskPct = SpeciesFlaskChargesPct(player, monster);
        if (MonsterGrantsKillFlaskCharges(monster, speciesFlaskPct))
        {
            int flaskChargesPct = ActorScale.Saturate((long)(tinctureKill?.FlaskChargesPct ?? 0)
                + BleedingKillFlaskChargesPct(player, monster.BleedSourcesAtDeath?.Contains(player.Id) == true));
            double? killGain = null;
            CommitProjectileFlaskGain(session,
                (_, _) => killGain ??= ScaledKillFlaskCharges(player, monster.Rarity, flaskChargesPct,
                null, speciesFlaskPct),
                MarkedKillFlaskGain(player, monster));
        }
        // The map overlay's "X monsters remain" (S→C 0x1a0): coalesced once per batch instead of once per kill.
        session.QueueRemainingMonsters();
        // Loot rolling is catalogue work (ItemDrops.Roll); doing it under the projectile runtime's Monsters lock held
        // that lock 100-200 ms on a pack kill, and the stat sends and input handlers wait for the same lock. The session's
        // output task runs after it, behind the hits queued with it (EnqueueLater).
        session.EnqueueLater(() => CommitProjectileLoot(session, monster, position, firstBossKill));
    }

    static async Task CommitProjectileLoot(ProjectileSession session, SpawnedMonster monster, (int X, int Y) position, bool firstBossKill = false)
    {
        var player = session.Player;
        if (!session.Active) return;
        var random = AreaRng(player);
        bool animate = AnimateMapWeaponDrops(player, monster);
        var stacked = RollKillLoot(player, monster, position, random, firstBossKill, award: true);
        if (stacked.Count == 0) return;
        foreach (var drop in stacked)
        {
            var (x, y) = ScatterDropPosition(player, position, random);
            if (animate && drop.Type.Components.Contains("Weapon")
                && await MapStrongboxes.SpawnAnimatedReward(player.Instance, player, drop, (x, y), monster.Level)) continue;
            AddProjectileGroundItem(session, new(x, y, drop.Item));
        }
    }

    public static void AddProjectileGroundItem(ProjectileSession session, WorldItemObject ground)
    {
        uint id = session.Player.Instance.Ground.Add(ground, session.Player);
        if (id != 0) PublishProjectileGroundItem(session, id, ground);
    }

    // One admitted create and wake, projected at the gate from the item as it lies there. A pickup that wins the race
    // leaves no item, so the create is suppressed instead of a removal reaching an object the client never saw; the
    // claim on SeenGround keeps the 100 ms ground sync from removing that unseen ID and from creating the drop again.
    public static void PublishProjectileGroundItem(ProjectileSession session, uint id, WorldItemObject ground) =>
        session.Create(id, () => GroundItemPresentation(session.Player, id, justDropped: true, expected: ground, includeWake: false),
            wake: true);

    sealed class FlaskLocalEntry(ModCatalog mods, IReadOnlyDictionary<uint, int> local)
    {
        public readonly ModCatalog Mods = mods;
        public readonly IReadOnlyDictionary<uint, int> Local = local;
    }

    static readonly IReadOnlyDictionary<uint, int> EmptyFlaskLocalStats = new Dictionary<uint, int>();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<ItemMod>, FlaskLocalEntry> FlaskLocalCache = new();

    static IReadOnlyDictionary<uint, int> FlaskLocalStats(Player player, Item item)
    {
        if (item.Mods is not { Count: > 0 } itemMods) return EmptyFlaskLocalStats;
        var catalog = ItemsFor(player).Mods;
        if (FlaskLocalCache.TryGetValue(itemMods, out var cached) && ReferenceEquals(cached.Mods, catalog))
            return cached.Local;
        var local = ItemModStats.Local(item, catalog);
        FlaskLocalCache.AddOrUpdate(itemMods, new(catalog, local));
        return local;
    }

    public static void CommitProjectileFlaskGain(ProjectileSession session,
        Func<InventoryItem, IReadOnlyDictionary<uint, int>, double> gain) => CommitProjectileFlaskGain(session, gain, 0);

    static void CommitProjectileFlaskGain(ProjectileSession session,
        Func<InventoryItem, IReadOnlyDictionary<uint, int>, double> gain, int killIncrease)
    {
        var player = session.Player;
        if (HardcoreProgressBlocked(player)) return;
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        List<(InventoryItem Flask, IReadOnlyDictionary<uint, int> Local, Flasks.Flask Charges, double Gain)>? gaining = null;
        foreach (var flask in items.Items(PlayerInventories.Flask))
        {
            if (catalog.ByHash(flask.Item.TypeHash) is not { } type || catalog.FlaskChargesOf(type) is not { } basis) continue;
            var local = FlaskLocalStats(player, flask.Item);
            var charges = FlaskCharges.Of(basis, local);
            if (flask.Item.Charges >= charges.MaxCharges) continue;
            double amount = gain(flask, local);
            if (amount > 0) (gaining ??= []).Add((flask, local, charges, amount));
        }
        if (gaining is null) return;
        int areaIncrease = ActorScale.Saturate((long)MapFlaskChargeGain(player) + killIncrease);
        var stats = PlayerStatValues(player);
        int Get(uint key) => stats.GetValueOrDefault(key);
        var changed = new List<InventoryItem>(gaining.Count);
        foreach (var (flask, local, charges, amount) in gaining)
        {
            if (!CanGainFlaskCharges(player, flask, local, stats)) continue;
            int whole = player.FlaskChargeCarry.Take(flask.Id, amount * FlaskGainMultiplier(player, flask.Id, local, Get, areaIncrease));
            if (whole > 0 && items.ChangeUnsaved(PlayerInventories.Flask, flask.Id, value => Flasks.Gain(value, charges, whole)) is { } item)
            {
                if (item.Item.Charges >= charges.MaxCharges) player.FlaskChargeCarry.ClearPartial(item.Id);
                changed.Add(item);
            }
        }
        session.FlaskBarChanged(changed);
    }

    public static void CommitProjectileCritFlasks(ProjectileSession session, double at, Random random)
    {
        var player = session.Player;
        if (!player.FlaskChargeCarry.CritReady(at)) return;
        var bar = CritFlaskBar(player);
        if (bar.All(f => f.Full)) return;
        var stats = PlayerStatValues(player);
        bool precision = AffectingAuras(player).Any(a => a.EffectId == "Precision");
        var gains = FlaskCharges.OnCrit(bar, PlayerFlaskCritSources(player, stats, precision), player.FlaskChargeCarry, at, random.Next);
        if (gains.Count > 0) CommitProjectileFlaskGain(session, (f, _) => gains.GetValueOrDefault(f.Id));
    }
}
