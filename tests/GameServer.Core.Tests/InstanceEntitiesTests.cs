using GameServer.Core.Protocol.Instance;

namespace GameServer.Core.Tests;

public class InstanceEntitiesTests
{
    [Fact]
    public void A_teleport_follows_the_terrain_unless_given_a_fixed_height()
    {
        // Marker 0 is a fixed height (world z 0), not "none": a player teleported with it stood under raised ground.
        const string header = "01B700003001000000000000000000280000001E";
        Assert.Equal(header + "7FFFFFFF00000000", Convert.ToHexString(InstanceProtocol.Teleport(0x3001, 40, 30)));
        Assert.Equal(header + "7FFFFFFF00000000", Convert.ToHexString(InstanceProtocol.Teleport(0x3001, 40, 30, InstanceProtocol.FollowTerrain)));
        Assert.Equal(header + "0000000000000000", Convert.ToHexString(InstanceProtocol.Teleport(0x3001, 40, 30, 0)));
    }

    [Theory]
    [InlineData(-8, -62.5f, "FFFFFFF8C27A0000")]
    public void Fixed_height_teleports_send_the_signed_marker_and_the_world_z_float(int fixedHeight, float worldZ, string pair)
    {
        // The client copies these two fields to +0x290/+0x2b4. Non-sentinel height reads the float, not the marker.
        Assert.Equal("01B700003001000000000000000000280000001E" + pair,
            Convert.ToHexString(InstanceProtocol.Teleport(0x3001, 40, 30, unchecked((uint)fixedHeight), worldZ)));
    }

    [Theory]
    [InlineData(-8)]
    public void Projectile_creation_and_impact_preserve_the_same_fixed_world_height(int worldZSteps)
    {
        // The blob uses little endian while 0x1b7 uses big endian. Both native handlers retain the marker
        // and world-Z float directly; 0x1ba instead takes worldZSteps, without the marker's sign reversal.
        byte[] blob = new ProjectileObject("Metadata/Projectiles/Fireball", 40, 30, Height: worldZSteps).Blob();
        byte[] stop = InstanceProtocol.Teleport(0x3001, 40, 30, unchecked((uint)-worldZSteps), worldZSteps * 7.8125f);
        Assert.Equal(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(18, 4)),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(stop.AsSpan(20, 4)));
        Assert.Equal(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(22, 4)),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(stop.AsSpan(24, 4)));
    }

    [Theory]
    // Reference values from an independent MurmurHash2 implementation (seed 0).
    [InlineData("Metadata/Characters/Int/Int", 0x9c41993eu)]
    public void Object_type_hash_is_murmur2_of_the_narrowed_path(string path, uint expected)
    {
        Assert.Equal(expected, InstanceEntities.ObjectTypeHash(path));
    }

    [Fact]
    public void Local_player_id_is_a_u32_message()
    {
        Assert.Equal("002200001000", Convert.ToHexString(InstanceEntities.SetLocalPlayer(0x1000)));
    }

    [Fact]
    public void Gold_is_a_big_endian_u32_message()
    {
        Assert.Equal("02AA0001E240", Convert.ToHexString(InstanceEntities.Gold(123456)));
    }

    [Fact]
    public void Create_object_has_entity_header_type_and_blob16()
    {
        byte[] m = InstanceEntities.CreateObject(0x1000, 0x9c41993e, [0xaa, 0xbb]);
        Assert.Equal("02BB" + "00001000" + "00000000" + "0000" + "9C41993E" + "0002" + "AABB", Convert.ToHexString(m));
    }

    [Fact]
    public void Minimal_player_blob_layout()
    {
        byte[] b = new PlayerObject("Ab", ClassIndex: 1, GridX: 0x73, GridY: 0x45, Life: 50, Mana: 40).Blob();
        string hex = Convert.ToHexString(b);
        string pool(uint v) => Convert.ToHexString(BitConverter.GetBytes(v)) + "00000000" + "0000" + "00000000" + "00000000"; // current, reserved 0
        string expected =
            "00" + "00" +                                                     // flags, base data
            "73000000" + "45000000" + "00000000" + "0000" + "0000" +        // Positioned: blocking is the type's own
            "00" + "00000000" + "00000000" + "00" +                           // comp1
            "0000" +                                                          // comp3
            pool(50) + pool(40) + pool(0) + "00" +                            // Life
            "00" +                                                            // Animated
            "02000000" + "41006200" + "01" + "00000000" + "00000000" + "0000" + "0000" + "0000" + "0000" +
            "000000000000000000" + "0000" + "0000" + "00" + "0000000000" + "00000000" + "00" + // Player
            "0000" +                                                          // Inventories
            "00000000" + "0000" + "00" + "00000000" + "00000000" + "0000" +    // comp9
            "00";                                                             // tasks
        Assert.Equal(expected, hex);
    }

    [Fact]
    public void Player_blob_carries_reserved_mana()
    {
        byte[] b = new PlayerObject("Ab", ClassIndex: 1, GridX: 0x73, GridY: 0x45, Life: 50, Mana: 40,
            ManaReserved: 17).Blob();
        string hex = Convert.ToHexString(b);
        int mana = hex.IndexOf("28000000", StringComparison.Ordinal);   // current mana 40, little-endian
        Assert.True(mana >= 0);
        Assert.Equal("11000000", hex.Substring(mana + 8, 8));           // then the reserved amount, 17
    }

    [Fact]
    public void Player_blob_with_stats_and_a_granted_skill()
    {
        // Live 2026-10-17: the default attack (PlayerMelee, GEPL 4474, GESSPL 4430) with the Witch's unarmed stats.
        (uint, int)[] stats = [(0x142, 833), (0x117, 2)];
        byte[] b = new PlayerObject("Ab", ClassIndex: 1, GridX: 0x73, GridY: 0x45, Life: 50, Mana: 40,
            Skills: [new GrantedSkill(0x0102, 4474, 4430, stats)], Stats: stats).Blob();
        string hex = Convert.ToHexString(b);
        const string statList = "02" + "8142" + "8341" + "8117" + "02";       // compact: count, key 0x142 = 833, key 0x117 = 2
        Assert.StartsWith("0000" + "73000000" + "45000000" + "00000000" + "0000" + "0000" +          // flags, base, Positioned
            statList + "00000000" + "00000000" + "00", hex);                  // comp1 = Stats
        string actor =
            "00000000" + "0000" + "00" + "00000000" + "00000000" +           // Actor main body
            "4000" +                                                          // slot 20: f0 0x40 = skill list
            "01" + "0201" + "00" + "7A110000" + "00" + "4E110000" +          // 1 skill: id 0x102, GEPL ref (u8, row 4474, stat set u8, row 4430)
            "00" + "00" + "00000000" + "00000000" + "00000000" + "00" + statList + // flags, supports, 3 × u32, u8, stats
            "00" + "00000000";                                                // no (row, u32, u32) entries, no u32-counted list
        Assert.EndsWith(actor + "00", hex);                                   // then tasks
    }

    [Fact]
    public void Minimal_monster_blob_layout()
    {
        byte[] b = new MonsterObject(0x73, 0x45, Life: 100, MonsterObject.BaseComponents).Blob();
        string pool(uint v) => Convert.ToHexString(BitConverter.GetBytes(v)) + "00000000" + "0000" + "00000000" + "00000000";
        string expected =
            "00" + "00" +                                                     // flags, base data
            "73000000" + "45000000" + "00000000" + "0100" + "0000" +        // Positioned (no Sector prefix), team 1
            "00" + "00000000" + "00000000" + "00" +                           // Stats
            "0800" + "00" + "00" +                                            // ObjectMagicProperties: identified, normal; flags
            "0000" +                                                          // Buffs (BaseEvents, Pathfinding: none)
            pool(100) + pool(0) + pool(0) + "00" +                            // Life
            "00" +                                                            // Animated
            "0000" +                                                          // Inventories
            "00000000" + "0000" + "00" + "00000000" + "00000000" + "0000" +    // Actor (life >= 1: no conditional u8s)
            "00";                                                             // Monster reads nothing; tasks
        Assert.Equal(expected, Convert.ToHexString(b));
        Assert.Equal(110, b.Length);
    }

    [Fact]
    public void Life_update_layout()
    {
        // header, u32 current, u32 reserved, u8 pool (0 = life), u16, u8 — all big-endian.
        Assert.Equal("01B1" + "00003000" + "00000000" + "0000" + "0000004D" + "00000000" + "00" + "0000" + "00",
            Convert.ToHexString(InstanceProtocol.LifeUpdate(0x3000, 77)));
    }

    [Fact]
    public void Animation_update_layout()
    {
        const string header = "01B2" + "00003000" + "00000000" + "0000";
        // Retail 0x141fe58a0: kinds 0/1 carry u32 index + f32 speed (21 B), kinds 2/3 carry f32 speed only (17 B),
        // and kind >= 4 throws "Bad packet: InstanceClientAnimationUpdate".
        byte[] k0 = InstanceProtocol.AnimationUpdate(0x3000, 0, 5, 1f);
        byte[] k1 = InstanceProtocol.AnimationUpdate(0x3000, 1, 7, 2f);
        byte[] k2 = InstanceProtocol.AnimationUpdate(0x3000, 2, 99, 0.5f);
        byte[] k3 = InstanceProtocol.AnimationUpdate(0x3000, 3, 99, 3f);

        Assert.Equal(21, k0.Length);
        Assert.Equal(header + "00" + "00000005" + "3F800000", Convert.ToHexString(k0));
        Assert.Equal(21, k1.Length);
        Assert.Equal(header + "01" + "00000007" + "40000000", Convert.ToHexString(k1));
        Assert.Equal(17, k2.Length);
        Assert.Equal(header + "02" + "3F000000", Convert.ToHexString(k2));
        Assert.Equal(17, k3.Length);
        Assert.Equal(header + "03" + "40400000", Convert.ToHexString(k3));
        Assert.Throws<ArgumentOutOfRangeException>(() => InstanceProtocol.AnimationUpdate(0x3000, 4, 99, 1f));

        Assert.Equal(21, InstanceProtocol.AnimationUpdateLength(0));
        Assert.Equal(21, InstanceProtocol.AnimationUpdateLength(1));
        Assert.Equal(17, InstanceProtocol.AnimationUpdateLength(2));
        Assert.Equal(17, InstanceProtocol.AnimationUpdateLength(3));
        Assert.Equal(-1, InstanceProtocol.AnimationUpdateLength(4));
        Assert.Equal(-1, InstanceProtocol.AnimationUpdateLength(255));
        Assert.Equal("026F0000030000000000000000000063", Convert.ToHexString(InstanceProtocol.AnimatedSwapRow(0x300, 99)));
        Assert.Equal("0271000003000000000000003FC0000001", Convert.ToHexString(InstanceProtocol.AnimatedSpeed(0x300, 1.5f, slot: true)));
    }

    [Fact]
    public void Action_hit_layout()
    {
        // header, u16 sequence, u8 action byte, u8 skill index, u32 target, u16 flags, u8 kind (3 = has an action and
        // hit data), then the hit code and the angle byte; big-endian.
        Assert.Equal("01AF" + "00003000" + "00000000" + "0000" + "0007" + "00" + "00" + "00003001" + "0000" + "03" + "00" + "80",
            Convert.ToHexString(InstanceProtocol.ActionHit(0x3000, 7, 0x3001, angle: 0x80)));
        // Without the hit-data bit only the first part is written.
        Assert.Equal("01AF" + "00003000" + "00000000" + "0000" + "0007" + "00" + "00" + "00003001" + "0000" + "01",
            Convert.ToHexString(InstanceProtocol.ActionHit(0x3000, 7, 0x3001, kind: 0x01)));
        // flags 0x400 puts a u16 (+0x34) before the hit code (reader 0x1419c2100: flags >> 10 & 1), as the monster hit
        // on the player sends it; kind bits 2/3 add a u16 each after the angle.
        Assert.Equal("01AF" + "00003000" + "00000000" + "0000" + "FFFF" + "00" + "00" + "00003001" + "4601" + "0E" + "01C2" + "00" + "40" + "0001" + "0002",
            Convert.ToHexString(InstanceProtocol.ActionHit(0x3000, 0xffff, 0x3001, flags: 0x4601, kind: 0x0e, u34: 450, angle: 0x40,
                u3c: 1, u3e: 2)));
    }

    [Fact]
    public void Action_started_on_an_object_carries_its_id_after_the_flags()
    {
        string hex = Convert.ToHexString(InstanceProtocol.ActionStarted(0x1000, 1, 2, 3, 4, 0x4000, 7, 0x0408, targetObjectId: 0x3000));
        Assert.StartsWith("01AB" + "00001000" + "00000000" + "0000" + "0488" + "00003000" + "01020304" + "4000" + "0007", hex);
        Assert.DoesNotContain("00003000", Convert.ToHexString(InstanceProtocol.ActionStarted(0x1000, 1, 2, 3, 4, 0x4000, 7, 0x0488))[14..]);
    }

    [Fact]
    public void Remove_object_is_a_header_only_message()
    {
        Assert.Equal("02BD" + "00003001" + "00000000" + "0000", Convert.ToHexString(InstanceProtocol.RemoveObject(0x3001)));
    }

    [Fact]
    public void Monster_types_message_and_type_path()
    {
        // u16 count, u16 preload (big-endian), rows as raw little-endian u16, then one level byte each.
        Assert.Equal("0020" + "0002" + "0002" + "8704" + "0100" + "0D" + "01",
            Convert.ToHexString(InstanceEntities.MonsterTypes([(1159, 13), (1, 1)])));
        Assert.Equal("0020" + "0001" + "0000" + "8704" + "0D",
            Convert.ToHexString(InstanceEntities.MonsterTypes([(1159, 13)], preload: 0)));
        Assert.Equal("Metadata/Monsters/Zombies/ZombieBite@13", MonsterObject.TypePath("Metadata/Monsters/Zombies/ZombieBite", 13));
    }

    [Fact]
    public void Monster_blob_writes_known_extras_and_the_animated_object()
    {
        string[] withExtras = [.. MonsterObject.BaseComponents, "Transitionable", "Preload", "DiesAfterTime"];
        byte[] plain = new MonsterObject(1, 2, 100, MonsterObject.BaseComponents).Blob();
        byte[] extras = new MonsterObject(1, 2, 100, withExtras, TransitionState: 4).Blob();
        Assert.Equal(plain.Length + 1, extras.Length);
        Assert.Equal(4, extras[^2]);   // Transitionable: fully transitioned (state = num_states), then tasks
        byte[] withAo = new MonsterObject(1, 2, 100, MonsterObject.BaseComponents, "A.ao").Blob();
        Assert.Equal(plain.Length + 4 + 2 * 4, withAo.Length);
    }

    [Fact]
    public void Monster_rarity_and_name_go_in_object_magic_properties()
    {
        string plain = Convert.ToHexString(new MonsterObject(1, 2, 100, MonsterObject.BaseComponents).Blob());
        string rare = Convert.ToHexString(new MonsterObject(1, 2, 100, MonsterObject.BaseComponents, Rarity: MonsterRarity.Rare, Name: "Ab").Blob());
        // Positioned (16) + Stats (10) after flags/base (2): ObjectMagicProperties starts at byte 28.
        Assert.Equal("0800" + "00" + "00", plain.Substring(56, 8));
        Assert.Equal("8A00" + "00" + "02000000" + "41006200" + "00", rare.Substring(56, 24));
        Assert.Equal(plain.Length + 2 * (4 + 4), rare.Length);
    }

    [Fact]
    public void Monster_mods_and_rare_name_go_in_the_magic_property_lists()
    {
        var monster = new MonsterObject(1, 2, 100, MonsterObject.BaseComponents, Rarity: MonsterRarity.Rare)
        {
            Mods = [new ItemMod(ModSection.Hidden, 0x1234, [390, 1]), new ItemMod(ModSection.Explicit, 0xabcd, [40]),
                new ItemMod(ModSection.Explicit, 0x0102, [-80, 200])],
            NameWords = [0x11223344, 0x55667788],
        };
        string hex = Convert.ToHexString(monster.Blob());
        string plain = Convert.ToHexString(new MonsterObject(1, 2, 100, MonsterObject.BaseComponents).Blob());
        // flags 0x92a: rare 2 | identified 8 | explicit list 0x20 | Words name 0x100 | hidden list 0x800; u8 +0x7a.
        string omp = "2A09" + "00" +
            "01" + "3412" + "8186" + "01" +                     // hidden list: 390 is a 2-byte compact (0x80 | 0x01, 0x86)
            "02" + "44332211" + "88776655" +                    // the name: prefix, suffix keys
            "02" + "CDAB" + "28" + "0201" + "BFB0" + "80C8" +   // explicit: 40 (one byte); -80 and 200 (two bytes, 0x80 prefix)
            "00";                                               // the component's own flags
        Assert.Equal(omp, hex.Substring(56, omp.Length));
        Assert.Equal(plain.Length - 8 + omp.Length, hex.Length);
    }

    [Fact]
    public void A_custom_name_wins_over_name_words()
    {
        var named = new MonsterObject(1, 2, 100, MonsterObject.BaseComponents, Rarity: MonsterRarity.Rare, Name: "Ab") { NameWords = [1] };
        Assert.Equal("8A00" + "00" + "02000000" + "41006200" + "00", Convert.ToHexString(named.Blob()).Substring(56, 24));
    }

    [Fact]
    public void Monster_state_machine_writes_shared_states_and_timers()
    {
        string[] list = [.. MonsterObject.BaseComponents, "StateMachine"];
        Assert.False(MonsterObject.CanSerialize(list));
        Assert.True(MonsterObject.CanSerialize(list, haveStateMachine: true));
        byte[] plain = new MonsterObject(1, 2, 100, MonsterObject.BaseComponents).Blob();
        byte[] b = new MonsterObject(1, 2, 100, list, StateMachine: new([0, 2, 5000], 1)).Blob();
        // counts 03 01; states: compact 0, 2, 5000 (0x80 | 0x13, 0x88) each + u8 flags 0; one timer u32 + u8; then tasks.
        Assert.Equal("0301" + "0000" + "0200" + "938800" + "0000000000" + "00",
            Convert.ToHexString(b.AsSpan(plain.Length - 1)));
    }

    [Fact]
    public void A_set_state_is_sent_with_flag_2_and_updates_carry_every_state()
    {
        // ZombieBoss.ot (Hillock): boss_life_bar, disable_life_bar, global_first_aggro, aggro.
        var states = new StateMachineData([0, 0, 0, 0], 0, ["boss_life_bar", "disable_life_bar", "global_first_aggro", "aggro"]);
        var shown = states.Set("boss_life_bar", 1).Set("aggro", 1).Set("no_such_state", 1);
        Assert.Equal([1, 0, 0, 1], shown.SharedStates);
        Assert.Equal([0, 0, 0, 0], states.SharedStates);
        // 0x2bc, object 0x3000, u32 0, u16 0, blob16 (length 11): component 11, counts 04 00, states value + flags.
        Assert.Equal("02BC" + "00003000" + "00000000" + "0000" + "000B" + "0B" + "0400" + "0102" + "0000" + "0000" + "0102",
            Convert.ToHexString(InstanceEntities.StateMachineUpdate(0x3000, 11, shown)));
    }

    [Fact]
    public void Action_ended_is_the_object_header()
    {
        Assert.Equal("01AC" + "00003000" + "00000000" + "0000", Convert.ToHexString(InstanceProtocol.ActionEnded(0x3000)));
    }

    [Fact]
    public void Transitionable_update_is_the_target_state()
    {
        Assert.Equal("02BC" + "00003000" + "00000000" + "0000" + "0002" + "0C" + "02",
            Convert.ToHexString(InstanceEntities.TransitionableUpdate(0x3000, 12, 2)));
    }

    [Fact]
    public void An_emerge_monster_is_created_buried_and_rises_with_its_basic_action()
    {
        // Gravel Eater (SandSpitterEmerge): the base list + Transitionable without num_states, i.e. 2 states.
        string[] list = [.. MonsterObject.BaseComponents, "Transitionable"];
        Assert.Equal(1, new MonsterObject(1, 2, 100, list, TransitionState: 1).Blob()[^2]);   // buried: emerge paused
        Assert.Equal(2, new MonsterObject(1, 2, 100, list, TransitionState: 2).Blob()[^2]);   // risen: targetable
        // The Emerge basic action (ActionTypes HASH16 16641 = 0x4101 & 0x3fff) in place, not predicted (0xffff), then
        // Transitionable (component 11) to 2.
        Assert.StartsWith("01AB" + "00003000" + "00000000" + "0000" + "0408" + "0A0B0A0B" + "0101" + "FFFF",
            Convert.ToHexString(InstanceProtocol.ActionStarted(0x3000, 10, 11, 10, 11, 0x0101, 0xffff, 0x0408)));
        Assert.EndsWith("0B" + "02", Convert.ToHexString(InstanceEntities.TransitionableUpdate(0x3000, 11, 2)));
    }

    [Fact]
    public void A_scaled_blocker_sends_its_scale_and_starts_blocked()
    {
        // The Twilight Strand's force wall: room scale 2.7 → Positioned flags0 0x20 and three f32.
        byte[] plain = new BlockerObject(1403, 679, 5.2948f).Blob();
        byte[] scaled = new BlockerObject(1403, 679, 5.2948f, 2.7f).Blob();
        Assert.Equal(plain.Length + 12, scaled.Length);
        Assert.Equal(0x20, scaled[2 + 14]);
        Assert.Equal(2.7f, BitConverter.ToSingle(scaled, 2 + 16));
        // Only the uniform scale: the x / y stretches multiply it, so they stay 1.
        Assert.Equal(1f, BitConverter.ToSingle(scaled, 2 + 20));
        Assert.Equal(1f, BitConverter.ToSingle(scaled, 2 + 24));
        // Animated 0, TriggerableBlockage blocked with no list (1 0), Transitionable 1, tasks 0.
        Assert.Equal("00" + "0100" + "01" + "00", Convert.ToHexString(scaled.AsSpan(scaled.Length - 5)));
    }

    [Fact]
    public void A_speaking_boss_writes_its_npc_component_without_dialogue()
    {
        // Captain Fairgraves (SkeletonBossEmerge) and Merveil, the Siren read ... StateMachine, Transitionable, NPC: they were
        // unsupported, so neither could be created.
        string[] list = [.. MonsterObject.BaseComponents, "StateMachine", "Transitionable", "NPC"];
        Assert.True(MonsterObject.CanSerialize(list, haveStateMachine: true));
        byte[] b = new MonsterObject(1, 2, 100, list, StateMachine: new([0, 0, 0], 0), TransitionState: 4).Blob();
        // ... Transitionable 4, NPC 00 ff, tasks 00.
        Assert.Equal("04" + "00FF" + "00", Convert.ToHexString(b.AsSpan(b.Length - 4)));
    }

    [Fact]
    public void A_bandit_lord_writes_its_interaction_action_and_npc_components()
    {
        // Oak, Skullbreaker (BanditLeaderOak): ... Monster, InteractionAction, NPC, Transitionable, MinimapIcon; Kraityn and
        // Alira order them differently. They were unsupported, so the Act 2 bandit lords could never be created.
        string[] list = [.. MonsterObject.BaseComponents, "InteractionAction", "NPC", "Transitionable", "MinimapIcon"];
        Assert.True(MonsterObject.CanSerialize(list));
        byte[] b = new MonsterObject(1, 2, 100, list, TransitionState: 2).Blob();
        // ... InteractionAction 00, NPC 00 ff, Transitionable 2, MinimapIcon 00, tasks 00.
        Assert.Equal("00" + "00FF" + "02" + "00" + "00", Convert.ToHexString(b.AsSpan(b.Length - 6)));
    }

    [Fact]
    public void Solaris_and_lunaris_timer_writes_nothing()
    {
        // Solaris, Eternal Sun / Lunaris, Eternal Moon: ... Monster, StateMachine, Transitionable, Timer.
        string[] list = [.. MonsterObject.BaseComponents, "StateMachine", "Transitionable", "Timer"];
        Assert.True(MonsterObject.CanSerialize(list, haveStateMachine: true));
        byte[] with = new MonsterObject(1, 2, 100, list, StateMachine: new([0], 0), TransitionState: 3).Blob();
        byte[] without = new MonsterObject(1, 2, 100, list[..^1], StateMachine: new([0], 0), TransitionState: 3).Blob();
        Assert.Equal(Convert.ToHexString(without), Convert.ToHexString(with));
        Assert.Equal("03" + "00", Convert.ToHexString(with.AsSpan(with.Length - 2)));
    }

    [Fact]
    public void Monster_blob_refuses_components_it_cannot_write()
    {
        Assert.False(MonsterObject.CanSerialize([.. MonsterObject.BaseComponents, "StateMachine"]));
        Assert.False(MonsterObject.CanSerialize(["Positioned", "Animated"]));
        Assert.False(MonsterObject.CanSerialize([]));
        Assert.Throws<ArgumentException>(() => new MonsterObject(0, 0, 1, [.. MonsterObject.BaseComponents, "UnknownComponent"]).Blob());
    }

    [Fact]
    public void Add_inventory_layout()
    {
        var flask = InstanceInventories.PlayerDefaults[11];
        Assert.Equal((11, 0x0a, 5, 2), (flask.Row, flask.Kind, flask.Width, flask.Height));
        Assert.Equal("00C0" + "00" + "0000000C" + "0A" + "0B" + "05" + "02" + "02" + "00" + "00" + "00",
            Convert.ToHexString(InstanceInventories.AddInventory(12, flask)));
    }

    [Fact]
    public void Passive_slots_create_all_three()
    {
        Assert.Equal("003D" + "0000" + "0000" + "1C" + "0000", Convert.ToHexString(InstanceEntities.PassiveSlots()));
    }

    [Fact]
    public void Atlas_passive_slots_carry_the_preset_nodes_little_endian()
    {
        Assert.Equal("003D" + "0002" + "000A" + "04" + "0002" + "3412" + "7856",
            Convert.ToHexString(InstanceEntities.PassiveSlots(2, 10, 0x04, [0x1234, 0x5678])));
    }

    [Fact]
    public void Atlas_allocate_and_refund_read_the_preset_and_node()
    {
        Assert.Equal(7, InstanceProtocol.KnownClientLength(InstanceEntities.AtlasAllocateId));
        Assert.Equal(((byte)0, (uint)0x1234), InstanceEntities.ReadAtlasAllocate(Convert.FromHexString("003E0000001234")));
        Assert.Equal(8, InstanceProtocol.KnownClientLength(InstanceEntities.AtlasRefundId));
        Assert.Equal(((byte)1, (uint)0x5678, (byte)0), InstanceEntities.ReadAtlasRefund(Convert.FromHexString("003F010000567800")));
    }

    [Fact]
    public void Allocate_passive_reads_the_node()
    {
        // Captured live 2026-10-18 (Witch, level 2): Spell Damage and Mana.
        byte[] m = Convert.FromHexString("00340000DFB000");
        Assert.Equal(7, InstanceProtocol.KnownClientLength(InstanceEntities.AllocatePassiveId));
        Assert.Equal(((ushort)0, (ushort)57264, (byte)0), InstanceEntities.ReadAllocatePassive(m));
    }

    [Fact]
    public void Refund_passive_reads_the_node_and_the_gold_flag()
    {
        // Captured live 2026-10-19: Bestel's Respecialisation, "Apply refunds" with two picked nodes.
        Assert.Equal(8, InstanceProtocol.KnownClientLength(InstanceEntities.RefundPassiveId));
        Assert.Equal(((uint)8135, false, true), InstanceEntities.ReadRefundPassive(Convert.FromHexString("003600001FC70001")));
        Assert.Equal(((uint)11128, false, true), InstanceEntities.ReadRefundPassive(Convert.FromHexString("003600002B780001")));
        // "Refund All" is the id alone.
        Assert.Equal(2, InstanceProtocol.KnownClientLength(InstanceEntities.RefundAllPassivesId));
    }

    [Fact]
    public void Effect_object_blob()
    {
        // flags, base data count, Positioned (x, y, rotation, team, f0, f1), Animated bit0 + u32-counted UTF-16 path, tasks.
        byte[] b = new EffectObject(10, 20, "a.ao").Blob();
        Assert.Equal("0000" + "0A000000" + "14000000" + "00000000" + "0000" + "00" + "00" + "01" + "04000000" + "61002E0061006F00" + "00",
            Convert.ToHexString(b));
    }

    [Fact]
    public void Effect_object_blob_orders_positioned_scale_before_height_and_animated_attachment_before_animation()
    {
        // Retail Positioned (0x141e323f0) reads flags0 0x20 (scale + stretches) before 0x04 (fixed height / native fields).
        // Retail Animated (0x141e5afd0) reads bit 0x04 (bone attachment) before bit 0x08 (animation id, 0, speed),
        // and requires bit 0x04 in the flags byte whenever a parent attachment is present.
        var effect = new EffectObject(10, 20, "a.ao")
        {
            Flags0 = (byte)(EffectObject.FixedRotation | 0x04),
            Scale = 2f,
            AnimationWord = 22,
            AnimationValue = -172f,
            AnimatedFlags = 0x08,
            AnimationId = 6,
            Parent = 0x1000,
            Bone = "<root>",
            AttachKind = 0,
            AttachFlags = 3,
        };
        byte[] blob = effect.Blob();
        string expected =
            "0000" +                                                               // object flags, base data count
            "0A000000" + "14000000" + "00000000" + "0000" + "A4" + "00" +          // Positioned: flags0 = 0x80 | 0x20 | 0x04, flags1 = 0 (type's own blocking)
            "00000040" + "0000803F" + "0000803F" +                                 // flags0 0x20: scale 2.0, stretchX 1.0, stretchY 1.0
            "16000000" + "00002CC3" +                                              // flags0 0x04: word 22, value -172.0
            "0D" + "04000000" + "61002E0061006F00" +                               // Animated: flags = 0x01 | 0x04 | 0x08, WStr32("a.ao")
            "00100000" + "00000000" + "00000000" + "06000000" + "3C726F6F743E" +   // Animated 0x04: parent 0x1000, 0f, 0f, "<root>"
            "0003" + "00000000" + "00000000" + "00000000" +                        // attachKind 0, attachFlags 3, offset (0, 0, 0)
            "06000000" + "00000000" + "0000803F" +                                 // Animated 0x08: AnimationId 6, u32 0, speed 1.0
            "00";                                                                  // tasks
        Assert.Equal(expected, Convert.ToHexString(blob));

        // Explicit 0x09 (bit0 | bit3) with a parent yields the same 0x0D flags and byte layout.
        Assert.Equal(blob, (effect with { AnimatedFlags = 0x09 }).Blob());
        // Explicit 0x09 or 0x0D without a parent omits bit 0x04 and the attachment record.
        byte[] unattached = (effect with { AnimatedFlags = 0x09, Parent = 0 }).Blob();
        Assert.Equal(0x09, unattached[38]);
        Assert.Equal(unattached, (effect with { AnimatedFlags = 0x0D, Parent = 0 }).Blob());
    }

    [Fact]
    public void Quest_object_stats_precede_trailing_zeroes()
    {
        // Retail Stats (0x1421c98b0) reads the compact stat count + (key, value) pairs before trailing u32 0, u32 0, u8 0.
        const string prefix = "0000" + "0A000000" + "14000000" + "00000000" + "0000" + "0000";
        byte[] empty = new QuestObject(10, 20, ["Positioned", "Stats"]).Blob();
        Assert.Equal(prefix + "00" + "00000000" + "00000000" + "00" + "00", Convert.ToHexString(empty));

        byte[] populated = new QuestObject(10, 20, ["Positioned", "Stats"])
        {
            Stats = [(0x142u, 833), (0x117u, 2)],
        }.Blob();
        const string statList = "02" + "8142" + "8341" + "8117" + "02";
        Assert.Equal(prefix + statList + "00000000" + "00000000" + "00" + "00", Convert.ToHexString(populated));
    }

    [Fact]
    public void Buff_messages_layout()
    {
        // header (u32 id, u32, u16), u16 instance, u16 BuffDefinitions row, u32 source, u16 skill, u8 flags, u32 list count.
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0001" + "000C" + "00001000" + "0042" + "00" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 1, 12, 0x1000, 0x42)));
        Assert.Equal("01C2" + "00001000" + "00000000" + "0000" + "0001", Convert.ToHexString(InstanceEntities.RemoveBuff(0x1000, 1)));
    }

    [Fact]
    public void A_recovery_buff_carries_its_stat_values_before_the_list()
    {
        // flask_effect_life (row 5, IsRecovery, one GrantedStats entry): 1400 life per minute, then the empty list.
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0002" + "0005" + "00001000" + "0000" + "00" + "00000578" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 2, 5, 0x1000, values: [1400])));
        // Flags bit1 (u32 +0x68) and bit7 (f32 +0x6c) come right after the flags, before the stat values.
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0002" + "0005" + "00001000" + "0000" + "82" + "00000BB8" + "40400000" + "00000578" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 2, 5, 0x1000, values: [1400], u68: 3000, f6c: 3f)));
        // chilled (row 1, +0xff and IsRecovery): the +0x82 u16 sits between the flag fields and the stat value.
        Assert.Equal("01C1" + "00000101" + "00000000" + "0000" + "0003" + "0001" + "00001000" + "0000" + "00" + "001E" + "0000001E" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x101, 3, 1, 0x1000, values: [30], u82: 30)));
    }

    [Fact]
    public void Stacks_are_flags_bit2_after_the_duration_and_before_the_skill_icon()
    {
        // frenzy_charge (row 27) with 3 charges and 10 s left: flags 0x06, f32 10.0 at +0x68, u16 stacks 3 (live
        // 2026-10-25: the HUD icon showed 3 and 0:09).
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0001" + "001B" + "00001000" + "0000" + "06" + "41200000" + "0003" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 1, 27, 0x1000, u68: BitConverter.SingleToUInt32Bits(10f), stacks: 3)));
        // Stacks without a duration (minimum charges: the icon shows the count and no timer), and with every later field.
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0002" + "001D" + "00001000" + "0000" + "04" + "0001" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 2, 29, 0x1000, stacks: 1)));
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0001" + "0098" + "00001000" + "0103"
            + "9E" + "00000BB8" + "3F800000" + "0002" + "C1BA" + "0103" + "0007" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 1, 152, 0x1000, 0x103,
                u68: 3000, f6c: 1f, visual: 7, activeSkill: (0x103, 0xc1ba), stacks: 2)));
    }

    [Fact]
    public void A_buff_visual_override_is_flags_bit4_after_the_f32()
    {
        // righteous_fire with Divine's art: flags 0x90, f32 +0x6c, then u16 BE BuffVisuals row 401 (righteous_fire_white).
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0001" + "000C" + "00001000" + "0042" + "90" + "3F800000" + "0191" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 1, 12, 0x1000, 0x42, f6c: 1f, visual: 401)));
    }

    [Fact]
    public void Aura_source_visual_fields_precede_timing_icon_and_visual_override()
    {
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0001" + "0098" + "00001000" + "0103"
            + "9B" + "0100000000000000" + "00000BB8" + "3F800000" + "C1BA" + "0103" + "0007" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 1, 152, 0x1000, 0x103,
                u68: 3000, f6c: 1f, visual: 7, activeSkill: (0x103, 0xc1ba), auraSource: true)));
    }

    [Fact]
    public void Aura_buff_links_the_icon_by_action_hash_then_skill_id_before_the_visual_override()
    {
        Assert.Equal("01C1" + "00001000" + "00000000" + "0000" + "0001" + "0098" + "00001000" + "0103"
            + "9A" + "00000BB8" + "3F800000" + "C1BA" + "0103" + "0007" + "00000000",
            Convert.ToHexString(InstanceEntities.AddBuff(0x1000, 1, 152, 0x1000, 0x103,
                u68: 3000, f6c: 1f, visual: 7, activeSkill: (0x103, 0xc1ba))));
    }

    [Fact]
    public void A_pet_does_not_block_walkers()
    {
        // Positioned: x, y, rotation, u16, flags0 0, flags1 0x08, then its 1.
        byte[] blob = new PetObject(10, 20, 0x1000).Blob();
        Assert.Equal("0000" + "0A000000" + "14000000" + "00000000" + "0000" + "00" + "08" + "01", Convert.ToHexString(blob[..19]));
    }

    [Fact]
    public void An_effect_object_with_a_fixed_rotation_sets_positioned_flags0_0x80()
    {
        // object flags, entry count, x, y, f32 rotation, u16, flags0, flags1
        byte[] fixedRing = new EffectObject(10, 20, "Metadata/Effects/Spells/ri_fire/rifire.ao") { Flags0 = EffectObject.FixedRotation }.Blob();
        byte[] plain = new EffectObject(10, 20, "Metadata/Effects/Spells/ri_fire/rifire.ao").Blob();
        Assert.Equal(0x80, fixedRing[16]);
        Assert.Equal(0x00, plain[16]);
        Assert.Equal(0x00, fixedRing[17]);
        Assert.Equal(plain.Length, fixedRing.Length);
    }

    [Fact]
    public void A_scaled_effect_object_sends_positioned_flags0_0x20_and_a_uniform_scale()
    {
        // Righteous Fire's ring scaled to its radius: flags0 0x80 | 0x20, then after flags1 the uniform scale (+0x2b0)
        // and the x / y stretches (+0x2a8, +0x2ac) at 1: the client multiplies them, so three 0.5s drew it at 0.25.
        var ring = new EffectObject(10, 20, "a.ao") { Flags0 = EffectObject.FixedRotation, Scale = 0.5f };
        byte[] scaled = ring.Blob(), plain = (ring with { Scale = 1 }).Blob();
        Assert.Equal(0xa0, scaled[16]);
        Assert.Equal(0x00, scaled[17]);
        Assert.Equal("0000003F" + "0000803F" + "0000803F", Convert.ToHexString(scaled[18..30]));
        Assert.Equal(plain.Length + 12, scaled.Length);
        Assert.Equal(plain[18..], scaled[30..]);
    }

    [Fact]
    public void Character_passives_layout()
    {
        // u16 refund, u16 quest, u16 ascendancy points (big-endian), u8 level, u8 class, u8, u8 flags, vec16 nodes (count
        // big-endian, ids little-endian, sorted: the client diffs it against its own sorted list), then four empty lists.
        Assert.Equal("0033" + "0000" + "0000" + "0000" + "05" + "03" + "00" + "00" + "0002" + "3412" + "6776" + "0000" + "0000" + "0000" + "0000",
            Convert.ToHexString(InstanceEntities.CharacterPassives(5, 3, [0x7667, 0x1234])));
    }

    [Fact]
    public void Use_item_reads_the_inventory_and_item_big_endian()
    {
        Assert.Equal(10, InstanceProtocol.KnownClientLength(InstanceItems.UseItemId));
        var first = InstanceItems.ReadUseItem(Convert.FromHexString("00580000000100000041"));
        Assert.Equal(1u, first.InventoryId);
        Assert.Equal(0x41u, first.ItemId);
        var second = InstanceItems.ReadUseItem(Convert.FromHexString("00580000000100000042"));
        Assert.Equal(1u, second.InventoryId);
        Assert.Equal(0x42u, second.ItemId);
    }

    [Fact]
    public void Use_item_click_reads_the_inventory_and_item_big_endian()
    {
        Assert.Equal(11, InstanceProtocol.KnownClientLength(InstanceItems.UseItemClickId));
        var fromStash = InstanceItems.ReadUseItemClick(Convert.FromHexString("0057000008074000006100"));
        Assert.Equal(0x807u, fromStash.InventoryId);
        Assert.Equal(0x40000061u, fromStash.ItemId);
        var fromInventory = InstanceItems.ReadUseItemClick(Convert.FromHexString("0057000000014000006100"));
        Assert.Equal(1u, fromInventory.InventoryId);
        Assert.Equal(0x40000061u, fromInventory.ItemId);
    }

    [Fact]
    public void Character_passives_carry_refund_quest_and_ascendancy_points()
    {
        // Refund points come first, then extra_skill_points and ascendancy points.
        Assert.Equal("0033" + "0002" + "0001" + "0003" + "05" + "03" + "00" + "00" + "0002" + "3412" + "6776" + "0000" + "0000" + "0000" + "0000",
            Convert.ToHexString(InstanceEntities.CharacterPassives(5, 3, [0x7667, 0x1234],
                questPoints: 1, refundPoints: 2, ascendancyPoints: 3)));
    }

    [Fact]
    public void Character_passives_carry_the_cluster_jewel_nodes_in_their_own_list()
    {
        // The second u16 list holds the cluster jewel expansion ids (the client's own small ids, sent with the
        // expansion flag), apart from the PassiveSkillGraphIds.
        Assert.Equal("0033" + "0000" + "0000" + "0000" + "05" + "03" + "00" + "00" + "0001" + "3412"
                + "0000" + "0002" + "CA00" + "CE00" + "0000" + "0000",
            Convert.ToHexString(InstanceEntities.CharacterPassives(5, 3, [0x1234], clusterNodes: [202, 206])));
        // The list before them holds the nodes drawn allocated without a path (a Forbidden pair's notable), sorted.
        Assert.Equal("0033" + "0000" + "0000" + "0000" + "05" + "03" + "00" + "00" + "0001" + "3412"
                + "0002" + "9A03" + "444E" + "0001" + "CA00" + "0000" + "0000",
            Convert.ToHexString(InstanceEntities.CharacterPassives(5, 3, [0x1234], clusterNodes: [202],
                grantedNodes: [0x4E44, 922])));
    }

    [Fact]
    public void Character_passives_carry_tattoos_in_the_fifth_list()
    {
        // The fifth u32 list is node | PassiveSkillOverrides.dat HASH16 << 16 (RawU32 is little-endian): node
        // 0x5335, Firewalker override Ngamahu1 HASH16 0x5C2A.
        Assert.Equal("0033" + "0000" + "0000" + "0000" + "05" + "03" + "00" + "00" + "0001" + "3412"
                + "0000" + "0000" + "0000" + "0001" + "35532A5C",
            Convert.ToHexString(InstanceEntities.CharacterPassives(5, 3, [0x1234],
                tattoos: new Dictionary<ushort, ushort> { [0x5335] = 0x5C2A })));
    }

    [Fact]
    public void Area_transition_blob_layout_and_type()
    {
        // Traced live 2026-10-16: the client consumed all 41 bytes (Positioned 16, Animated 1, AreaTransition 5, Stats 10,
        // ObjectMagicProperties 4, MinimapIcon 1, InteractionAction 1, + flags, base data, tasks).
        byte[] b = new AreaTransitionObject(GridX: 384, GridY: 217, DestinationHash16: 0x7ad2) { InTown = true }.Blob();
        Assert.Equal(41, b.Length);
        Assert.Equal(
            "00" + "00" +                                                    // flags, base data
            "80010000" + "D9000000" + "00000000" + "0000" + "0000" +         // Positioned (384, 217)
            "00" +                                                           // Animated
            "00" + "02" + "D27A" + "00" +                                    // AreaTransition: state 0, variant 2 = HASH16 0x7ad2, compact int (town)
            "00" + "00000000" + "00000000" + "00" +                          // Stats
            "0000" + "00" + "00" +                                           // ObjectMagicProperties
            "00" + "00" +                                                    // MinimapIcon, InteractionAction
            "00",                                                            // tasks
            Convert.ToHexString(b));
        Assert.Equal(InstanceEntities.ObjectTypeHash("Metadata/MiscellaneousObjects/AreaTransition"),
            InstanceEntities.ObjectTypeHash(AreaTransitionObject.MetadataPath));
    }

    [Fact]
    public void Area_transition_with_a_tile_object_model_rotation_and_height()
    {
        // Live 2026-10-17: the Coast exit with the tile's arch (.tmd record beachencampment_v01_01_area_transition2):
        // Positioned rotation float, flags0 bit2 = fixed height (i32 -z/7.8125 marker, float z), Animated bit0 + .ao path.
        const string model = "Metadata/Terrain/Beach/Town_v2/beachencampment_v01_01_area_transition2.ao";
        byte[] b = new AreaTransitionObject(GridX: 388, GridY: 230, DestinationHash16: 0x7ad2, Model: model,
            Rotation: MathF.PI / 2, Height: -351.04f) { InTown = true }.Blob();
        string hex = Convert.ToHexString(b);
        Assert.StartsWith(
            "00" + "00" +
            "84010000" + "E6000000" + "DB0FC93F" + "0000" + "04" + "00" +   // Positioned (388, 230), 90°, flags0 0x04
            "2D000000" + "1F85AFC3" +                                        // marker +45 (-z/7.8125), z -351.04
            "01" + "49000000" + Convert.ToHexString(System.Text.Encoding.Unicode.GetBytes(model)) +
            "00" + "02" + "D27A" + "00", hex);                               // AreaTransition as before
        Assert.Equal(41 + 8 + 4 + model.Length * 2, b.Length);
    }

    [Fact]
    public void Outside_a_town_the_area_transition_has_no_compact_int()
    {
        // 0x141e5fdc0 reads the int only when the current area is a town (WorldAreas +0x14): The Coast's exit to The Mud
        // Flats is the town exit's 41 bytes less that one.
        var town = new AreaTransitionObject(GridX: 384, GridY: 217, DestinationHash16: 0x7ad2) { InTown = true }.Blob();
        byte[] b = new AreaTransitionObject(GridX: 384, GridY: 217, DestinationHash16: 0x7ad2).Blob();
        Assert.Equal(40, b.Length);
        Assert.Equal(Convert.ToHexString(town).Remove(2 * 23, 2), Convert.ToHexString(b));
    }

    [Fact]
    public void A_gate_within_the_area_is_a_teleport_with_its_label()
    {
        // The Upper Prison's stairs, "teleport1-BrutusAreaName": type 1 (Teleport), variant 1 = ClientStrings HASH32
        // 0x169BA21A ("The Warden's Quarters"), no compact int (read for type 0 only), even in a town.
        byte[] b = new AreaTransitionObject(GridX: 384, GridY: 217, DestinationHash16: 0x40ce) { Kind = 1, Label = 0x169BA21A, InTown = true }.Blob();
        Assert.Equal("01" + "01" + "1AA29B16" + "00", Convert.ToHexString(b, 19, 7));
        Assert.Equal(42, b.Length);
        // "%areaname%": the area's own name, variant 2.
        b = new AreaTransitionObject(GridX: 384, GridY: 217, DestinationHash16: 0x40ce) { Kind = 1 }.Blob();
        Assert.Equal("01" + "02" + "CE40" + "00", Convert.ToHexString(b, 19, 5));
    }

    [Fact]
    public void Area_transition_blob_fits_only_types_with_its_exact_components()
    {
        // AreaTransition / AreaTransitionMapMarker (ot_components.py); WaterCaveAreaTransition adds Transitionable, which
        // the client does not read for it (live 2026-10-18), so the Gateway creates it as a plain AreaTransition.
        string[] plain = ["Positioned", "BaseEvents", "Animated", "AreaTransition", "Stats", "ObjectMagicProperties", "MinimapIcon", "InteractionAction"];
        Assert.True(AreaTransitionObject.CanSerialize(plain));
        Assert.False(AreaTransitionObject.CanSerialize([.. plain, "Transitionable"]));
        Assert.False(AreaTransitionObject.CanSerialize(plain.Take(7)));
        var marker = new AreaTransitionObject(114, 307, 0xf00a, Type: "Metadata/MiscellaneousObjects/AreaTransitionMapMarker");
        Assert.Equal(new AreaTransitionObject(114, 307, 0xf00a).Blob(), marker.Blob());
    }

    [Fact]
    public void Blight_hud_packets_match_client_readers()
    {
        // S->C 0x0266 (0x140e27980): u16 opcode + u8 pumpHp
        Assert.Equal("026614", Convert.ToHexString(InstanceBlight.PumpDurability(20)));
        // S->C 0x0267 (0x1421bbaf0): u16 opcode + u8 state (not u32)
        Assert.Equal("026702", Convert.ToHexString(InstanceBlight.EncounterState(InstanceBlight.StateVictory)));
        // S->C 0x0268 (0x1421bc0c0 -> 0x1421bbdb0): u16 opcode + u8 count + 10-byte lane entries
        var lane = new InstanceBlight.BlightLaneHud(7, InstanceBlight.LanePortalActive, 2, true, true, 3, InstanceBlight.NoRow);
        Assert.Equal("026801000000070202010103FF", Convert.ToHexString(InstanceBlight.LaneUpdates([lane])));
        // S->C 0x0269 (0x1421bc340): lanes, u32 hp, u32 maxHp, 4x i32 rect, u32 resources, u8 state, f32 BE ffTimer
        byte[] snap = InstanceBlight.HudSnapshot([lane], 15, 20, 10, 20, 30, 40, 500, InstanceBlight.StateActive, 12.5f);
        Assert.Equal(2 + 1 + 10 + 4 * 7 + 1 + 4, snap.Length);
        Assert.Equal("026901000000070202010103FF" + "0000000F" + "00000014" + "0000000A" + "00000014" + "0000001E" + "00000028" + "000001F4" + "01" + "41480000",
            Convert.ToHexString(snap));
    }

    [Fact]
    public void Player_skills_remove_is_a_0x20_update_with_only_ids()
    {
        byte[] m = InstanceEntities.PlayerSkillsChange(0x1000, [], [0x0103, 0x0104]);
        // index 9 = Actor, flags 0x20, no records, two ids (u16 LE), no 0x188 entries, no triples
        string body = "09" + "2000" + "00" + "02" + "0301" + "0401" + "00" + "00";
        Assert.Equal("02BC" + "00001000" + "00000000" + "0000" + (body.Length / 2).ToString("X4") + body, Convert.ToHexString(m));
    }

    [Fact]
    public void Player_skills_change_carries_records_like_the_list_then_the_removed_ids()
    {
        byte[] m = InstanceEntities.PlayerSkillsChange(0x1000, [new GrantedSkill(0x0102, 4474, 4430)], [0x0104]);
        // flags 0x20, one record (the 0x40 list's record layout), one id to remove, then the two empty lists
        string body = "09" + "2000" + "01" + "01" + "0201" + "00" + "7A110000" + "00" + "4E110000" + "00" + "00" +
            "00000000" + "00000000" + "00000000" + "00" + "00" + "0401" + "00" + "00";
        Assert.Equal("02BC" + "00001000" + "00000000" + "0000" + (body.Length / 2).ToString("X4") + body, Convert.ToHexString(m));
    }

    [Fact]
    public void Actor_take_hit_uses_animation_type_and_native_recovery_duration()
    {
        Assert.Equal("01D1000010000000000000003F0000000500",
            Convert.ToHexString(InstanceProtocol.ActorAnimation(0x1000, .5f, 5)));
        Assert.Equal(1, InstanceProtocol.ActorAnimation(0x1000, .5f, 5, checkInterruption: true)[^1]);
    }

    [Fact]
    public void A_skill_records_cooldown_is_its_third_u32()
    {
        // Haste: 1200 ms → skill +0xc8, which the client's cooldown reads.
        byte[] m = InstanceEntities.PlayerSkillsChange(0x1000, [new GrantedSkill(0x0105, 16886, 16733, CooldownMs: 1200)], []);
        Assert.Contains("00" + "00" + "00000000" + "00000000" + "B0040000" + "00" + "00", Convert.ToHexString(m));
    }

    [Fact]
    public void Monster_blob_with_a_skill_and_stats()
    {
        // Live 2026-10-17: Hungry Corpse with Melee (GEPL 4394) in its Actor and its attack stats: 175 bytes, 0 left.
        (uint, int)[] stats = [(0x142, 2400)];
        byte[] b = new MonsterObject(0x73, 0x45, Life: 15, MonsterObject.BaseComponents,
            Skills: [new GrantedSkill(0x0102, 4394, 4320, [.. stats, (0x4f32, 1)])], Stats: stats).Blob();
        string hex = Convert.ToHexString(b);
        Assert.Contains("0000" + "01" + "8142" + "8960" + "00000000" + "00000000" + "00", hex);   // Stats after Positioned
        Assert.EndsWith("4000" + "01" + "0201" + "00" + "2A110000" + "00" + "E0100000" + "00" + "00" +
            "00000000" + "00000000" + "00000000" + "00" + "02" + "8142" + "8960" + "C04F32" + "01" + "00" + "00000000" + "00", hex);
    }

    [Fact]
    public void Dead_player_and_monster_blobs_emit_two_dead_pose_bytes_after_stance()
    {
        byte[] alivePlayer = new PlayerObject("Exile", 3, 10, 20, Life: 50, Mana: 40).Blob();
        byte[] deadPlayer = new PlayerObject("Exile", 3, 10, 20, Life: 0, Mana: 40).Blob();
        Assert.Equal(alivePlayer.Length + 2, deadPlayer.Length);
        // Trailing bytes of Actor (no skills) + tasks: u32 + u32 + u8 + u8 + u8 = 11 bytes after dead pose.
        Assert.Equal(PlayerObject.DeadPoseAnimation, deadPlayer[^13]);
        Assert.Equal(0, deadPlayer[^12]);
        Assert.Equal(alivePlayer[^11..], deadPlayer[^11..]);

        byte[] aliveMonster = new MonsterObject(10, 20, Life: 15, MonsterObject.BaseComponents) { ActorStance = 2 }.Blob();
        byte[] deadMonster = new MonsterObject(10, 20, Life: 0, MonsterObject.BaseComponents) { ActorStance = 2, DeadPoseClip = 1 }.Blob();
        Assert.Equal(aliveMonster.Length + 2, deadMonster.Length);
        Assert.Equal(2, deadMonster[^14]);
        Assert.Equal(PlayerObject.DeadPoseAnimation, deadMonster[^13]);
        Assert.Equal(1, deadMonster[^12]);
        Assert.Equal(aliveMonster[^11..], deadMonster[^11..]);
    }

    [Fact]
    public void Component_updates_encode_shrine_ground_effect_and_beam_layouts()
    {
        // Shrine 0x2bc (component 7): key (row | 0x80), state 0, extra 0, u32 LE taker id.
        byte[] shrine = InstanceEntities.ShrineUpdate(0x2000, 11, 0x1000, claimed: true);
        Assert.Equal("02BC" + "00002000" + "00000000" + "0000" + "0008" + "07" + "8B" + "00" + "00" + "00100000",
            Convert.ToHexString(shrine));

        // GroundEffect 0x2bc (component 2): u8 state, f32 LE remaining seconds.
        byte[] ground = InstanceEntities.GroundEffectUpdate(0x3000, 1, 2.5f);
        Assert.Equal("02BC" + "00003000" + "00000000" + "0000" + "0006" + "02" + "01" + "00002040",
            Convert.ToHexString(ground));

        // Beam 0x2bc (component 4): matches the Beam section of BeamEffectObject.Blob().
        var beamObj = new BeamEffectObject(1421, 612, 0x452, 14099.1f, 5936.7f, 0x4B9);
        byte[] beam = InstanceEntities.BeamUpdate(0x4000, beamObj);
        byte[] beamBody = beamObj.Blob()[19..^1];
        Assert.Equal("02BC" + "00004000" + "00000000" + "0000" + (1 + beamBody.Length).ToString("X4") + "04" + Convert.ToHexString(beamBody),
            Convert.ToHexString(beam));
    }

    [Fact]
    public void Action_update_0x2c8_encodes_action_header_and_flame_dash_tail()
    {
        byte[] tail = new BlobWriter().I32(10).I32(20).I32(30).I32(40).F32(4.0f).ToArray();
        byte[] packet = InstanceProtocol.ActionUpdate(0x1000, 0x5CCD, 0x0104, 0x0007, tail);
        Assert.Equal(
            "02C8" + "00001000" + "00000000" + "0000" + "5CCD" + "0104" + "0007" + "00" + "0014"
            + "0A000000" + "14000000" + "1E000000" + "28000000" + "00008040",
            Convert.ToHexString(packet));
    }

    [Fact]
    public void Combat_and_action_delta_encoders_match_3293c_wire_layouts()
    {
        Assert.Equal("00C6010203040000002D", Convert.ToHexString(InstanceItems.FlaskCharges(0x01020304, 45)));
        Assert.Equal("0174000000010000004201", Convert.ToHexString(InstanceItems.ItemUseResult(1, 0x42, 1)));
        Assert.Equal("00BB03", Convert.ToHexString(InstanceProtocol.FreezeActions(frozen: true, notify: true)));
        Assert.Equal("00BC00", Convert.ToHexString(InstanceProtocol.ActionLockout(active: false)));
        Assert.Equal("00BC0105", Convert.ToHexString(InstanceProtocol.ActionLockout(active: true, durationSeconds: 5)));
        Assert.Equal("01C91122334401230007", Convert.ToHexString(InstanceProtocol.PlaySoundEffect(0x11223344, 0x0123, 7)));

        // 0x01ca MiscObjectSpawn: entity-attached + offset vs world coords + delay + rotation.
        Assert.Equal("01CA0455AA0000004D000AFFFB",
            Convert.ToHexString(InstanceEntities.MiscObjectSpawn(0x55AA, entityId: 77, offset: (10, -5))));
        Assert.Equal("01CA63123400000064000000C8000001F43FC00000",
            Convert.ToHexString(InstanceEntities.MiscObjectSpawn(0x1234, miscAnimated: true, coords: (100, 200), delayMs: 500, rotation: 1.5f)));

        // 0x02d9 EntityVariantDelta: all 3 tagged LE variant arms plus position-only and bare entries.
        byte[] delta = InstanceEntities.EntityVariantDelta(1, [
            new(0x1000, 2, (10, 20), EntityVariantValue.Tag0(0x1234)),
            new(0x2000, 0, Variant: EntityVariantValue.Tag1(0x11223344)),
            new(0x3000, 0, Variant: EntityVariantValue.Tag2(0x5678)),
        ]);
        Assert.Equal(
            "02D9" + "01" + "03"
            + "00001000" + "8002" + "0000000A" + "00000014" + "00" + "3412"
            + "00002000" + "8000" + "01" + "44332211"
            + "00003000" + "8000" + "02" + "7856",
            Convert.ToHexString(delta));
    }

    [Fact]
    public void PlayerSkillsChangeBatches_and_FitSkillList_split_oversized_skill_lists_under_u16_limit()
    {
        var heavyStats = Enumerable.Range(1, 1000).Select(i => ((uint)(1000 + i), i * 3)).ToArray();
        var skills = Enumerable.Range(0, 24)
            .Select(i => new GrantedSkill((ushort)(0x0102 + i), 4394, 4320, heavyStats))
            .ToArray();

        // Single PlayerSkillsChange overflows the 65,535-byte u16 ComponentUpdate Blob header.
        Assert.Throws<OverflowException>(() => InstanceEntities.PlayerSkillsChange(0x1000, skills, [0x0103]));

        byte[][] batches = InstanceEntities.PlayerSkillsChangeBatches(0x1000, skills, [0x0103],
            soulSeeds: [new(12, 50)], soulUpdates: [new(12, 10, 50)], canDetonateMines: true);
        Assert.True(batches.Length >= 2);
        int totalSkillsEncoded = 0;
        for (int b = 0; b < batches.Length; b++)
        {
            byte[] pkt = batches[b];
            Assert.Equal(0x02, pkt[0]);
            Assert.Equal(0xbc, pkt[1]);
            int blobLen = (pkt[12] << 8) | pkt[13];
            Assert.Equal(pkt.Length - 14, blobLen);
            Assert.InRange(blobLen, 1, InstanceEntities.MaxSkillBlobBytes);
            Assert.Equal(PlayerObject.ActorComponentIndex, pkt[14]);
            Assert.Equal(0xa0, pkt[15]);
            totalSkillsEncoded += pkt[17];
            Assert.Equal(b == batches.Length - 1 ? 1 : 0, pkt[18]);
        }
        Assert.Equal(skills.Length, totalSkillsEncoded);

        // PlayerObject.Blob() with 24 heavy skills exceeds 65,535 bytes; FitSkillList splits cleanly.
        var fullPlayer = new PlayerObject("Exile", ClassIndex: 1, GridX: 10, GridY: 10, Life: 100, Mana: 50,
            AnimatedObject: "Metadata/Characters/Int/Int", Skills: skills, Stats: [(1, 10)]);
        Assert.Throws<OverflowException>(() => InstanceEntities.CreateObject(0x1000, 0x1234, fullPlayer.Blob()));

        var (fitted, overflow) = fullPlayer.FitSkillList(out byte[] fittedBlob);
        Assert.NotEmpty(fitted.Skills!);
        Assert.NotEmpty(overflow);
        Assert.Equal(skills.Length, fitted.Skills!.Count + overflow.Count);
        Assert.Equal(skills.Select(s => s.Id), fitted.Skills.Concat(overflow).Select(s => s.Id));
        Assert.Equal(fitted.Blob(), fittedBlob);
        byte[] createPkt = InstanceEntities.CreateObject(0x1000, 0x1234, fittedBlob);
        int createBlobLen = (createPkt[16] << 8) | createPkt[17];
        Assert.Equal(createPkt.Length - 18, createBlobLen);
        Assert.InRange(createBlobLen, 1, InstanceEntities.MaxSkillBlobBytes);

        // More than 255 light skills (fitting in < 56 KB) still split at 255 so u8 count never wraps;
        // and tight maxBlobBytes with empty Souls never exceeds maxBlobBytes by the 6-byte skill-list header.
        var lightSkills = Enumerable.Range(0, 260)
            .Select(i => new GrantedSkill((ushort)(0x0102 + i), 4394, 4320, []))
            .ToArray();
        var manyLightPlayer = fullPlayer with { Skills = lightSkills, Souls = null };
        var (lightFitted, lightOverflow) = manyLightPlayer.FitSkillList(out byte[] lightBlob);
        Assert.Equal(255, lightFitted.Skills!.Count);
        Assert.Equal(5, lightOverflow.Count);
        Assert.Equal(lightFitted.Blob(), lightBlob);

        int tightLimit = (manyLightPlayer with { Skills = [.. lightSkills.Take(5)] }).Blob().Length;
        var (tightFitted, tightOverflow) = manyLightPlayer.FitSkillList(out byte[] tightBlob, maxBlobBytes: tightLimit);
        Assert.Equal(5, tightFitted.Skills!.Count);
        Assert.Equal(255, tightOverflow.Count);
        Assert.Equal(tightLimit, tightBlob.Length);

        // > 255 removed skill IDs split into <= 255-entry trailing batches; last skill + oversized tail splits cleanly.
        ushort[] manyRemoved = Enumerable.Range(0, 260).Select(i => (ushort)(0x0200 + i)).ToArray();
        byte[][] removedBatches = InstanceEntities.PlayerSkillsChangeBatches(0x1000, [lightSkills[0]], manyRemoved,
            soulSeeds: [new(12, 50)], soulUpdates: [new(12, 10, 50)]);
        Assert.True(removedBatches.Length >= 3);
        Assert.Equal(1, removedBatches.Sum(p => p[17]));
        Assert.Equal(260, removedBatches.Sum(p => p[18]));
        Assert.All(removedBatches, p => Assert.InRange((p[12] << 8) | p[13], 1, InstanceEntities.MaxSkillBlobBytes));

        int oneHeavyLen = InstanceEntities.PlayerSkillsChange(0x1000, [skills[0]], []).Length - 14;
        byte[][] tailSplit = InstanceEntities.PlayerSkillsChangeBatches(0x1000, [skills[0]], [0x0103, 0x0104],
            soulSeeds: [new(12, 50)], soulUpdates: [new(12, 10, 50)], maxBlobBytes: oneHeavyLen + 2);
        Assert.Equal(2, tailSplit.Length);
        Assert.Equal(1, tailSplit[0][17]);
        Assert.Equal(0, tailSplit[0][18]);
        Assert.Equal(0, tailSplit[1][17]);
        Assert.Equal(2, tailSplit[1][18]);
        Assert.All(tailSplit, p => Assert.InRange((p[12] << 8) | p[13], 1, oneHeavyLen + 2));
    }
}
