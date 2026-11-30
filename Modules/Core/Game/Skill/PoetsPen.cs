using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const string PoetsPenFamily = "The Poet's Pen";

    static bool IsPoetsPenSupport(GemSupports.Applied support) => support.Effect.Id == "SupportTriggerSpellOnAttack";

    static GemSupports.Applied? PoetsPenSupport(SupportedGem gem) => gem.Supports.FirstOrDefault(IsPoetsPenSupport);

    sealed class PoetsPenAttack(int action, int interruption, Action complete)
    {
        public readonly int Action = action;
        public readonly int Interruption = interruption;
        public readonly Action Complete = complete;
        public bool Released;
    }

    static readonly RuleTable<Player, PoetsPenAttack> PoetsPenAttacks = new();

    // An ordinary wand bolt or the final projectile of a paid skill arms one trigger at the attack's end.
    static Action? SchedulePoetsPen(Player player, ProjectileSession session, ushort skill, ushort sequence,
        int action, double endsAt, (int X, int Y) aim)
    {
        if (PoetsPenAttacks.TryGetValue(player, out var previous))
        {
            if (previous.Action == action) return null;
            PoetsPenAttacks.Remove(player);
            // The input timer accepts the next attack slightly early. It completes the preceding attack
            // if its last projectile was released and no other action or interruption replaced it.
            if (previous.Action + 1 == action && previous.Released
                && previous.Interruption == player.ActionInterruptionGeneration && PlayerActionCurrent(player, action))
                previous.Complete();
        }

        byte row = AttackHandFor(player, skill, sequence) == AttackHand.Off ? PlayerInventories.Offhand1 : PlayerInventories.Weapon1;
        if (ItemsOf(player).Items(row).FirstOrDefault() is not { } host || IsInactive(player, host.Id)
            || ItemModStats.LocalValue(host.Item, ItemsFor(player).Mods, Stat.TriggerSocketedSpellOnAttackPct)
                is not (> 0 and var chance)) return null;
        var spells = CaptureStoredItemSpells(player, host.Id, IsPoetsPenSupport);
        if (spells.Length == 0) return null;

        var source = new PoetsPenAttack(action, player.ActionInterruptionGeneration, () =>
        {
            if (!session.Active || !CurrentGameWork || player.Paused || player.PendingTransfer is not null
                || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
            ReleasePoetsPen(player, session, host.Id, spells, aim);
        });
        PoetsPenAttacks.AddOrUpdate(player, source);
        return () =>
        {
            source.Released = true;
            session.ScheduleContact(ProjectileRuntime.Time(endsAt), () =>
                PoetsPenAttacks.TryGetValue(player, out var current) && ReferenceEquals(current, source), () =>
            {
                PoetsPenAttacks.Remove(player);
                if (source.Interruption == player.ActionInterruptionGeneration && PlayerActionCurrent(player, action))
                    source.Complete();
            });
        };
    }

    static void ReleasePoetsPen(Player player, ProjectileSession session, uint host,
        SocketedItemTriggerSpell[] spells, (int X, int Y) aim)
    {
        var linkSpells = spells.Select(source => source.Spell).ToArray();
        var rotation = LinkedTriggersOf(player).Rotation;
        var key = (host, -1, PoetsPenFamily);
        int next = rotation.TryGetValue(key, out var previous) && previous.Spells is { } before
            && SameLinkedSpells(before, linkSpells) ? previous.Next : 0;
        for (int i = 0; i < spells.Length; i++)
        {
            int index = (next + i) % spells.Length;
            if (!TryReleaseStoredItemSpell(player, session, spells[index], aim, PoetsPenFamily + " cost")) continue;
            rotation[key] = (linkSpells, (index + 1) % spells.Length);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
            return;
        }
    }
}
