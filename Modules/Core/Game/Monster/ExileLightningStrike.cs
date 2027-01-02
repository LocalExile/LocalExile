using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int ExileLightningStrikeEffect = 1515;
    const string ExileLightningStrikeArt = "Metadata/Projectiles/LightningSlash";

    static MonsterHitOutcome? CommitMonsterMeleeContact(Player player, uint id, SpawnedMonster monster,
        MonsterAttack attack, double now, (int X, int Y) here, (int X, int Y)? aim, ushort sequence,
        out MeleeSplashStrike? splash)
    {
        if (attack.Effect == MercenaryGlacialHammer)
            attack = MercenaryGlacialHammerContact(player, monster, attack, now);
        var from = monster.Walk.Position(now);
        var pending = MonsterSplashStrike(player, id, monster, attack, here, player.Id, sequence);
        var outcome = CommitMonsterHitLocked(player, id, monster, attack, now, here, from, checkRange: true, sequence: sequence);
        // The caller sends it after presenting the strike.
        splash = outcome is { Blocked: false } ? pending : null;
        if (attack.Effect == MercenaryVaalMoltenStrikeEffect && attack.Projectile is null)
        {
            var origin = outcome is { Blocked: false }
                ? ProjectileSession.Vector(here) : MoltenStrikeGeometry.SwingOrigin(from, here, attack.Range);
            ReleaseMercenaryMoltenStrike(player, id, monster, attack, origin, here, now, sequence);
        }
        if (attack.Effect == MercenaryFireLightningStrike)
            ReleaseMercenaryFireLightningStrike(player, id, monster, attack, player.Id, here, now, sequence, outcome is { Blocked: false });
        if (attack.Effect == ExileLightningStrikeEffect && CurrentGameWork)
            QueueExileLightningStrike(player, id, monster, attack, from, aim ?? here, outcome, sequence);
        if (outcome is { Blocked: false }) GainStaticEnergy(player, id, monster, attack);
        return outcome;
    }

    static void QueueExileLightningStrike(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, MonsterHitOutcome? outcome, ushort sequence)
    {
        var catalog = SkillsFor(player);
        if (catalog.Projectile(ExileLightningStrikeArt) is not { } art) return;
        var stats = NativeMonsterSkillStats(catalog, ExileLightningStrikeEffect, monster.Level);
        int Get(uint key) => NativeMonsterStat(stats, key);

        if (aim == from) aim = (from.X + 1, from.Y);
        var direction = (ProjectileSession.Vector(aim) - ProjectileSession.Vector(from)).Unit;
        var origin = (from.X + (int)Math.Round(direction.X * 2), from.Y + (int)Math.Round(direction.Y * 2));
        aim = (aim.X + origin.Item1 - from.X, aim.Y + origin.Item2 - from.Y);

        var shot = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, false,
            catalog.ProjectileContactCells(art.Id) ?? 2)
        {
            Count = Math.Max(1, Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles)),
            SpreadRadians = Get(Stat.TotalProjectileSpreadAngleOverride) * Math.PI / 180,
        };
        var payload = attack with
        {
            Damage = attack.Damage.Scale(Math.Max(0, 1 + Get(Stat.ActiveSkillProjectileDamagePlusPctFinal) / 100d)),
            GuaranteedAccuracy = attack.GuaranteedAccuracy || outcome is not null,
            Range = 40,
            Projectile = shot,
            Ranged = true,
        };
        uint? excluded = outcome is null ? null : player.Id;
        var area = player.Area;
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area)).ToArray();
        var party = new PartyShot();
        ProjectilesFor(player).Enqueue(async () => await Task.WhenAll(peers.Select(Release)));

        Task Release(Player peer)
        {
            if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Area, area)
                || peer.PlayerUpdatesState is not PlayerUpdatesState updates)
                return Task.CompletedTask;
            return AsPlayer(peer, updates, () =>
            {
                if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Area, area)) return Task.CompletedTask;
                using var mutation = ProjectileMutation(peer);
                var session = ProjectilesFor(peer);
                var use = MonsterProjectileUse(session, id, monster, party.For(payload, peer), shot,
                    monster.ActionGeneration,
                    orderedAim: aim, sequence: sequence, releasedFrom: origin);
                if (use.Payload is HostileProjectileOffense offense)
                    session.Release(use with { Payload = offense with { ExcludedReceiver = excluded } });
                return Task.CompletedTask;
            });
        }
    }
}
