using GameServer.Core.World;

public static partial class Game
{
    static bool IsSocketedKillSupport(GemSupports.Applied support) =>
        support.Effect.Id is "SupportTriggerSpellOnKill" or "UniqueSupportCastOnShockedKill";

    static bool IsRingKillSupport(GemSupports.Applied support) => support.Effect.Id == "SupportTriggerSpellOnKill";
    static bool IsShockedKillSupport(GemSupports.Applied support) => support.Effect.Id == "UniqueSupportCastOnShockedKill";

    static GemSupports.Applied? SocketedKillSupport(SupportedGem gem) =>
        gem.Supports.FirstOrDefault(IsSocketedKillSupport);

    static void QueueEquipmentKillTriggersLocked(Player player, SpawnedMonster victim, (int X, int Y) at)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || KingInMists.IsFetish(victim.Variety)) return;
        var sources = ReadEquippedLocalKillFlags(player);
        if (sources.BloodRage.Length != 0) QueueBloodRageOnKillLocked(player, victim, sources.BloodRage);
        if (sources.AnimateWeapon is { } animateWeapon) QueueJorrhastOnKillLocked(player, victim, animateWeapon, at);
        QueueGloveEnchantsOnKillLocked(player, victim, at);
        QueueItemElementalOnKillLocked(player, victim, at);
        if (sources.HasTentacleSmash) QueueTentacleSmashOnKillLocked(player, victim, at);
        if (sources.HasStalkingPustule) QueueStalkingPustuleOnKillLocked(player, victim, at);
        void QueueItemSpellSources(EquipmentKillSource[] list, Func<GemSupports.Applied, bool> match, string label)
        {
            foreach (var source in list)
            {
                if (!RandomRolls.Chance(source.Chance, 100, AreaRng(player))) continue;
                var spells = CaptureStoredItemSpells(player, source.Host, match);
                if (spells.Length == 0) continue;

                // Run the triggered cast after the original kill has committed, retaining its position and gem source.
                int epoch = player.ProjectileEpoch;
                var lifetime = CombatLifetime;
                player.Area.Defer(_ =>
                {
                    if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !player.ProjectileActive(epoch)
                        || InTown(player)) return;
                    var session = ProjectilesFor(player);
                    foreach (var spell in spells)
                        if (TryReleaseStoredItemSpell(player, session, spell, at, label))
                        {
                            session.Enqueue(() => SendNativeCooldownRefresh(player));
                            break;
                        }
                });
            }
        }
        QueueItemSpellSources(sources.SocketedSpells, IsRingKillSupport, "Squirming Terror cost");
        if (sources.ShockedKillSpells.Length != 0
            && victim.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, AreaTime(player)) > 0)
            QueueItemSpellSources(sources.ShockedKillSpells, IsShockedKillSupport, "Shocked enemy kill spell cost");
    }
}
