using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryAbyssalCryEffect = 4882;

    static async Task ResolveMercenaryAbyssalCryDeath(Player victim)
    {
        var area = victim.Area;
        double now = AreaTime(victim);
        ushort row = MonsterSkills.AbyssalCryRow;
        var debuff = ActivePlayerDebuffs(victim, now).FirstOrDefault(d => d.Row == row);
        if (row == 0 || debuff is null || debuff.Stats.GetValueOrDefault(Stat.AbyssalCryPctMaxLifeAsChaosOnDeath) is not (> 0 and var percent)
            || !area.Monsters.TryGetValue(debuff.Caster, out var owner) || !owner.Hostile || owner.Dead || owner.Life == 0
            || !owner.CanFight(victim) || MonsterDamageSuppressed(owner, now))
            return;

        var at = victim.Walk.Position(now);
        var stats = GolemData.Skill(SkillsFor(victim), MercenaryAbyssalCryEffect, owner.Level).Stats;
        int Get(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + owner.Effects[key]);
        double radius = SkillArea.Radius(InfernalCryExplosionRadius, Get, spell: false);
        double rawDamage = victim.PlayerMaxLife * (percent / 100d);
        var explosion = owner.Mods.Effects.Hit(DamagePacket.Of(DamageType.Chaos, rawDamage, rawDamage), owner.Level);
        var blast = new MonsterAttack(0, 0, radius, explosion)
        {
            Effect = MercenaryAbyssalCryEffect, AreaRadius = radius, Scripted = true, Secondary = true,
        };
        var peers = AreaPlayers(victim).Where(peer => peer.PlayerLife > 0 && owner.CanFight(peer) && MonsterPresent(peer, debuff.Caster, owner)
            && ReferenceEquals(peer.Area, area)).ToArray();
        if (peers.Length == 0) return;

        await SpawnMonsterAreaEffect(peers[0], area, debuff.Caster, owner, at, ChaosExplosionAo, radius, ArtMs(ChaosExplosionAo) / 1000d);
        foreach (var peer in peers)
            await MonsterPeerAreaHit(peer, area, debuff.Caster, owner, blast, at, radius, peer.NextActionSequence(),
                current: () => MonsterPresent(peer, debuff.Caster, owner) && !MonsterDamageSuppressed(owner, AreaTime(peer)));
    }
}
