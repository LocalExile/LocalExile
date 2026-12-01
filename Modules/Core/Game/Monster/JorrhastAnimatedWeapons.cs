using GameServer.Core.World;

public static partial class Game
{
    const string JorrhastAnimateWeaponEffect = "TriggeredAnimateWeapon";
    const string LingeringBladeDagger = "Metadata/Items/Weapons/OneHandWeapons/Daggers/Dagger1";
    const string LingeringBladeBow = "Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow1";

    static void QueueJorrhastOnKillLocked(Player player, SpawnedMonster victim, EquipmentKillSource source, (int X, int Y) at)
    {
        if (KingInMists.IsFetish(victim.Variety) || !RandomRolls.Chance(source.Chance, 100, AreaRng(player))) return;
        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        player.Area.Defer(_ =>
        {
            if (!Current()) return;
            var skill = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
                && s.WornGrant is { EffectId: JorrhastAnimateWeaponEffect } grant && grant.Host == source.Host);
            if (skill?.WornGrant is not { } item || SummonData.Find(item.EffectId) is not { } definition) return;
            var gem = SupportedSkill(player, skill.Id);
            if (!gem.RequirementsMet || gem.WornGrant != item
                || GemSkillInstanceDisabled(player, skill.Effect, skill.Id, triggered: true) is not null) return;
            var session = ProjectilesFor(player);
            session.Enqueue(async () =>
            {
                uint mana = 0, life = 0;
                // Pay at the spawn gate, after checking that this summon can still claim the weapon or blade.
                await CastSummon(player, skill.Id, definition, at, 0, player.ActionInterruptionGeneration,
                    () => Current() && session.Active && SameTriggerSource(gem, SupportedSkill(player, skill.Id)),
                    triggered: true, payForAnimatedSource: () => PayMana(player, skill.Id, out mana, out life, 100, triggered: true));
                if ((mana > 0 || life > 0) && Current()) await SendSkillCost(player, life, "Jorrhast's Blacksteel cost");
            });
        });

        bool Current() => CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime) && player.ProjectileActive(epoch)
            && player.PlayerLife > 0 && !player.Paused && !player.LeavingArea && player.PendingTransfer is null && !InTown(player);
    }

    internal static AnimatedSource? LingeringBladeForAnimate(Player player, (int X, int Y) aim, double radius,
        bool ranged = false, uint targetId = 0)
    {
        double now = AreaTime(player);
        var closest = targetId != 0
            ? player.LingeringBladeSources.SelectMany(state => state.Blades.Select(blade => (state, blade)))
                .FirstOrDefault(entry => entry.blade.Id == targetId && entry.blade.Landed == 0 && entry.blade.Gone > now)
            : player.LingeringBladeSources.SelectMany(state => state.Blades.Select(blade => (state, blade)))
                .Where(entry => entry.blade.Landed == 0 && entry.blade.Gone > now && Dist(aim, entry.blade.At) <= radius)
                .OrderBy(entry => Dist(aim, entry.blade.At)).FirstOrDefault();
        string baseId = ranged ? LingeringBladeBow : LingeringBladeDagger;
        if (closest.state is null || ItemsFor(player).ById(baseId) is not { } weaponBase) return null;
        return new(closest.blade.Id, null, new() { [PlayerInventories.Weapon1] = ItemCatalog.Create(weaponBase) },
            BladeSource: closest.state, BladeAt: closest.blade.At);
    }
}
