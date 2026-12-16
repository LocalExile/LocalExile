using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// What the Originator's memory bosses share: a boss created hidden (<c>render = 1</c>) in its intro stance, the room's
/// cinematic (<see cref="MemoryArena"/>), and the lines its figures speak from their own objects.
/// </summary>
abstract class MemoryBossFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    /// <summary>The boss's intro stance in its ACT (whose Idle is the pre-emerge pose and whose ChangeToStance1 is its
    /// cinematic).</summary>
    protected abstract byte CineStance { get; }
    protected readonly InstanceWorld fightWorld = player.Instance.World;
    /// <summary>The client functions of the boss's .ot that show it (S→C 0x285, as the server script calls them).</summary>
    protected abstract string[] RevealFunctions { get; }

    /// <summary>A few frames between the boss's return (its create) and the order for its clip.</summary>
    protected const double CreateGap = 0.3;

    // The bar first shows with the reveal (StartFight, or a fight that skips its memory). After that, a viewer who comes
    // back while the boss sleeps is owed it like any Atlas boss's.
    bool barRevealed;
    protected override bool BarWaitsForReveal => !barRevealed;

    /// <summary>A line heard from its speaker's object (S→C 0x1c7 at that object; 0 plays it globally).</summary>
    protected async Task Speak(uint objectId, ushort line, ushort speaker)
    {
        foreach (var peer in Watchers())
            await Send(peer, InstanceNpcs.TextAudio(objectId, speaker, line), $"{Name} NPCTextAudio {line} at 0x{objectId:x}");
    }

    /// <summary>Brings the hidden boss back for its cinematic: the area's record of it says intro stance and
    /// <c>render = 1</c>, so the client creates it invisible in its cine pose, and it is immune until the fight.</summary>
    protected async Task ReturnForCine(Player player)
    {
        if (boss.States is { } states) boss.States = states.Set("render", 1);
        // No mini life bar and not a target (Legion's hidden generals: hide_mini_life_bar, virtual_is_hidden_monster)
        // until the fight; the Stats component writes them at the frame's start.
        SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.VirtualIsHiddenMonster, 1)]);
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            player.Instance.World.MonsterOrigins[id] = origin with
            {
                Object = origin.Object with { ActorStance = CineStance, StateMachine = boss.States ?? origin.Object.StateMachine },
            };
        player.Area.Buffs.Set(id, new(ImmunityRow, id));
        await SetWorldHidden(player, id, boss, false);
    }

    /// <summary>Shows the boss at <c>render = 2</c> with its reveal functions; switches out of <see cref="CineStance"/>
    /// via <c>S→C 0x01b5</c> and updates <c>MonsterOrigins</c> for later creates.</summary>
    protected async Task Reveal(Player player)
    {
        if (boss.WorldHidden) await SetWorldHidden(player, id, boss, false);
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) && origin.Object.ActorStance != 0)
        {
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { ActorStance = 0 } };
            await SendWorldRecord(player, id,
                InstanceProtocol.SetStance(id, 0, InstanceProtocol.WorldOrderKey(id), 0xa001),
                $"0x01b5 {Name} 0x{id:x} fighting stance");
        }
        await SetMonsterStateAsync(player, id, boss, "render", 2);
        foreach (string function in RevealFunctions)
            await SendWorldRecord(player, id, InstanceEntities.CallFunction(id, function), null);
    }

    /// <summary>The fight begins: the immunity ends, the boss is a target again and its bar shows.</summary>
    protected async Task StartFight(Player player)
    {
        player.Area.Buffs.Clear(id, ImmunityRow, id);
        SetStats(player, id, [(Stat.HideMiniLifeBar, 0), (Stat.VirtualIsHiddenMonster, 0)]);
        await ShowRevealedBar();
    }

    /// <summary>The bar's first showing, once the boss is revealed.</summary>
    protected async Task ShowRevealedBar()
    {
        barRevealed = true;
        await SendToAreaMembers(Present(), peer => ShowBossLifeBar(id, boss, peer));
    }

    /// <summary>One of an object's basic actions (its ACT entry, e.g. <c>Emerge</c>, <c>ChangeToStance1</c>), numbered
    /// from the object's own order counter on a lockstep client, like its other orders.</summary>
    protected async Task PlayBasic(Player player, uint objectId, (int X, int Y) at, string action)
    {
        if (Game.SkillsFor(player).ActionSkillId(action) is not ushort skill) return;
        ushort sequence = player.Connection.LockstepClient && player.Area.Monsters.TryGetValue(objectId, out var actor)
            ? actor.NextSequence() : player.NextActionSequence();
        await All(InstanceProtocol.ActionStartedNow(objectId, at.X, at.Y, at.X, at.Y, skill, sequence, 0x0800, objectId));
    }

    /// <summary>Plays a clip whose hits the controller lands itself (a cast that only sets up its sub-skills).</summary>
    protected void NoContact(Player player, int effect) =>
        SwingWith(player, Attack(player, effect) with { NoContact = true }, effect);

    /// <summary>How near the boss comes to fight in melee, centre to centre (cells). MonsterVarieties'
    /// MaximumAttackDistance (Fear 19) let it swing at a player 17-21 cells away: it stood apart and its slams landed on
    /// the player (live 2026-12-02, 16:39). The live fights show both bosses at the player's side.</summary>
    protected const double MeleeRange = 10;

    /// <summary>Where the boss walks to fight a player: in its reach on its own side of them, not onto the player's
    /// cell. The client's actor stops at the player's body (and an orb's), so an order onto the player's cell left it
    /// running on the spot while the server's walk had it arrive (live 2026-12-02, 16:29). A point inside
    /// <paramref name="blocked"/> (an orb's body, which no path reaches) falls back to the player's cell.</summary>
    protected (int X, int Y) ChaseTarget(Player player, (int X, int Y) from, (int X, int Y) playerAt,
        Func<(int X, int Y), bool>? blocked = null)
    {
        double reach = MeleeRange - 3;
        double d = Distance(from, playerAt);
        if (d <= reach) return player.Layout.Near(playerAt);
        var stop = ((int)Math.Round(playerAt.X + (from.X - playerAt.X) / d * reach),
            (int)Math.Round(playerAt.Y + (from.Y - playerAt.Y) / d * reach));
        var cell = player.Layout.Near(stop);
        return blocked?.Invoke(cell) == true || Distance(cell, stop) > 3 ? player.Layout.Near(playerAt) : cell;
    }

    /// <summary>A walk order went out moments ago: a skill now would reach the client while its actor has only started
    /// the step, carrying a position the actor is not at, and the actor ran on the spot after it (live 2026-12-02,
    /// 16:46:49: a move, then the combo 0.2 s later). The rotation waits this long after each move.</summary>
    protected bool Settling(double now) => now - LastMoveAt < SettleSeconds;
    protected const double SettleSeconds = 0.5;

    /// <summary>The point <paramref name="length"/> cells from <paramref name="from"/> toward <paramref name="to"/>.</summary>
    protected static (int X, int Y) Beyond((int X, int Y) from, (int X, int Y) to, double length)
    {
        double d = Math.Max(1, Distance(from, to));
        return ((int)Math.Round(from.X + (to.X - from.X) / d * length), (int)Math.Round(from.Y + (to.Y - from.Y) / d * length));
    }

    protected double LifeFraction => boss.MaxLife == 0 ? 1 : (double)boss.Life / boss.MaxLife;
}
