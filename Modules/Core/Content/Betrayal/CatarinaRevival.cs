using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string Brazier = "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/FireToGhostflameBrazier";
    static readonly StateMachineData Fire = new([0], 0, ["fire_type"]);
    internal sealed record Revival(uint[] Djinn, uint[] Braziers, double? At = null, uint? Wave = null);

    // entrance.arm has eight named corpses and six fire pits. The two ExecuteGEAL
    // effects on the first form select the revival targets and the size of the wave.
    static ClientRow CatarinaScript(SkillCatalog catalog, string effect) => ClientTables.Table("ExecuteGEAL")
        .First("Id", catalog.BehaviourVariation(catalog.EffectRow(effect)).ToString())!.Value;

    static async Task PlaceDjinn(Player player, Live live)
    {
        if (player.Layout.Level?.RoomObjects is not { } objects) return;
        var catalog = SkillsFor(player);
        var wave = CatarinaScript(catalog, "BetrayalCatarinaRevive");
        var targets = CatarinaScript(catalog, "BetrayalCatarinaRevive2").Texts("MetadataIDs");
        var djinn = new List<uint>();
        var fires = new List<uint>();
        foreach (var point in objects)
        {
            if (Distance(live.Run.Plan.MemberCell, (point.X, point.Y)) > wave.Int("__col5")) continue;
            if (point.Type == Brazier)
            {
                var obj = new QuestObject(point.X, point.Y, ["Positioned", "BaseEvents", "Animated", "StateMachine", "Transitionable"],
                    point.Rotation, float.IsFinite(point.Z) ? point.Z : null, point.Model) { StateMachine = Fire };
                uint fire = player.Instance.World.TakeObjectId();
                if (await SendWorldCreate(player, fire, () => BetrayalWire.Create(fire, point.Type, obj.Blob()),
                    "0x02bb Catarina brazier", wake: true, awaitBirth: false)) fires.Add(fire);
                continue;
            }
            // The fourth melee variety and its authored point end in '_' but the target list does not.
            if (!targets.Contains(point.Type.TrimEnd('_')) || Monsters.Find(point.Type) is not { Supported: true } variety
                || Emerges.ClipIndex(variety) == null) continue;
            // Own the Transitionable step instead of letting the global proximity watcher wake them.
            uint id = await SpawnMonster(player, variety, live.Run.Level, MonsterRarity.Normal, point.X, point.Y,
                unrisen: false, rotation: point.Rotation, bulk: true, placement: MonsterPlacement.Established,
                // The four casters grant Melee but have only spell animations.
                ownedKit: MemberSkills.Kit(player, variety, live.Run.Level, MonsterModEffects.None),
                shape: obj => obj with { TransitionState = MonsterEmerge.UnrisenState }, owned: (_, body) =>
                {
                    body.ScriptHeld = body.DamageImmune = body.NonBlocking = true;
                    body.NoRewards = body.ExcludedFromRemaining = true;
                    // Non-hostile until raised. A temporary ally can still attack enemies,
                    // so hold its actions as well as protecting it from players.
                    body.BusyUntil = double.PositiveInfinity;
                    body.SetTemporaryAllyUntil(double.PositiveInfinity);
                });
            if (id != 0) djinn.Add(id);
        }
        if (djinn.Count + fires.Count == 0) return;
        live.Revive = new([.. djinn], [.. fires]);
        await SayJun(player, (343, 2795), "Forbidden Vault");
    }

    // Start once at engagement. The animation's delay runs on the shared area
    // clock, including when the party runner changes or the module reloads.
    async Task StartRevival(Player player, Live live)
    {
        if (live.Revive is not { At: null } rite) return;
        if (live.Run.MemberBody is not SpawnedMonster body || body.Variety is not { } variety) return;
        var catalog = SkillsFor(player);
        int effect = catalog.EffectRow("BetrayalCatarinaRevive");
        double duration = catalog.CastTimeMs(effect) / 1000d;
        double contact = catalog.MonsterContact(variety.Id, "SpellAreaOfEffectFire", body.Sequence)?.ContactFraction ?? .6;
        double now = AreaTime(player);
        live.Revive = rite with { At = now + duration * contact };
        body.BusyUntil = Math.Max(body.BusyUntil, now + duration);
        await SendWorldRecord(player, live.Run.Member,
            InstanceProtocol.ActorAnimation(live.Run.Member, (float)duration, (byte)SkillCatalog.EffectAnimationRow(effect)!),
            "0x01d1 Catarina raises the Order of the Djinn");
    }

    async Task RevivalWave(Player player, Live live, Revival rite, double contact)
    {
        var row = CatarinaScript(SkillsFor(player), "BetrayalCatarinaRevive");
        var art = ClientTables.Table("MiscAnimated")[row.Ints("MiscAnimated").Single()];
        var at = live.Run.Plan.MemberCell;
        uint wave = player.Instance.World.TakeObjectId();
        var obj = new EffectObject(at.X, at.Y, art.Text("AOFile")!);
        if (!await SendWorldCreate(player, wave, () => BetrayalWire.Create(wave, EffectObject.TypePath, obj.Blob()),
            "0x02bb Catarina revival wave", wake: true, awaitBirth: false)) wave = 0;
        live.Revive = rite with { At = contact + row.Int("__col2") / 1000d, Wave = wave };
        foreach (uint id in rite.Djinn)
            if (player.Area.Monsters.TryGetValue(id, out var body))
                await SetMonsterStateAsync(player, id, body, "being_revived", 1);
        Persist(player, live);
    }

    async Task RaiseDjinn(Player player, Live live, double now)
    {
        if (live.Revive is not { At: double due } rite || now < due) return;
        if (rite.Wave is not uint wave)
        {
            await RevivalWave(player, live, rite, due);
            return;
        }
        if (wave != 0) await SendWorldRemoval(player, wave, "0x02bd Catarina revival wave");
        foreach (uint id in rite.Braziers)
        {
            await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 4, 2), "0x02bc brazier transition");
            await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, 3, Fire.Set("fire_type", 1)),
                "0x02bc ghostflame");
        }
        foreach (uint id in rite.Djinn)
        {
            if (!player.Area.Monsters.TryGetValue(id, out var body) || body.Dead || body.Variety is not { } variety
                || !player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) || !body.ScriptHeld) continue;
            var world = player.Instance.World;
            world.MonsterOrigins[id] = origin with { Object = origin.Object with { TransitionState = MonsterEmerge.RisenState(variety) } };
            double duration = Emerges.Seconds(variety);
            body.BusyUntil = now + duration;
            body.ScriptHeld = body.DamageImmune = body.NonBlocking = false;
            body.SetTemporaryAllyUntil(0);
            await SetMonsterStateAsync(player, id, body, [("being_revived", 0), ("no_collision", 0)]);
            await Emerge(player, id, body, body.Walk.Position(now), duration);
        }
        live.Revive = null;
        Persist(player, live);
        if (rite.Djinn.Length != 0) await SayJun(player, (343, 2796), "Order of the Djinn revived");
    }
}
