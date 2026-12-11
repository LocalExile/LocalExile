using GameServer.Core.World;

public static partial class Game
{
    internal const int IceElementalColdThorns = 4675, GrennTempestShield = 1574;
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
        if (MonsterSkills.ActiveSkillBuff(monster, GrennTempestShield, now) is not { } buff) return;
        int maximum = buff.GetValueOrDefault(Stat.SpellMaximumBaseLightningDamage);
        if (maximum <= 0) return;
        int minimum = Math.Clamp(buff.GetValueOrDefault(Stat.SpellMinimumBaseLightningDamage), 0, maximum);
        var payload = new MonsterAttack(0, 0, 0,
            DamagePacket.Of(DamageType.Lightning, minimum, maximum))
        {
            Effect = GrennTempestShield,
            Ranged = true,
            Spell = true,
        };
        EnqueueMonsterTempestShield(player, monster, payload, buff);
    }

    static void EnqueueMonsterTempestShield(Player player, SpawnedMonster monster, MonsterAttack payload,
        IReadOnlyDictionary<uint, int> buff)
    {
        var instance = player.Instance;
        uint source = monster.ObjectId;
        ushort sequence = monster.NextSequence();
        var session = ProjectilesFor(player);
        session.Enqueue(async () =>
        {
            bool Current(Player target) => session.Active && !target.Closed && !target.LeavingArea
                && ReferenceEquals(target.Instance, instance) && MonsterPresent(player, source, monster);
            var centre = player.Walk.Position(AreaTime(player));
            var origin = monster.Walk.Position(AreaTime(player));
            if (!await Lash(player, origin)) return;
            if (buff.GetValueOrDefault(Stat.NumberOfChains) <= 0) return;
            const double reach = 60;
            var next = player.Frames.Players()
                .Where(peer => peer != player && Current(peer) && peer.PlayerLife > 0 && !InGracePeriod(peer))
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

    static void QueueMonsterColdThornsLocked(Player player, SpawnedMonster monster, double now)
    {
        if (MonsterSkills.ActiveSkillBuff(monster, IceElementalColdThorns, now) is not { } buff) return;
        int maximum = buff.GetValueOrDefault(Stat.MaximumColdDamageToReturnWhenHit);
        if (maximum <= 0) return;
        int minimum = Math.Clamp(buff.GetValueOrDefault(Stat.MinimumColdDamageToReturnWhenHit), 0, maximum);
        EnqueueMonsterColdThorns(player, minimum, maximum);
    }

    static void EnqueueMonsterColdThorns(Player player, int minimum, int maximum)
    {
        int epoch = player.IncomingHitEpoch;
        var session = ProjectilesFor(player);
        session.Enqueue(async () =>
        {
            uint manaBefore;
            using (ProjectileMutation(player, advance: false))
            {
                if (!session.Active || player.IncomingHitEpoch != epoch || player.PlayerLife == 0 || InGracePeriod(player)) return;
                manaBefore = player.PlayerMana;
                int amount = minimum == maximum ? maximum
                    : (int)player.IncomingHitRandom.NextInt64(minimum, (long)maximum + 1);
                ApplySelfHitLocked(player, DamagePacket.Of(DamageType.Cold, amount, amount),
                    AreaTime(player), reflectedElemental: true);
            }
            await SendPlayerEnergyShield(player);
            if (player.PlayerMana != manaBefore) await SendPlayerMana(player, "mana after Cold Thorns");
            if (player.PlayerLife == 0)
            {
                await PlayerDied(player, "death from Cold Thorns");
                await CampaignBossHelpers.OnPlayerDiedInBossArea(player);
            }
            else player.Area.Life.Resend(player);
        });
    }
}
