using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>
/// The spell daemons of a box's mods (Mods.MonsterMetadata), cast once when the box opens. Each daemon is created at the
/// box and sends its skill's action, so the client plays the skill (as the shrine daemons do); the server applies what the
/// skill's stats give, at the skill's level for the area level:
/// <list type="bullet">
/// <item>ChestIceNova, ChestExplode (Unstable): one area hit around the box after the cast; Ice Nova leaves no ground.</item>
/// <item>ChestFirestorm, ChestLightningStorm: an impact every <c>fire_storm_fireball_delay_ms</c> for the skill's duration,
/// on the cells the client draws its strikes on (<see cref="ClientStorm"/>), then burning or shocking ground at each
/// for its ground duration.</item>
/// <item>ChestCausticCloud: a hit, then caustic ground (<c>base_chaos_damage_to_deal_per_minute</c>) for its duration.</item>
/// <item>ChestVaalCausticArrow: a nova of arrows (1 + <c>number_of_additional_projectiles</c>, one aimed at the player casting it)
/// as the daemon's projectiles: they pierce and leave caustic ground, one hit per cast on each target, physical 60% converted to chaos.</item>
/// <item>ChestVaalSpark: the skill's sparks from the box toward the player casting it as the daemon's projectiles: they
/// wander for the skill's duration and hit with its lightning damage.</item>
/// <item>ChestFreeze, ChestIgnite: freezes or ignites (its damage per minute over its duration) the players near the box.</item>
/// <item>StrongboxCorpseExplode: every corpse near the box explodes, each an area hit.</item>
/// <item>ChestReviveAllWithOnslaught: the monsters that died near the box rise again with Onslaught, as its guards.</item>
/// <item>The random-curse daemon: one of its curses on the players near the box for the curse's duration.</item>
/// <item>ChestSummonSandstormDaemon (Deshret's Storm): sandstorms (physical ground) around the box, in its waves.</item>
/// <item>ChestVaalFirestorm (the Exquisite Vaal Vessel's Vaalsmithed Firestorm): the client draws its own storm from the
/// cast, and the server lands a fire hit and a burning ground on each cell of it at its time
/// (<see cref="VaalFirestormFalls"/>).</item>
/// <item>ChestVaalBladeVortex (Exquisite Vaal Vessel, the "Of the Vaal" suffix): a vortex of blades starts on the box, moves
/// toward the nearest living player it can hit (within 55 cells at 23 cells/s: our tuning, as the player's Vaal Blade
/// Vortex uses; the gem data has none) and hits the players in its radius with physical damage every
/// <c>base_blade_vortex_hit_rate_ms</c> for <c>base_skill_effect_duration</c>.</item>
/// <item>ChestVaalFlameblast (Exquisite Vaal Vessel, Vaalsmithed daemon): charges stages 3, 6, 9, 12 and 15 on the
/// box (<c>vaal_flameblast_radius_+_per_stage</c>, <c>charged_blast_spell_damage_+%_final_per_stack</c>), shows the
/// marker for 3 casts before each blast and hits the players in the stage radius with fire damage scaled by the stack.</item>
/// <item>ChestVaalThrownWeapon (Exquisite Vaal Vessel, Vaalsmithed daemon): Vaal Spectral Throw's two mirrored spirals
/// of spectral weapons (<c>base_number_of_projectiles_in_spiral_nova</c> + <c>number_of_additional_projectiles</c> in
/// each) from the box, centred on the player casting it, as the daemon's projectiles: they pierce and return to the box,
/// and one cast hits a target at most once every <c>spectral_throw_forget_hit_list_time_override</c>.</item>
/// <item>ChestVaalVolcanicFissure (Exquisite Vaal Vessel, Vaalsmithed daemon): a fissure runs from the box toward the
/// player casting it, then 5 more legs (<c>vaal_volcanic_fissure_crack_repeat_count</c>), each to the nearest player
/// within its range that the last eruption did not catch, a hit would not pass over and no wall cuts off, else some
/// other way; each leg ends in an eruption that throws molten projectiles (<see cref="VaalFissure"/>).</item>
/// </list>
/// The Vaal-specific trap mods roll on Vaal-empowered chests through the <c>vaal_empowered</c> tag.
/// </summary>
public static partial class MapStrongboxes
{
    /// <summary>A ground effect around a point until an area time: its damage per second to players inside, and the ailment
    /// it inflicts on them (chill, shock or none).</summary>
    public sealed record Zone((int X, int Y) At, int Radius, double Until, DamageType Type, double Dps, string? Ailment, uint Art)
    {
        /// <summary>The area its art stands in, for the module's unload.</summary>
        public GameArea? World { get; init; }
    }

    /// <summary>The radius (cells) of a daemon whose skill gives none: OUR choice, the reach of an Ice Nova (26).</summary>
    const int DefaultRadius = 26;

    // ChestExplode has no base radius stat. SuicideExplosion::execute starts at 15 cells
    // (3.29.3d, 0x141a462cc, also used in MonsterKits), doubled by this skill's +100% final.
    static int DaemonBaseRadius(int effect, int own) =>
        own > 0 ? own : SkillCatalog.ActionTypeId(effect) == "SuicideExplosion" ? 15 : DefaultRadius;

    /// <summary>Base duration of Arctic strongbox freeze (ChestFreeze has no duration stat in client.db; PoE's max base freeze is 3 s).</summary>
    const double ChestFreezeSeconds = 3;

    /// <summary>The most arrows one Vaal Caustic Arrow nova may carry: the bound of BlightTowers.cs's cascade count
    /// (1..64). A chest's own stat cannot exceed it, but an override can (a negative one makes a negative array).</summary>
    const int MaxVaalCausticArrows = 64;

    /// <summary>The most additional weapons one daemon Vaal Spectral Throw adds to its spiral (the skill gives 5; a
    /// stat override must not stretch the cast without end).</summary>
    const int MaxVaalThrownWeaponExtras = 56;

    /// <summary>The most meteors one daemon Vaal Firestorm lays out (MonsterVolleyCount's bound).</summary>
    const int MaxVaalFirestormMeteors = 256;

    /// <summary>The most ticks one daemon Vaal Blade Vortex runs: the tables give 25 (5000 ms every 200 ms), and an
    /// overridden duration or hit rate would otherwise loop without end.</summary>
    const int MaxVaalBladeVortexTicks = 256;

    /// <summary>The most waves and sandstorms per wave of one Deshret's Storm: the tables give 6 waves of 3.</summary>
    const int MaxSandstormWaves = 32, MaxSandstormsPerWave = 16;

    /// <summary>The official art of a strongbox's corpse explosion (MiscAnimated <c>StrongboxExplosion</c>): its one-shot
    /// "animate" clip (1000 ms) carries Audio/…/Chests/Strongbox/NewStrongBoxExplode.ogg.</summary>
    const string StrongboxExplodeAo = "Metadata/Effects/Spells/monsters_effects/strongbox_explode/rig.ao";

    static readonly Dictionary<string, (string Curse, ushort Buff)> CurseSkills = new(StringComparer.Ordinal)
    {
        ["SkeletonTemporalChains"] = ("temporal_chains", 69), ["MonsterEnfeeble"] = ("enfeeble", 76),
        ["SkeletonVulnerability"] = ("vulnerability", 79), ["MonsterElementalWeakness"] = ("elemental_weakness", 70),
        ["MonsterFlammability"] = ("flammability", 71), ["MonsterFrostbite"] = ("frostbite", 72),
        ["MonsterConductivity"] = ("conductivity", 73), ["Silence"] = ("silence", 275),
    };

    /// <summary>The curse stats a cursed player takes (what a curse's own stats do to the one it curses).</summary>
    static readonly HashSet<string> CurseOnPlayerStats = new(StringComparer.Ordinal)
    {
        "base_resist_all_elements_%", "base_fire_damage_resistance_%", "base_cold_damage_resistance_%", "base_lightning_damage_resistance_%",
        "base_chaos_damage_resistance_%", "accuracy_rating_+%", "enfeeble_damage_+%_final", "physical_damage_taken_+%",
        "damage_taken_+%_on_low_life", "temporal_chains_action_speed_+%_final", "buff_time_passed_+%_other_than_temporal_chains",
        "chance_to_be_ignited_%", "chance_to_be_frozen_%", "chance_to_be_shocked_%", "base_additional_physical_damage_reduction_%",
        "degen_effect_+%", "self_elemental_status_duration_-%",
    };

    /// <summary>Strongbox curses now route through <see cref="Game.AddPlayerDebuff"/> so they deduplicate with all
    /// other player curses and respect area time and curse immunity.</summary>
    public static Dictionary<uint, int> CurseStats(Player player, Dictionary<uint, int> stats) => stats;

    /// <summary>A skill's base hit damage from its stats: <c>spell_minimum_base_&lt;type&gt;_damage</c> and the maximum, or the
    /// <c>secondary_</c> ones (an explosion's).</summary>
    static DamagePacket Packet(Dictionary<uint, int> stats, string prefix)
    {
        var result = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            string slug = type.ToString().ToLowerInvariant();
            int Get(string name) => Stats.Key(name) is uint key ? stats.GetValueOrDefault(key) : 0;
            int min = Get($"{prefix}_minimum_base_{slug}_damage"), max = Get($"{prefix}_maximum_base_{slug}_damage");
            if (max > 0) result = result.Add(type, new(min, Math.Max(min, max)));
        }
        return result;
    }

    /// <summary>The daemons that go on for the rest of the party when the opener leaves or dies; the others stop.</summary>
    static bool SharedDaemon(string skill) => skill is "ChestFirestorm" or "ChestLightningStorm" or "StrongboxCorpseExplode"
        or "ChestVaalFirestorm" or "ChestVaalBladeVortex" or "ChestVaalCausticArrow" or "ChestVaalThrownWeapon"
        or "ChestVaalSpark" or "ChestVaalVolcanicFissure";

    /// <summary>The opener's character back on a new connection. It does not take over the casts it left, so a player alone
    /// who disconnects gets nothing more from them; the other members do. This connection was not sent the daemon's
    /// action, so the strikes the client draws from it (a storm strike, a meteor) do not hit it; the ground they leave
    /// does.</summary>
    static bool Returned(Player opener, Player member) => member != opener && !string.IsNullOrEmpty(opener.Character.Name)
        && Saves.SaveNames.Equals(opener.Character.Name, member.Character.Name);

    /// <summary>Starts the box's spell daemons (they run on their own; the box does not wait for them).</summary>
    /// <param name="leftOpener">The opener who has left, when the player given is a party member standing in: only the
    /// shared daemons are cast.</param>
    static void CastDaemons(Player player, Area area, StrongboxCatalog.Definition type, Box box, Random random,
        bool? warningOnly = null, Player? leftOpener = null)
    {
        foreach (var (mod, daemon, skills, warning) in Daemons(player, type, box))
        {
            if (warningOnly is bool want && warning != want) continue;
            var curses = skills.Where(CurseSkills.ContainsKey).ToArray();
            var cast = curses.Length > 0 ? [curses[random.Next(curses.Length)]] : skills;
            foreach (string skill in cast)
                if ((curses.Length > 0 || IsSpell(skill)) && (leftOpener is null || SharedDaemon(skill)))
                    _ = Run(player, area, box, mod, daemon, skill, random.Next(), leftOpener);
        }
    }

    // Reward chests can trigger a single trap without becoming a strongbox. Exclude skills
    // that need a tracked strongbox's guard list.
    public static async ValueTask<bool> TriggerChestTrap(Player player, uint id, (int X, int Y) at, string modId)
    {
        if (ItemsFor(player).Mods.ById(modId) is not { } mod
            || GameServer.Core.ClientTables.TableOrEmpty("Mods").Row(mod.Row)?.TextOrNull("MonsterMetadata") is not { Length: > 0 } path
            || Monsters.Find(path) is not { Supported: true } daemon) return false;
        var effects = GameServer.Core.ClientTables.TableOrEmpty("GrantedEffects");
        var skills = GameServer.Core.ClientTables.TableOrEmpty("MonsterVarieties").Row(daemon.Row)?.Ints("GrantedEffectsKeys") ?? [];
        var choices = skills.Select(row => effects.Row(row)?.TextOrNull("Id")).OfType<string>()
            .Where(skill => CurseSkills.ContainsKey(skill) || skill is "ChestIceNova" or "ChestExplode"
                or "ChestFreeze" or "ChestIgnite" or "ChestFirestorm" or "ChestLightningStorm" or "ChestCausticCloud")
            .ToArray();
        if (choices.Length == 0) return false;
        var instance = player.Instance;
        var area = Areas.GetOrCreateValue(instance);
        // TickZones runs even without strongboxes. Keep any existing saved boxes across module reload.
        await area.Gate.WaitAsync();
        try
        {
            if (player.Instance != instance) return false;
            if (area.Boxes == null)
                area.Boxes = instance.ContentState.TryGetValue(SaveKey, out var saved) ? LoadSavedLocked(player, area, saved) : [];
        }
        finally { area.Gate.Release(); }
        var random = AreaRng(player);
        _ = Run(player, area, new Box(id, -1, at.X, at.Y, modId), modId, path, choices[random.Next(choices.Length)], random.Next());
        return true;
    }

    static bool IsSpell(string skill) => skill is "ChestIceNova" or "ChestExplode" or "ChestFirestorm" or "ChestLightningStorm"
        or "ChestCausticCloud" or "ChestFreeze" or "ChestIgnite" or "StrongboxCorpseExplode" or "ChestReviveAllWithOnslaught"
        or "ChestSummonSandstormDaemon" or "ChestVaalFirestorm" or "ChestVaalCausticArrow" or "ChestVaalBladeVortex"
        or "ChestVaalFlameblast" or "ChestVaalThrownWeapon" or "ChestVaalSpark" or "ChestVaalVolcanicFissure";

    const string ElderNovaDaemon = "Metadata/Monsters/Daemon/DaemonElderUnstableDoomCirclesSmall";
    const int ElderNovaFullRadius = 22;
    const string ElderNovaSkill = "ElderExpandingNovaUnstableDaemonSmall";

    /// <summary>The one-shot nova of "of Decaying" (UseSkillOnceDaemon, as the box daemons): daemon 6390 shows skill 9069 at
    /// the death spot, and after its 1 s cast hits the players in its radius with physical damage, then goes. Client rows:
    /// GrantedEffects 9069, StatSet 9054 (constants active_skill_area_of_effect_radius_+%_final -50, effectiveness 5.1 /
    /// 0.052 per level, level 1 needs 82). No base radius stat exists, so the radius is the full Elder nova's 22 cells (ElderFight) halved
    /// (estimated).</summary>
    internal static async Task CastElderNova(Player player, (int X, int Y) at)
    {
        // Started from a player's tick, under that player's output guard and actor, which end when the player leaves.
        // The nova is the area's: it runs without them, as Run does.
        Program.ProjectileOutputGuard.Value = null;
        AreaUpdateContext.Value = null;
        Program.ActingPlayer.Value = null;
        var instance = player.Instance;
        var area = player.Area;
        var frames = player.Frames;
        uint shown = 0;
        SpawnedMonster? daemon = null;
        Player? Runner()
        {
            if (!CurrentGameWork) return null;
            bool Here(Player m) => CanCarry(m) && ReferenceEquals(m.Instance, instance) && ReferenceEquals(m.Area, area);
            if (Here(player)) return player;
            return frames.Players().FirstOrDefault(m => Here(m) && m.Connection.PlayerSent && !Returned(player, m));
        }
        bool Current() => shown != 0 && daemon is not null && ReferenceEquals(area.Monsters.GetValueOrDefault(shown), daemon);
        var stopping = CombatLifetime?.Stopping ?? default;
        try
        {
            var catalog = SkillsFor(player);
            int row = catalog.EffectRow(ElderNovaSkill);
            if (row < 0) return;
            int areaLevel = AreaLevel(player);
            var native = GolemData.Skill(catalog, row, areaLevel);
            var packet = Packet(native.Stats, "spell");
            if (packet.IsZero) packet = Packet(native.Stats, "secondary");
            packet = packet.Scale(native.Multiplier);
            int Get(string name) => Stats.Key(name) is uint key ? native.Stats.GetValueOrDefault(key) : 0;
            // The full Elder nova (GE 9066) is estimated at 22 cells (ElderFight.cs); this skill's -50% final radius gives 11.
            int radius = (int)Math.Round(ElderNovaFullRadius * Math.Max(0, 1 + Get("active_skill_area_of_effect_radius_+%_final") / 100.0));
            double cast = Math.Max(0.1, catalog.CastMs(row) / 1000.0);
            // The area's daemon: as the player's minion it left with them, and the nova with it.
            shown = await Show(player, ElderNovaDaemon, row, at, shared: true, current: Runner);
            if (shown == 0) return;
            daemon = area.Monsters.GetValueOrDefault(shown);
            if (daemon is null) return;
            // On the carrier's clock: an opener who left would wait on another instance's.
            if (Runner() is not { } caster) return;
            await AreaDelay(caster, cast, stopping);
            if (Runner() is not { } runner || !Current()) return;
            await EndAction(runner, shown);
            if (Runner() is not { } striker) return;
            int hit = PlayersNear(striker, at, radius).Count();
            await HitPlayers(striker, at, radius, DamageType.Physical, packet);
            Console.WriteLine($"[map-content] elder nova on death at {at.X},{at.Y}: level {areaLevel}, radius {radius}, players hit {hit}");
            if (Runner() is { } waiter) await AreaDelay(waiter, 1, stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] elder nova failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                // Through the area: the body is the area's, and it goes also when nobody is left to send for.
                if (shown != 0 && daemon is not null) DropDaemon(area, instance, shown, daemon, "elder nova daemon ends");
            }
            catch (Exception ex) { Console.WriteLine($"[map-content] elder nova cleanup failed: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    static async Task Run(Player player, Area area, Box box, string mod, string daemon, string skill, int seed,
        Player? leftOpener = null)
    {
        // Whose character must not take the cast back: the opener's, also while a member stands in for it.
        var opener = leftOpener ?? player;
        // A box opened by a skill (a projectile, a warcry) starts this with that skill's output guard and actor, which end
        // when the opener leaves. The daemon is the area's: it runs without them, as StagedAttack.After's work does.
        Program.ProjectileOutputGuard.Value = null;
        AreaUpdateContext.Value = null;
        Program.ActingPlayer.Value = null;
        bool shared = SharedDaemon(skill);
        var instance = player.Instance;
        var frames = player.Frames;
        // The cast retires its body from the area the cast started in, not the opener's current area.
        var originalArea = player.Area;
        // A standalone reward trap has no tracked strongbox to retire its cast. Keep its
        // area and body for cleanup even if the opener travels or the Game module stops.
        var world = box.Index < 0 ? player.Area : null;
        var stopping = CombatLifetime?.Stopping ?? default;
        uint shown = 0;
        SpawnedMonster? body = null;
        bool InOriginalInstance(Player member) => !member.Closed && !member.LeavingArea
            && ReferenceEquals(member.Instance, instance) && ReferenceEquals(member.Area, originalArea);
        // A dead or departed opener no longer qualifies: a non-shared cast stops, a shared one goes on with the
        // instance's other living members. A corpse explosion does not ask for a living player: it is registered for
        // the box's fight, also when nobody is alive at the end of its cast.
        bool needsLife = skill != "StrongboxCorpseExplode";
        Player? Runner()
        {
            // Nobody acts for an unloaded module: RetireZones() has run, so a late step would leave its ground behind.
            if (stopping.IsCancellationRequested) return null;
            if (world is not null)
                return instance.PlayersExcept(player.Id).Prepend(player)
                    .Where(p => (shared && !Returned(opener, p) || p == player) && CanCarry(p) && InOriginalInstance(p)
                        && p.PlayerLife > 0 && p.Connection.PlayerSent)
                    .FirstOrDefault();
            if (CanCarry(player) && InOriginalInstance(player) && (!needsLife || player.PlayerLife > 0)) return player;
            return shared
                ? frames.Players().FirstOrDefault(p => CanCarry(p) && InOriginalInstance(p) && !Returned(opener, p)
                    && (!needsLife || p.PlayerLife > 0) && p.Connection.PlayerSent)
                : null;
        }
        // The daemon body must still be the live one before a delayed step acts (the storm strikes and meteors, the
        // vortex ticks and the Vaal Flameblast stages): it may have been retired by the finally, by an area unload, or
        // by a replacement id.
        bool SourceLive() => shown != 0 && body is { Dead: false }
            && ReferenceEquals((world ?? originalArea).Monsters.GetValueOrDefault(shown), body);
        // Whether one of those who still hold the action is in the area. The delegate is made once: this is asked at
        // every strike and leg step.
        Func<Player, bool> stillIn = InOriginalInstance;
        bool Watched(ActionHolders held) => held.Any(stillIn);
        // Every wait runs on the area clock: a pause holds the whole cast, the marker and the stages alike.
        Task Delay(Player current, double seconds) => AreaDelay(current, seconds, stopping);
        try
        {
            var catalog = SkillsFor(player);
            int row = catalog.EffectRow(skill);
            if (row < 0) return;
            // The skill at the area level: its level row, and its damage scaled by the monster skill effectiveness for the
            // actor's level (GolemData.Skill, as a monster's own skills are).
            int areaLevel = AreaLevel(player);
            var native = GolemData.Skill(catalog, row, areaLevel);
            int level = native.Level;
            var stats = native.Stats;
            // The Vaal daemons take no map modifiers here.
            var mapMods = skill.StartsWith("ChestVaal", StringComparison.Ordinal) ? null : DaemonAreaMods(player);
            DamagePacket Hit(string prefix)
            {
                var packet = Packet(stats, prefix).Scale(native.Multiplier);
                return mapMods?.Hit(packet, areaLevel) ?? packet;
            }
            double OverTime(double dps, DamageType type) => mapMods?.OverTime(dps, type) ?? dps;
            int Get(string name) => Stats.Key(name) is uint key ? stats.GetValueOrDefault(key) : 0;
            int GetKey(uint key) => stats.GetValueOrDefault(key);
            double cast = Math.Max(0.1, catalog.CastMs(row) / 1000.0);
            // Vaal Flameblast casts at its own +50%. Sandstorms reads the same stat itself, for its wave spacing.
            if (skill == "ChestVaalFlameblast") cast /= Math.Max(0.05, 1 + Get("active_skill_cast_speed_+%_final") / 100.0);
            double seconds = Get("base_skill_effect_duration") / 1000.0;
            // The Vaal Blade Vortex's base radius is its own, not that stat (see Show).
            int radius = skill == "ChestVaalBladeVortex"
                ? SkillArea.Radius(SkillArea.BaseRadius("VaalBladeVortex", GetKey), GetKey, spell: true)
                : (int)Math.Round(DaemonBaseRadius(row, Get("active_skill_base_area_of_effect_radius"))
                    * Math.Max(0, 1 + Get("active_skill_area_of_effect_radius_+%_final") / 100.0)
                    * (mapMods?.AreaScaleFactor ?? 1));
            var random = new Random(seed);
            var at = (box.X, box.Y);
            // Its opener may be dead or gone by now (the warned daemons wait for the box's opening clip).
            if (Runner() is not { } aimer) return;
            // The fissure's action is aimed at where its first leg ends.
            bool fissure = skill == "ChestVaalVolcanicFissure";
            var fissureAim = fissure ? VaalFissureAim(aimer, at, GetKey) : at;
            // The thrown weapon's action is aimed at the player casting it: the client starts its spiral from that
            // heading, and the server's weapons must start from the same one.
            bool thrown = skill == "ChestVaalThrownWeapon";
            var thrownAim = thrown ? aimer.Walk.Position(AreaTime(aimer)) : at;
            // A caster on the box's own cell gives no heading: aim some walkable way, so both sides start the same.
            if (thrown && thrownAim == at)
                thrownAim = SnakingFissureFallback(aimer, at, SkillArea.Radius(14, GetKey, spell: false));
            // Who the action went to: only their clients draw what a client draws from it (the thrown weapons, the
            // storms' strikes, the Vaal Firestorm's meteors, the Volcanic Fissure's legs), and only until they start an
            // area move. Nobody when the send was refused.
            var saw = ActionHolders.None;
            // When the daemon's ActionStarted went out: the client times its storms from the cast's start.
            double sent = 0;
            shown = await Show(player, daemon, row, at, shared, Runner, thrown ? thrownAim : fissureAim,
                (reached, when) => (saw, sent) = (reached, when),
                mapArea: mapMods?[Stat.BaseSkillAreaOfEffectPlusPct] ?? 0);
            if (shown != 0) body = (world ?? originalArea).Monsters.GetValueOrDefault(shown);
            string reach = skill is "ChestVaalCausticArrow" or "ChestVaalFlameblast" or "ChestVaalThrownWeapon"
                or "ChestVaalSpark" or "ChestVaalVolcanicFissure" ? "" : $"radius {radius}, ";
            Console.WriteLine($"[map-content] strongbox 0x{box.Id:x} {mod}: {skill} level {level} (area {areaLevel}), {reach}" +
                $"cast {cast:0.##} s, hit {Hit("spell")} / {Hit("secondary")}");
            // The action stays open for the skill's cast time (800 ms Ice Nova, 900 ms storms, 1000 ms Explode): the
            // client plays the daemon's wind-up for the action's length instead of cutting it at once, which made every
            // spell appear the moment the box opened (live 2026-11-23). The end comes with the effect, so the client's
            // release animation and the server's hit land together.
            // The fissure and the thrown weapons leave from the action's contact, half way through it, and their action
            // ends when the cast time is up, beside the legs or the releases (the loop below).
            // Showing the daemon can wait on a send, and its opener may die or leave meanwhile: with nobody left to
            // carry the cast on, it ends now, not after its wind-up.
            if (Runner() is not { } caster) return;
            // Without its action no client draws these, and their hits would come from nothing.
            if (skill is "ChestFirestorm" or "ChestLightningStorm" or "ChestVaalThrownWeapon" or "ChestVaalFirestorm"
                or "ChestVaalVolcanicFissure" && !Watched(saw)) return;
            // A box storm's first strikes land before its cast ends, so it waits for its own times below.
            bool boxStorm = skill is "ChestFirestorm" or "ChestLightningStorm";
            if (!boxStorm) await Delay(caster, fissure || thrown ? cast / 2 : cast);
            if (Runner() is not { } runner) return;
            // Read on the box's area clock, while the runner is still in it (a corpse explosion's record needs it).
            double castEnd = AreaTime(runner);
            if (!fissure && !thrown && !boxStorm) await EndAction(runner, shown);
            // Ending the cast can wait on a send, and the opener can die or leave meanwhile: the runner is read again,
            // and every step below asks again after an await. A shared corpse explosion goes on without one, to
            // register its record for the box's fight.
            if (Runner() is { } ready) runner = ready;
            else if (needsLife || !shared) return;
            // Ends the action at its own time, beside the hits that have begun by then: a send that fails or waits
            // here holds none of them back.
            async Task EndAt(double ends, Func<bool> live)
            {
                try
                {
                    if (Runner() is not { } closing) return;
                    double left = ends - AreaTime(closing);
                    if (left > 0) await Delay(closing, left);
                    if (live() && Runner() is { } closer) await EndAction(closer, shown);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    Console.WriteLine($"[map-content] strongbox daemon {skill} action end failed: " +
                        $"{ex.GetType().Name}: {ex.Message}");
                }
            }
            switch (skill)
            {
                case "ChestIceNova":
                    await HitPlayers(runner, at, radius, DamageType.Cold, Hit("spell"));
                    // No ground: the chest's nova leaves none (the old ice.ao left a field of ice spikes standing under
                    // the box, live 2026-11-22), whatever the skill's ice_nova_places_ground_ice says.
                    break;
                case "ChestExplode":
                    // The box's own explosion art: MiscAnimated StrongboxExplosion, its "animate" clip carrying
                    // NewStrongBoxExplode (the Unstable mod's hit had no visual at all before).
                    await FallingArt(runner, at, StrongboxExplodeAo, 1.2);
                    if (Runner() is not { } struck) break;
                    await HitPlayers(struck, at, radius, DamageType.Fire, Hit("secondary"));
                    break;
                case "ChestFirestorm" or "ChestLightningStorm":
                {
                    var ending = EndAt(AreaTime(runner) + cast, SourceLive);
                    // However the strikes stop, the action is still ended.
                    try
                    {
                        bool fire = skill == "ChestFirestorm";
                        var type = fire ? DamageType.Fire : DamageType.Lightning;
                        if (MonsterStormOf(catalog, row, AreaLevel(runner)) is not { } storm) break;
                        // The drop area and the strikes are the client's own (ClientStorm): it draws them from the
                        // cast, with the map's area as skill_area_of_effect_+% (Show). Each impact takes the area as a
                        // monster's.
                        double scale = mapMods?.AreaScaleFactor ?? 1;
                        storm = storm with { ImpactRadius = storm.ImpactRadius * scale };
                        int drop = ClientStorm.DropRadius(catalog.BehaviourVariation(row),
                            Get("additional_base_firestorm_drop_radius_+"), Get("firestorm_base_area_of_effect_+%"),
                            Get("skill_area_of_effect_+%") + (mapMods?[Stat.BaseSkillAreaOfEffectPlusPct] ?? 0),
                            Get("skill_area_of_effect_+%_final"), Get("active_skill_area_of_effect_radius_+%_final"));
                        double ground = Get(fire ? "firestorm_drop_burning_ground_duration_ms"
                            : "firestorm_drop_ground_shock_duration_ms") / 1000.0;
                        double burning = OverTime(Get("base_fire_damage_to_deal_per_minute") / 60.0, DamageType.Fire);
                        int impact = (int)Math.Round(storm.ImpactRadius);
                        var hit = Hit("spell");
                        Console.WriteLine($"[map-content] strongbox 0x{box.Id:x} {skill}: strikes within {drop} cells");
                        // From the action's send, as the client times them, not from the end of the cast.
                        double first = sent + BoxStormStartSeconds
                            + (fire ? FirestormFallSeconds : LightningStormFallSeconds);
                        var strikes = ClientStorm.Strikes(storm.DelayMs, storm.DurationMs, drop, at, shown, 0xffff);
                        foreach (var (after, spot) in strikes)
                        {
                            if (Runner() is not { } waiting) break;
                            double due = first + after;
                            double remaining = due - AreaTime(waiting);
                            if (remaining > 0) await Delay(waiting, remaining);
                            if (!SourceLive() || !Watched(saw) || Runner() is not { } member) break;
                            // As for the Vaal storm: a strike more than one delay late is dropped.
                            if (AreaTime(member) - due > storm.DelayMs / 1000.0) continue;
                            // The client draws no strike whose line from the box is blocked. The test only reads the
                            // grid and the member's walls, as for every shot; it throws when this Game work retires,
                            // which ends the cast for every member.
                            if (EncounterProjectiles(member).TraceTerrain(
                                    ProjectileSession.Vector(at), ProjectileSession.Vector(spot)) is not null) continue;
                            await HitPlayers(member, spot, storm.ImpactRadius, type, hit, only: saw.Holds);
                            if (ground > 0 && Runner() is { } groundRunner)
                                AddZone(groundRunner, area, new(spot, impact, AreaTime(groundRunner) + ground, type,
                                        fire ? burning : 0, fire ? null : "shock", 0),
                                    fire ? "Metadata/Effects/Spells/ground_effects/fire/fire1.ao"
                                        : "Metadata/Effects/Spells/ground_effects/lightning/lightning_ground_01.ao");
                        }
                    }
                    finally { await ending; }
                    break;
                }
                case "ChestVaalFirestorm":
                {
                    // The client draws the whole storm from the cast, so the server draws no meteor: it lands each fire
                    // hit and burning ground on that storm's cell at that storm's time. The damage is the daemon
                    // skill's own hit.
                    int count = Math.Clamp(Get("vaal_firestorm_number_of_meteors"), 0, MaxVaalFirestormMeteors);
                    int delayMs = Get("fire_storm_fireball_delay_ms");
                    if (count <= 0 || delayMs <= 0) break;
                    int baseRadius = SkillArea.BaseRadius("VaalFirestorm", GetKey);
                    int mradius = SkillArea.Radius(baseRadius, GetKey, spell: true,
                        Math.Max(0, 1 + Get("vaal_firestorm_gem_explosion_area_of_effect_+%_final") / 100.0));
                    double duration = Get("firestorm_drop_burning_ground_duration_ms") / 1000.0;
                    double burning = Get("base_fire_damage_to_deal_per_minute") / 60.0;
                    var hit = Hit("spell");
                    if (body is null) break;
                    if (catalog.ActionHash(row) is not ushort hash) break;
                    ushort skillId = (ushort)(hash & 0x3fff);
                    var attack = new MonsterAttack(skillId, delayMs / 1000.0, mradius, hit) { Spell = true, Effect = row };
                    // The percentage Show sent the client, and the sequence of its ActionStarted.
                    var terrain = ProjectilesFor(runner);
                    var falls = VaalFirestormFalls(count, delayMs, SkillArea.RadiusPercent(GetKey, true), at, shown, 0xffff,
                        cell => terrain.TraceTerrain(new(at.X, at.Y), new(cell.X, cell.Y)) is not null);
                    if (GameServer.Core.Diagnostics.ServerTrace.Combat)
                    {
                        foreach (var (time, cell) in falls)
                            Console.WriteLine($"[map-content] vaal firestorm fall t={time:0.000} at ({cell.X},{cell.Y})");
                        Console.WriteLine($"[map-content] vaal firestorm falls={falls.Length}/{count} span={falls[^1].At:0.000}");
                    }
                    foreach (var (time, spot) in falls)
                    {
                        if (Runner() is not { } waiting) break;
                        double due = sent + VaalFirestormStartSeconds + time + VaalFirestormImpactSeconds;
                        double remaining = due - AreaTime(waiting);
                        if (remaining > 0) await Delay(waiting, remaining);
                        if (!SourceLive() || !Watched(saw)) break;
                        if (Runner() is not { } member) break;
                        // A meteor more than one delay late was missed (the area's clock ran on without its frames): it
                        // is dropped, so the overdue ones do not all land at once.
                        if (AreaTime(member) - due > delayMs / 1000.0) continue;
                        var inst = member.Instance;
                        foreach (var p in Members(member).Where(saw.Holds).ToArray())
                        {
                            try { await ArenaHazards.Hit(p, shown, body, attack,
                                pos2 => Distance(pos2, spot) <= mradius,
                                () => saw.Holds(p) && Runner() is { } r2 && ReferenceEquals(r2.Instance, inst)); }
                            catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                            { Console.WriteLine($"[map-content] strongbox daemon {skill} hit on {p.Id} failed: {ex.GetType().Name}: {ex.Message}"); }
                        }
                        if (duration > 0 && burning > 0 && Runner() is { } groundRunner && SourceLive())
                            AddZone(groundRunner, area, new(spot, mradius, AreaTime(groundRunner) + duration, DamageType.Fire, burning, null, 0),
                                "Metadata/Effects/Spells/ground_effects/fire/fire1.ao");
                    }
                    break;
                }
                case "ChestCausticCloud":
                    await HitPlayers(runner, at, radius, DamageType.Chaos, Hit("spell"));
                    if (Runner() is not { } cloud) break;
                    AddZone(cloud, area, new(at, radius, AreaTime(cloud) + seconds, DamageType.Chaos,
                        OverTime(Get("base_chaos_damage_to_deal_per_minute") / 60.0, DamageType.Chaos), null, 0),
                        $"Metadata/Effects/Spells/ground_effects/caustic/caustic_0{Math.Clamp(Get("ground_caustic_art_variation") + 1, 1, 3)}.ao");
                    break;
                case "ChestVaalCausticArrow":
                    {
                        // The Exquisite Vaal Vessel's Caustic Arrow daemon: Vaal Caustic Arrow's nova (1 +
                        // number_of_additional_projectiles arrows, one aimed at the player casting it) as the daemon
                        // monster's own shot, with the flight and ground of a mercenary's Vaal Caustic Arrow. A monster's action draws no
                        // arrow, so the server's projectiles are the arrows the client shows: they pierce, end at terrain and leave
                        // caustic ground behind them, and one cast hits a player, golem or companion once. The hit is the
                        // daemon's attack (stat set 12194 has no spell damage), converted 60% physical to chaos.
                        if (body is null || catalog.ActionHash(row) is not ushort hash
                            || catalog.Projectile("Metadata/Projectiles/VaalCausticArrow") is not { } arrow
                            || Monsters.Find(daemon) is not { } variety) return;
                        int arrows = 1 + Math.Clamp(Get("number_of_additional_projectiles"), 0, MaxVaalCausticArrows - 1);
                        var shot = new SkillCatalog.MonsterProjectileInfo(arrow.Id, arrow.Speed, false,
                            catalog.ProjectileContactCells(arrow.Id) ?? 1) { Count = arrows };
                        var own = BossKits.AttackFor(runner, variety, (byte)body.Level, row, (ushort)(hash & 0x3fff));
                        if (own.Damage.IsZero) return;
                        var attack = own with
                        {
                            Damage = MonsterModEffects.ConvertHit(own.Damage, new DamageConversion()
                                .AddSkill(DamageType.Physical, DamageType.Chaos,
                                    Get("skill_physical_damage_%_to_convert_to_chaos"))),
                            Ranged = true, Projectile = shot, Ground = null, ReleaseEffect = row,
                        };
                        var aim = runner.Walk.Position(AreaTime(runner));
                        var toward = new ProjectileVector(aim.X - box.X, aim.Y - box.Y);
                        toward = toward.Length > 0 ? toward.Unit : new(1, 0);
                        // Each member's session draws, tests and lays the ground of its own copy of the same arrows, released
                        // as the mercenaries' follow-up volleys are: one leaving does not end the others' ground, and grounds
                        // of one type do not stack.
                        ReleaseMercenaryProjectiles(runner, [.. Members(runner)], shown, body, attack, shot, null, at, toward,
                            MonsterActionSequence);
                        // The daemon stays while its arrows fly: their hits name it. The wavy path is longer than the range.
                        if (Runner() is { } flying) await Delay(flying,
                            1.25 * SystemSettings.Default.ProjectileMaximumRangeCells
                            / Math.Max(1.0, ProjectileSpeed.CellsPerSecond(arrow.Speed, _ => 0, GetKey)));
                        break;
                    }
                case "ChestVaalThrownWeapon":
                {
                    // The client's action draws the weapons itself once its record carries the projectile count (a server
                    // ThrownWeapon object has no mesh): two mirrored spirals, each pair leaving the box at its time, the first at
                    // the action's contact, flying as far as an unscaled Spectral Throw (the skill's +60% speed does not
                    // lengthen the drawn flight) and back. The hit is the daemon's attack. The weapons of one cast share one
                    // hit window on each target: Spectral Throw's interval is per attack, not per projectile (poewiki).
                    if (body is null || catalog.ActionHash(row) is not ushort hash
                        || catalog.Projectile("Metadata/Projectiles/ThrownWeapon") is not { } weapon
                        || Monsters.Find(daemon) is not { } variety) return;
                    var spiral = Game.VaalSpectralThrowMirrored(stats,
                        Math.Clamp(Get("number_of_additional_projectiles"), 0, MaxVaalThrownWeaponExtras));
                    if (spiral.Length == 0) return;
                    var shot = new SkillCatalog.MonsterProjectileInfo(weapon.Id, weapon.Speed, false,
                        catalog.ProjectileContactCells(weapon.Id) ?? 2) { Count = 1 };
                    var own = BossKits.AttackFor(runner, variety, (byte)body.Level, row, (ushort)(hash & 0x3fff));
                    if (own.Damage.IsZero) return;
                    var attack = own with { Ranged = true, Projectile = shot, Ground = null, ReleaseEffect = row };
                    int repeatMs = GetKey(Stat.SpectralThrowForgetHitListTimeOverride);
                    var window = repeatMs > 0 ? new HostileHitWindow(ProjectileRuntime.Time(repeatMs / 1000d)) : null;
                    var toward = new ProjectileVector(thrownAim.X - box.X, thrownAim.Y - box.Y);
                    toward = toward.Length > 0 ? toward.Unit : new(1, 0);
                    double start = AreaTime(runner);
                    // The delay above was the half of the cast that leads to the contact; the action ends beside the
                    // releases, not holding back the weapons the client is drawing.
                    var ending = EndAt(start + cast / 2, SourceLive);
                    int released = 0;
                    // However the releases stop, the action is still ended.
                    try
                    {
                        foreach (var (turn, after) in spiral)
                        {
                            if (Runner() is not { } waiting) break;
                            double remaining = start + after - AreaTime(waiting);
                            if (remaining > 0) await Delay(waiting, remaining);
                            if (!SourceLive() || !Watched(saw) || Runner() is not { } member) break;
                            foreach (var side in (ReadOnlySpan<double>)[turn, -turn])
                            {
                                var direction = toward.Rotate(side);
                                released++;
                                // It skips those who are not in the area.
                                ReleaseMercenaryProjectiles(member, [.. saw.Holding()], shown, body, attack, shot,
                                    null, at, direction, MonsterActionSequence, use =>
                                    {
                                        return use with
                                        {
                                            Payload = ((HostileProjectileOffense)use.Payload!) with { Window = window },
                                            Aim = use.Origin + direction * use.Profile.Range,
                                            ReturnPoint = use.Origin,
                                            Profile = use.Profile with
                                            {
                                                Legs = _ => new SpectralThrowLegs(
                                                    SpectralThrowLegs.BaseSpeed, 1, returnAtWall: true),
                                                LegLeash = SpectralThrowLegs.Leash(SpectralThrowLegs.BaseSpeed),
                                                Pierce = -1,
                                                HideVisual = true,
                                                Returns = true,
                                                ReturnSpeedMultiplier = SpectralThrowLegs.ReturnSpeedMultiplier,
                                                ReturnOvershoot = 0,
                                                HitRule = repeatMs > 0
                                                    ? new(ProjectileHitScope.Projectile, ProjectileRepeat.Window,
                                                        ProjectileRuntime.Time(repeatMs / 1000d))
                                                    : new(ProjectileHitScope.Projectile),
                                            },
                                        };
                                    }, logRelease: false);
                            }
                        }
                    }
                    finally { await ending; }
                    // One line for the whole spiral: a release line per weapon and player would bury the log.
                    Console.WriteLine($"[map-content] strongbox 0x{box.Id:x} {skill}: queued {released} of {2 * spiral.Length} {weapon.Id} from {at}");
                    // The daemon stays while its weapons fly: their hits name it.
                    if (Watched(saw) && Runner() is { } last) await Delay(last, SpectralThrowLegs.UndeceleratedLifetime);
                    break;
                }
                case "ChestVaalSpark":
                    {
                        // As the Caustic Arrow daemon's arrows: a monster's action draws no spark, so the server's
                        // projectiles are the sparks the client shows.
                        if (body is null || catalog.ActionHash(row) is not ushort hash
                            || BossKits.ArtShot(catalog, row, (byte)AreaLevel(runner)) is not { } shot
                            || Monsters.Find(daemon) is not { } variety) return;
                        var own = BossKits.AttackFor(runner, variety, (byte)body.Level, row, (ushort)(hash & 0x3fff));
                        if (own.Damage.IsZero) return;
                        // Effect names the skill whose base critical strike chance the sparks roll.
                        var attack = own with { Ranged = true, Projectile = shot, ReleaseEffect = row, Effect = row };
                        var aim = runner.Walk.Position(AreaTime(runner));
                        var toward = new ProjectileVector(aim.X - box.X, aim.Y - box.Y);
                        toward = toward.Length > 0 ? toward.Unit : new(1, 0);
                        // A spark's first heading is read from the cell its aim lies in: an aim one cell out would turn the
                        // fan by up to 90 degrees, so it is put far out.
                        ReleaseMercenaryProjectiles(runner, [.. Members(runner)], shown, body, attack, shot, null, at, toward,
                            MonsterActionSequence, use => use with { Aim = use.Origin + toward * 100 });
                        // The daemon stays while its sparks fly: their hits name it. The longest life one can draw, from
                        // the same inputs as the release (a mod may lengthen it).
                        if (Runner() is { } last) await Delay(last, LongestMonsterSparkLife(runner, body, row));
                        break;
                    }
                case "ChestVaalBladeVortex":
                {
                    int vortexRateMs = Get("base_blade_vortex_hit_rate_ms");
                    if (vortexRateMs <= 0)
                    {
                        Console.WriteLine($"[map-content] strongbox daemon {skill} vaal blade vortex hit rate stat is 0: not ticking");
                        return;
                    }
                    int interval = Math.Max(1, vortexRateMs);
                    double duration = Math.Max(1, Get("base_skill_effect_duration") / 1000.0);
                    double stepSeconds = interval / 1000.0;
                    if (catalog.ActionHash(row) is not ushort hash) return;
                    ushort skillId = (ushort)(hash & 0x3fff);
                    if (body is null) return;
                    // The vortex art rises at the box with the effect created once per cast and moves on
                    // every tick the spot advances, like the player's own Vaal Blade Vortex.
                    const string vortexArt = "Metadata/Effects/Spells/dancing_daggers/sword_combined.ao";
                    float artScale = (float)(radius * (250.0 / 23) / (Art.ArtRadius(vortexArt) ?? 250));
                    uint effectId = runner.TakeObjectId();
                    var shownIn = runner.Instance;
                    _ = SendWorldCreate(runner, effectId, () => InstanceEntities.CreateObject(effectId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                        new EffectObject(at.X, at.Y, vortexArt)
                        {
                            Scale = artScale, Flags0 = EffectObject.FixedRotation,
                            AnimatedFlags = 9, AnimationId = VaalBladeVortexStartClip,
                        }.Blob()), null,
                        afterCreation: () => [InstanceProtocol.EnterWakeZone(effectId)]);
                    // The skill's own increased critical strike chance (+100%), which the player's gem gets from its stats:
                    // the monster hit path reads it off the attack only.
                    var attack = new MonsterAttack(skillId, stepSeconds, radius, Hit("spell"))
                    {
                        Spell = true, Effect = row,
                        ProjectileFormCriticalIncreasePct = Get("critical_strike_chance_+%"),
                    };
                    // Clamped before the cast to int; the step is at least 1 ms.
                    int ticks = (int)Math.Min(Math.Round(duration / stepSeconds), MaxVaalBladeVortexTicks);
                    if (GameServer.Core.Diagnostics.ServerTrace.Combat)
                        Console.WriteLine($"[map-content] vaal blade vortex radius {radius} every {interval} ms for {(int)Math.Round(duration)} s, {ticks} ticks");
                    // The vortex's spot, with its fraction of a cell; it hits and is drawn at the nearest cell.
                    var pos = new ProjectileVector(at.X, at.Y);
                    double start = AreaTime(runner);
                    bool looping = false;
                    try
                    {
                    // The first tick is due one interval after the cast, as for the player's own Vaal Blade Vortex.
                    for (int i = 1; i <= ticks; i++)
                    {
                        double deadline = start + i * stepSeconds;
                        if (Runner() is not { } current) break;
                        // A tick whose next one is already due was missed: it neither walks nor hits, so a finished
                        // duration just ends.
                        if (AreaTime(current) >= deadline + stepSeconds) continue;
                        if (!SourceLive()) break;
                        if (!looping && AreaTime(current) - start >= VaalBladeVortexStartSeconds)
                        {
                            try
                            {
                                looping = await SendWorldRecord(current, effectId,
                                    () => InstanceProtocol.AnimationUpdate(effectId, 0, VaalBladeVortexLoopClip, 1),
                                    null, still: SourceLive);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException
                                || !stopping.IsCancellationRequested)
                            {
                                Console.WriteLine(
                                    $"[map-content] strongbox daemon {skill} vortex loop on {current.Id} failed: "
                                    + $"{ex.GetType().Name}: {ex.Message}");
                            }
                            if (Runner() is not { } nextRunner) break;
                            current = nextRunner;
                            if (AreaTime(current) >= deadline + stepSeconds) continue;
                            if (!SourceLive()) break;
                        }
                        // First the walk to this tick's spot, so the art has arrived there when the tick hits, as the
                        // player's own Vaal Blade Vortex does.
                        var next = SeekVortexSpot(current, pos, stepSeconds, VaalBladeVortexSeekRange, VaalBladeVortexSeekSpeed);
                        var (from, to) = (Cell(pos), Cell(next));
                        pos = next;
                        if (to != from)
                        {
                            try { await SendWorldRecord(current, effectId, InstanceProtocol.MoveTo(effectId, to.X, to.Y, (float)stepSeconds, InstanceProtocol.FollowTerrain), null); }
                            catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                            { Console.WriteLine($"[map-content] strongbox daemon {skill} vortex move on {current.Id} failed: {ex.GetType().Name}: {ex.Message}"); }
                        }
                        if (Runner() is not { } mover) break;
                        current = mover;
                        double wait = deadline - AreaTime(current);
                        if (wait > 0) await Delay(current, wait);
                        if (!SourceLive()) break;
                        // Read the runner again after the wait: the opener may have left and a peer become the
                        // runner, so the member list and the seek follow the new one.
                        if (Runner() is not { } after) break;
                        current = after;
                        if (AreaTime(current) >= deadline + stepSeconds) continue;
                        var inst = current.Instance;
                        var centre = Cell(pos);
                        foreach (var p in Members(current).ToArray())
                        {
                            try { await ArenaHazards.Hit(p, shown, body, attack,
                                pos2 => Distance(pos2, centre) <= radius,
                                () => Runner() is { } r2 && ReferenceEquals(r2.Instance, inst)); }
                            catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                            { Console.WriteLine($"[map-content] strongbox daemon {skill} hit on {p.Id} failed: {ex.GetType().Name}: {ex.Message}"); }
                        }
                    }
                    }
                    finally
                    {
                        // The effect retires once the vortex stops, as the player's own does when the skill ends. A module
                        // reload refuses the old module's sends, so it goes off the shared delta then.
                        await RemoveEffect(stopping.IsCancellationRequested || shownIn is null ? null : Survivor(shownIn, runner),
                            originalArea, effectId);
                    }
                    break;
                }
                case "ChestFreeze":
                    Ailment(runner, at, radius, PlayerElementalAilments.Kind.Freeze, 100, ChestFreezeSeconds);
                    break;
                case "ChestIgnite":
                    Ailment(runner, at, radius, PlayerElementalAilments.Kind.Ignite,
                        OverTime(Get("base_fire_damage_to_deal_per_minute") / 60.0, DamageType.Fire),
                        Math.Max(1, seconds));
                    break;
                case "StrongboxCorpseExplode":
                    var explosion = new CorpseExplosion(radius, Hit("secondary"), cast, castEnd + cast);
                    await area.Gate.WaitAsync(stopping);
                    try
                    {
                        if (area.Boxes?.ElementAtOrDefault(box.Index) is { } active && active.Cycle == box.Cycle)
                        {
                            if (active.Phase == 1) area.Explosions[box.Index] = (box.Cycle, explosion);
                            // The corpses are the box's area's: not those of wherever an opener went during the wait.
                            if (Runner() is { } exploder) await ExplodeCorpses(exploder, at, radius, explosion.Damage);
                        }
                    }
                    finally { area.Gate.Release(); }
                    break;
                case "ChestReviveAllWithOnslaught":
                    await Revive(runner, area, box, radius, stopping);
                    break;
                case "ChestSummonSandstormDaemon":
                    await Sandstorms(Runner, area, box, catalog, row, random, stopping);
                    break;
                case "ChestVaalFlameblast":
                {
                    // The daemon charges 3 stages per cast-time gap with the marker shown, like the player skill.
                    int perStage = Get("vaal_flameblast_radius_+_per_stage");
                    int perStack = Math.Max(0, Get("charged_blast_spell_damage_+%_final_per_stack"));
                    if (body is null) break;
                    if (catalog.ActionHash(row) is not ushort hash) break;
                    ushort skillId = (ushort)(hash & 0x3fff);
                    // The stage marker standing now: the stage takes it down at its end, the finally when the cast stops
                    // before that.
                    uint marker = 0;
                    async Task RetireMarker()
                    {
                        if (marker == 0) return;
                        uint gone = marker;
                        marker = 0;
                        await RemoveEffect(stopping.IsCancellationRequested ? null : Survivor(instance, runner), originalArea, gone);
                    }
                    try
                    {
                    for (int stage = Game.VaalFlameblastStagesPerBlast; stage <= Game.VaalFlameblastMaximumStages;
                        stage += Game.VaalFlameblastStagesPerBlast)
                    {
                        if (Runner() is not { } member) break;
                        int stageRadius = SkillArea.Radius(Math.Max(0, Game.VaalFlameblastBaseRadius + stage * perStage),
                            k => stats.GetValueOrDefault(k), spell: true);
                        var release = Game.FlameblastRelease(stats, stage);
                        var hit = Hit("spell").Scale(release.HitMore);
                        float scale = (float)(stageRadius * (250.0 / 23) / (Art.ArtRadius(Game.VaalFlameblastMarker) ?? 250));
                        uint id = member.TakeObjectId();
                        marker = id;
                        _ = SendWorldCreate(member, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                                new EffectObject(at.X, at.Y, Game.VaalFlameblastMarker) { Scale = scale }.Blob()), null,
                            afterCreation: () => [InstanceProtocol.EnterWakeZone(id)]);
                        if (GameServer.Core.Diagnostics.ServerTrace.Combat)
                            Console.WriteLine($"[map-content] vaal flameblast marker stage {stage} radius {stageRadius} seconds {3 * cast:0.00}");
                        await Delay(member, 3 * cast);
                        await RetireMarker();
                        if (!SourceLive()) break;
                        if (Runner() is not { } striker) break;
                        string art = stage == Game.VaalFlameblastMaximumStages ? Game.VaalFlameblastGreater : Game.VaalFlameblastLesser;
                        _ = ShowArt(striker, at, art, 0.3, scale: (float)(stageRadius * (250.0 / 23) / (Art.ArtRadius(art) ?? 250)));
                        if (GameServer.Core.Diagnostics.ServerTrace.Combat)
                            Console.WriteLine($"[map-content] vaal flameblast stage {stage} radius {stageRadius} more {perStack * stage}% art {art}");
                        var attack = new MonsterAttack(skillId, 3 * cast, stageRadius, hit)
                        {
                            Spell = true, Effect = row, Ailments = IncomingAilmentSettings(GetKey),
                            DamagingAilmentFactor = release.HitMore > 0 ? release.AilmentMore / release.HitMore : 1,
                        };
                        // One blast: the opener dying to it does not spare the others (the next stage asks Runner again).
                        foreach (var p in Members(striker).ToArray())
                        {
                            try { await ArenaHazards.Hit(p, shown, body, attack,
                                pos2 => Distance(pos2, at) <= stageRadius, SourceLive); }
                            catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                            { Console.WriteLine($"[map-content] strongbox daemon {skill} hit on {p.Id} failed: {ex.GetType().Name}: {ex.Message}"); }
                        }
                    }
                    }
                    finally { await RetireMarker(); }
                    break;
                }
                case "ChestVaalVolcanicFissure":
                {
                    if (body is null || catalog.ActionHash(row) is not ushort fissureHash ||
                        Monsters.Find(daemon) is not { } fissureDaemon) break;
                    bool Live() => SourceLive() && Watched(saw);
                    // The action ends beside the legs: the first leg is quicker than the rest of the cast, and waiting
                    // for the end between two legs would lengthen the gap.
                    var ending = EndAt(AreaTime(runner) + cast / 2, Live);
                    // However the legs stop, the action is still ended.
                    try
                    {
                        await VaalFissure(Runner, Live, saw, catalog, fissureDaemon, row,
                            (ushort)(fissureHash & 0x3fff), fissureHash, shown, body, at, fissureAim, GetKey, stopping);
                    }
                    finally { await ending; }
                    break;
                }
                default:
                    if (CurseSkills.TryGetValue(skill, out var curse)) await Curse(runner, at, radius, curse, stats, Math.Max(1, seconds));
                    break;
            }
            if (Runner() is { } waiter) await Delay(waiter, 1);
            // No removal at the normal end: the finally retires the tracked body for both paths
            // (the standalone trap and the box), and both would send a removal for the same id.
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] strongbox daemon {skill} failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // The exact tracked body retires from the area the cast started in, on every path:
            // normal end, a stop condition, a fault, a module reload.
            if (shown != 0 && body is not null)
                DropDaemon(originalArea, instance, shown, body,
                    box.Index < 0 ? "reward chest daemon ends" : "strongbox daemon ends");
        }
    }

    /// <summary>The client starts a box's Firestorm or Lightning Storm this long after the daemon's ActionStarted is
    /// sent (measured 0.42 to 0.45 s on 3.29.3d, at the 900 ms cast both have).</summary>
    const double BoxStormStartSeconds = 0.43;

    /// <summary>A box storm's strike lands this long after its time in the client's storm: the client's own fall times
    /// (its table at 0x141d362a0, 3.29.3d).</summary>
    const double FirestormFallSeconds = 0.34, LightningStormFallSeconds = 0.27;

    /// <summary>The client starts its Vaal Firestorm this long after the daemon's ActionStarted is sent, before the cast's
    /// ActionEnded (measured 0.21 to 0.31 s in seven casts).</summary>
    const double VaalFirestormStartSeconds = 0.26;

    /// <summary>A meteor lands this long after its time in the client's storm (measured 0.40 to 0.52 s in the same casts:
    /// its rock appears up to 0.1 s before that time and falls for 0.50 s).</summary>
    const double VaalFirestormImpactSeconds = 0.46;

    /// <summary>The client's Vaal Firestorm, which it builds from the cast alone: three arms 120 degrees apart, each
    /// turning 120 degrees while its radius falls from 65 cells by 29 a radian (both scaled by the skill's radius
    /// percentage). The arms share count - 1 meteors, each falling at its fraction of the arm times (count - 1) / 3
    /// delays plus up to 0.3 s; the last meteor falls on the aim at that full time. Gives the seconds from the storm's
    /// start and the cell, in time order. The random key is the one the client used in seven casts: the action's sequence,
    /// its derived byte (2 each time, the first one the client's allocator hands out), the daemon's id and zeros. A meteor
    /// <paramref name="cut"/> drops has drawn its jitter all the same.</summary>
    static (float At, (int X, int Y) Cell)[] VaalFirestormFalls(int count, int delayMs, int radiusPercent,
        (int X, int Y) aim, uint owner, ushort sequence, Func<(int X, int Y), bool> cut)
    {
        // Single precision throughout, in the client's order of operations.
        const float Circle = 6.2831855f, ArmSweep = 2.0943952f;
        var random = new AnimationVariantSelector.NativeRandom([sequence, 2, owner, 0, 0, 0, 0, 0]);
        float facing = random.Range(0, Circle);
        int reach = Math.Max(0, 100 + radiusPercent);
        float outer = reach * 65 / 100f, inward = reach * -29 / 100f;
        int perArm = (count - 1) / 3, extra = (count - 1) % 3;
        float total = delayMs / 1000f * perArm;
        var falls = new List<(float At, (int X, int Y) Cell)>();
        for (int arm = 0; arm < 3; arm++)
        {
            float armAngle = arm * Circle / 3 + facing;
            int meteors = perArm + (arm < extra ? 1 : 0);
            for (int i = 0; i < meteors; i++)
            {
                float progress = (float)i / meteors, turned = progress * ArmSweep;
                var (sin, cos) = MathF.SinCos(armAngle + turned);
                float radius = turned * inward + outer;
                (int X, int Y) cell = (aim.X + (int)MathF.Floor(radius * sin + 0.5f),
                    aim.Y + (int)MathF.Floor(-radius * cos + 0.5f));
                float time = progress * total + random.Range(0, 0.3f);
                if (!cut(cell)) falls.Add((time, cell));
            }
        }
        falls.Add((total, aim));
        return [.. falls.OrderBy(fall => fall.At)];
    }

    /// <summary>The daemon at the box, sending its skill's action so the client plays it; 0 when it cannot be created. A
    /// shared one (<see cref="SharedDaemon"/>, or the elder nova's) is the instance's, not the opener's: it stays when the opener leaves, and
    /// its cast takes it away (<see cref="DropDaemon"/>). <paramref name="current"/> gives the player the cast goes
    /// through at this moment: the one given can leave during the spawn. When it gives nobody, no daemon is spawned, or
    /// after the spawn no action is sent.
    /// <paramref name="started"/> is told who the action went to, and is not called when it was refused. A send that
    /// throws takes the body away and throws on.</summary>
    static async Task<uint> Show(Player player, string daemon, int effect, (int X, int Y) at, bool shared = false,
        Func<Player?>? current = null, (int X, int Y)? aim = null, Action<ActionHolders, double>? started = null,
        Action<SpawnedMonster>? spawnedBody = null, int mapArea = 0)
    {
        var catalog = SkillsFor(player);
        if (Monsters.Find(daemon) is not { Supported: true } variety || catalog.ActionHash(effect) is not ushort hash) return 0;
        ushort skillId = (ushort)(hash & 0x3fff);
        // The skill record's level is the area's, as the server's damage is: the client scales the nova and storm from
        // the level's active_skill_area_of_effect_radius_+%_final (Ice Nova: 15% at level 1 up to 182% at 37).
        int level = Math.Clamp(AreaLevel(player), 1, 100);
        var stats = catalog.EffectStats(effect, level).ToDictionary(s => s.Item1, s => s.Item2);
        int GetStat(string name) => Stats.Key(name) is uint key ? stats.GetValueOrDefault(key) : 0;
        int GetKey(uint key) => stats.GetValueOrDefault(key);
        // The client scales a skill's nova, storm and ground from these two; without them it shows its own default ring
        // instead of the skill's (the shrine's Ice Nova sets them the same way).
        // A box daemon (mapArea, from the map's monster modifiers) sends its increased area to the client with the
        // skill, so the drawn area grows with the map's, as the hit radius does.
        if (mapArea != 0)
            stats[Stat.BaseSkillAreaOfEffectPlusPct] =
                stats.GetValueOrDefault(Stat.BaseSkillAreaOfEffectPlusPct) + mapArea;
        // The Vaal Blade Vortex's own base 15 is shared with the hit path (the base fell through to DefaultRadius,
        // drawing ~50 cells against the 36 the blades hit at); every other daemon keeps its fallback.
        int baseRadius = SkillCatalog.ActionTypeId(effect) == "VaalBladeVortex"
            ? SkillArea.BaseRadius("VaalBladeVortex", GetKey)
            : SkillCatalog.ActionTypeId(effect) == "VolcanicSlam"
                ? SkillArea.BaseRadius(VaalVolcanicFissureEffect, GetKey)
                : DaemonBaseRadius(effect, GetStat("active_skill_base_area_of_effect_radius"));
        int radius = SkillArea.Radius(baseRadius, GetKey, true);
        if (GameServer.Core.Diagnostics.ServerTrace.Combat)
            Console.WriteLine($"[map-content] strongbox daemon {daemon} drawn radius {radius}");
        var action = new MonsterAttack(skillId, Math.Max(0.1, catalog.CastMs(effect) / 1000.0), radius, DamagePacket.Empty) { Spell = true };
        foreach (var (key, value) in action.InPlaceSkillStats()) stats[key] = value;
        void Set(string name, int value) { if (Stats.Key(name) is uint key) stats[key] = value; }
        Set("active_skill_area_of_effect_radius", radius);
        Set("total_skill_area_of_effect_radius_+%_including_final", SkillArea.RadiusPercent(GetKey, true));
        // A storm's drop area reads skill_area_of_effect_+% and not the base stat (measured in the client). Both box
        // storms, Firestorm and Lightning Storm, are FireStorm actions. Added after
        // the two radius values above, which sum both stats and would count the map's area twice.
        if (mapArea != 0 && SkillCatalog.ActionTypeId(effect) == "FireStorm")
            stats[Stat.SkillAreaOfEffectPlusPct] = stats.GetValueOrDefault(Stat.SkillAreaOfEffectPlusPct) + mapArea;
        // Actions::FireStorm::StartStorm (0x141d34a85) reads skill_effect_duration (stat 0x168), not
        // base_skill_effect_duration; without it the meteor/bolt loop exits after the first impact at t = 0.
        int baseDuration = GetStat("base_skill_effect_duration");
        if (baseDuration > 0) Set("skill_effect_duration", baseDuration);
        // GrantedEffects SkillID: the client's own skill-stat builder adds it as skill_behaviour_variation, and an action
        // takes its data row from it (ChestExplode's is 30: its geometry; without it the box's Explodes drew nothing).
        Set("skill_behaviour_variation", catalog.BehaviourVariation(effect));
        if (catalog.ArtVariation(effect) is > 0 and var art) stats[Stat.SkillArtVariation] = art;
        if (SkillCatalog.ActionTypeId(effect) == "ThrownWeaponProjectile") AddThrownWeaponCount(stats);
        // The daemon stands in its box, where the client finds no path: at the contact it erupts there. The record
        // carries the number of legs VaalFissure sends, the first included, one more than the skill's repeats: with 6
        // there, the client (3.29.3c) started all 6 legs sent.
        if (SkillCatalog.ActionTypeId(effect) == "VolcanicSlam")
            stats[Stat.VaalVolcanicFissureCrackRepeatCount] = 1 + Math.Clamp(
                stats.GetValueOrDefault(Stat.VaalVolcanicFissureCrackRepeatCount), 0, MaxVaalFissureRepeats);
        if (catalog.FindByRow(skillId, effect, level, [.. stats.Select(p => (p.Key, p.Value))]) is not { } skill) return 0;
        SpawnedMonster? spawned = null;
        uint spawnedId = 0;
        Task<uint> Spawn(Player by) => SpawnMonster(by, variety, (byte)AreaLevel(by), MonsterRarity.Normal, at.X, at.Y,
            friendly: true, log: false, alone: false, scripted: true, ownedSkills: [skill], placement: MonsterPlacement.Established,
            instanceOwned: shared, owned: (made, m) =>
            {
                (spawned, spawnedId) = (m, made);
                m.NoRewards = true;
                m.Attack = null;
                m.EncounterStats = new Dictionary<uint, int> { [Stat.BaseCannotBeDamaged] = 1 };
                // A cast's body, never a monster the instance saves: SavedMonster.Save keeps none with a summoner.
                if (shared) m.SummonerId = 0;
            });
        // Through whoever can carry it now: a spawn through an ended output throws instead of spawning nothing.
        // Nobody from current: no daemon. The player given may be the one that can no longer be written to.
        if ((current is null ? player : current()) is not { } spawner) return 0;
        var (home, instance) = (player.Area, player.Instance);
        // A send that throws, also the create's write once the body is admitted, stops the cast before any hit. The
        // caller never learns the id, so the body is taken away here.
        try
        {
            uint id = await Spawn(spawner);
            // Leaving before the create is admitted returns 0 with nothing spawned: a member still there spawns it.
            while (id == 0 && current?.Invoke() is { } next && next != spawner) id = await Spawn(spawner = next);
            if (id == 0) return 0;
            if (spawned is not null) spawnedBody?.Invoke(spawned);
            // Nobody alive to carry the cast on (the opener dead or gone during the spawn): the caller takes the body away.
            if ((current is null ? spawner : current()) is not { } sender) return id;
            var reached = ActionHolders.None;
            double when = 0;
            if (await SendWorldRecord(sender, id, () =>
                {
                    // The epochs are read here, as the action goes out: a member can leave while the send waits.
                    (reached, when) = (new([.. ReachedThrough(sender, id).Select(p => (p, p.ProjectileEpoch))]),
                        AreaTime(sender));
                    return InstanceProtocol.ActionStarted(id, at.X, at.Y, (aim ?? at).X, (aim ?? at).Y, skillId, 0xffff,
                        sender.MonsterOrderFlags);
                }, $"strongbox daemon {daemon}"))
                started?.Invoke(reached, when);
            else Console.WriteLine($"[map-content] strongbox daemon {daemon} start not sent: refused");
            return id;
        }
        catch
        {
            // No lookup here: this may run off the area's frame, and DropDaemon checks the body once it is on it.
            if (spawned is not null) DropDaemon(home, instance, spawnedId, spawned, "daemon start failed");
            throw;
        }
    }

    /// <summary>Who a daemon's action was sent to, each with its <see cref="Player.ProjectileEpoch"/> then. An area
    /// change reloads the client, which drops the action: a member who left and came back no longer holds it.
    /// The epoch advances when a move starts, so a member whose move then failed is dropped too, as their projectiles
    /// are.</summary>
    sealed class ActionHolders((Player To, int Epoch)[] sent)
    {
        public static readonly ActionHolders None = new([]);

        /// <summary>Those who still hold the action.</summary>
        public IEnumerable<Player> Holding() => sent.Where(s => s.To.ProjectileEpoch == s.Epoch).Select(s => s.To);

        // Asked per player at every strike and leg step, so it allocates nothing.
        public bool Holds(Player player)
        {
            foreach (var (to, epoch) in sent)
                if (ReferenceEquals(to, player) && to.ProjectileEpoch == epoch) return true;
            return false;
        }

        /// <summary>Whether one of those who still hold the action passes <paramref name="test"/>.</summary>
        public bool Any(Func<Player, bool> test)
        {
            foreach (var (to, epoch) in sent)
                if (to.ProjectileEpoch == epoch && test(to)) return true;
            return false;
        }

        /// <summary>These holders narrowed to <paramref name="players"/>.</summary>
        public ActionHolders Only(ICollection<Player> players) => new([.. sent.Where(s => players.Contains(s.To))]);
    }

    /// <summary>Whether a cast can go through this player: not on the way out of the area, and its connection still written
    /// to. A connection's output ends before the player counts as Closed.</summary>
    static bool CanCarry(Player player) => !player.LeavingArea && !Program.OutputEnded(player);

    /// <summary>Who the daemon's action sent through <paramref name="sender"/> at this moment reaches: in the area's frame,
    /// every member there who can read it in the frame that takes it (AreaFrames.Writes); otherwise the sender alone.</summary>
    static Player[] ReachedThrough(Player sender, uint id) => sender.Area.Owned && sender.Connection.WorldOutput.Started
        ? [.. Members(sender).Where(p => ReferenceEquals(p.Area, sender.Area) && p.Connection.PlayerSent
            && sender.Frames.Writes(p, id))]
        : [sender];

    /// <summary>A monster's action draws no projectile without a count on the record (as with mortars, Monsters.cs), so
    /// the daemon's carries the number of weapons of one spiral; the client draws its mirror by itself.</summary>
    static void AddThrownWeaponCount(Dictionary<uint, int> stats)
    {
        int extras = stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles);
        int count = Game.VaalSpectralThrowMirrored(stats, Math.Clamp(extras, 0, MaxVaalThrownWeaponExtras)).Length;
        if (count == 0) return;
        stats[Stat.TotalNumberOfProjectilesToFire] = count;
        stats[Stat.VirtualTotalNumberOfProjectiles] = count;
    }

    // The trigger daemon's id is the client row's own, the trailing underscore included.
    const string VaalFissureTriggerDaemon = "Metadata/Monsters/Daemon/ChestDaemonVaalTriggerVolcanicFissure_";
    const string VaalFissureUseDaemon = "Metadata/Monsters/Daemon/ChestDaemonVaalUseVolcanicFissure";
    const string VaalFissureMortar = "Metadata/Projectiles/VolcanicSlamMortar";

    /// <summary>Bounds on the chest skill's own counts (it has 5 more legs and 9 + 2 projectiles), for an
    /// override.</summary>
    const int MaxVaalFissureRepeats = 16, MaxVaalFissureProjectiles = 64;

    /// <summary>How far an eruption's molten projectiles land, as the player's Vaal Volcanic Fissure aims
    /// them.</summary>
    const int VaalFissureMortarCells = 20;

    /// <summary>How long after the action's contact the first leg is sent: the update only reaches a client that has
    /// passed its own contact, which then waits at least 0.4 s for it (3.29.3c).</summary>
    const double VaalFissureFirstLegDelay = .1;

    /// <summary>The first leg's end: toward the caster, else some walkable way; the box's cell when there is
    /// none.</summary>
    static (int X, int Y) VaalFissureAim(Player player, (int X, int Y) at, Func<uint, int> get)
    {
        var end = SnakingFissureEnd(player, at, player.Walk.Position(AreaTime(player)));
        return end != at ? end : SnakingFissureFallback(player, at, SkillArea.Radius(14, get, spell: false));
    }

    /// <summary>The daemon's Vaal Volcanic Fissure: a fissure along the ground (body and eruption radii, speed,
    /// continuation and range as the Snaking Fissure's), one hit per leg on each target, then its molten projectiles at
    /// each eruption. The next leg goes to the nearest player within range that the last eruption did not catch, a hit
    /// would not pass over and no wall cuts off, else some other way. The set 2 stats give the extra projectiles; both
    /// parts take the skill's one damage multiplier and fire conversion, as the player's gem does. Walls stop the legs,
    /// the eruptions and the molten projectiles' blasts. The legs are sent to those <paramref name="saw"/> holds (sent
    /// the action, and no area move started since). A leg's hits, its eruption and the search for the next leg take
    /// only those its update was sent to; a first leg with no way needs none, as the client erupts at the box by
    /// itself. The molten projectiles go to every member in the area: the server draws them.</summary>
    static async Task VaalFissure(Func<Player?> runner, Func<bool> live, ActionHolders saw, SkillCatalog catalog,
        MonsterCatalog.Variety variety, int row, ushort skillId, ushort actionHash, uint shown, SpawnedMonster body,
        (int X, int Y) start, (int X, int Y) end, Func<uint, int> get, CancellationToken stopping)
    {
        if (runner() is not { } first || catalog.Projectile(VaalFissureMortar) is not { } mortar) return;
        var own = BossKits.ApplyNativeConversion(BossKits.AttackFor(first, variety, (byte)body.Level,
            row, skillId), body.Level);
        if (own.Damage.IsZero) return;
        int width = SkillArea.Radius(10, get, spell: false);
        int blast = SkillArea.Radius(14, get, spell: false);
        double speed = SnakingFissureSpeed * Math.Max(.01, 1 + get(Stat.VolcanicFissureSpeedPlusPct) / 100d);
        int repeats = Math.Clamp(get(Stat.VaalVolcanicFissureCrackRepeatCount), 0, MaxVaalFissureRepeats);
        int extra = catalog.FindByRow(skillId, row, Math.Clamp(AreaLevel(first), 1, 100), [])?.ExtraStatSets?
            .SelectMany(set => set.Item2).Where(stat => stat.Item1 == Stat.NumberOfAdditionalProjectiles)
            .Sum(stat => stat.Item2) ?? 0;
        int count = Math.Clamp(get(Stat.BaseNumberOfProjectiles) + extra, 0, MaxVaalFissureProjectiles);
        var shot = new SkillCatalog.MonsterProjectileInfo(mortar.Id, mortar.Speed, true,
            catalog.ProjectileContactCells(mortar.Id) ?? 2)
        {
            Count = count, SpreadRadians = Math.Tau,
            AreaRadius = SkillArea.Radius(SkillArea.BaseRadius(VaalVolcanicFissureEffect, get), get, spell: false),
        };
        var molten = own with { Ranged = true, Projectile = shot, Ground = null, ReleaseEffect = row };
        // Walls stop the fissure and its eruption, as they stop the Snaking Fissure. The grid is the box's area's, read
        // once: a runner may be elsewhere by the time a delayed hit asks.
        var sight = first.Layout.Sight;
        bool Visible((int X, int Y) from, (int X, int Y) target) =>
            sight is null || !ClientPathfinder.LineBelow(from, target, sight, 1);
        // A molten projectile's blast takes the same rule. One that met a wall sits at its face, which can round into
        // the wall: the test starts at the first open cell back along its flight. With none within 3 cells it reaches
        // nobody: LineBelow tests the cell it starts from, so a blocked start sees nothing.
        bool BlastSees(ProjectileDamage blast, ProjectileVector target)
        {
            if (sight is null) return true;
            var from = blast.Position;
            for (int half = 0; half < 6 && sight(Cell(from).X, Cell(from).Y) < 1; half++)
                from += blast.Projectile.Direction * -.5;
            return Visible(Cell(from), Cell(target));
        }
        bool logged = false, hitFailed = false, updateFailed = false;

        // Gives the holders the update was sent to: one whose send was refused or threw has no such leg.
        async Task<ActionHolders> Update(Player from, IReadOnlyList<(int X, int Y)> path, double length)
        {
            List<Player> reached = [];
            foreach (var p in Members(from).Where(saw.Holds).ToArray())
            {
                // ViewOf keeps the record to this player in an area frame, which would write it to every member.
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = p;
                try
                {
                    // Built for each: the writer encrypts its buffer in place.
                    if (await SendWorldRecord(p, shown, () => InstanceProtocol.ActionUpdate(shown, actionHash, skillId,
                            0xffff, SnakingFissureUpdate(path, length), detachId: SnakingFissureDetachId),
                            still: () => live() && saw.Holds(p)))
                        reached.Add(p);
                    else
                    {
                        // Every leg asks each member: one line for the cast.
                        if (!updateFailed)
                            Console.WriteLine("[map-content] strongbox daemon ChestVaalVolcanicFissure update to " +
                                $"{p.Id} not sent: refused");
                        updateFailed = true;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    if (!updateFailed)
                        Console.WriteLine("[map-content] strongbox daemon ChestVaalVolcanicFissure update to " +
                            $"{p.Id} failed: {ex.GetType().Name}: {ex.Message}");
                    updateFailed = true;
                }
                finally { Program.ViewOf.Value = previousView; }
            }
            return saw.Only(reached);
        }

        // One hit per leg on each target: the leg's path and its eruption share the contacts.
        async Task Hit(ActionHolders holders, Player member, HashSet<uint> contacted, double radius,
            Func<(int X, int Y), bool> inside)
        {
            var instance = member.Instance;
            foreach (var p in Members(member).Where(holders.Holds).ToArray())
            {
                try
                {
                    await ArenaHazards.Hit(p, shown, body, own with { AreaRadius = radius }, inside,
                        () => live() && holders.Holds(p) && runner() is { } r && ReferenceEquals(r.Instance, instance),
                        1, actorSource: true,
                        affectsMinions: true, contact: contacted.Add);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    // The sweep asks at every step: one line for the cast.
                    if (!hitFailed)
                        Console.WriteLine("[map-content] strongbox daemon ChestVaalVolcanicFissure hit on " +
                            $"{p.Id} failed: {ex.GetType().Name}: {ex.Message}");
                    hitFailed = true;
                }
            }
        }

        if (runner() is { } opening) await AreaDelay(opening, VaalFissureFirstLegDelay, stopping);
        for (int leg = 0; leg <= repeats; leg++)
        {
            if (runner() is not { } view || !live()) return;
            // No walkable way: a count of zero finishes the client's action. The first leg still hits and erupts at the
            // box, where the client erupted at its contact, and nothing follows it.
            bool boxed = end == start;
            if (boxed)
            {
                await Update(view, [], 0);
                if (leg != 0) break;
            }
            var points = SnakingFissurePath(view, start, end);
            if (points.Count < 2) return;
            if (GameServer.Core.Diagnostics.ServerTrace.Combat)
                Console.WriteLine($"[map-content] vaal fissure leg {leg} from ({start.X},{start.Y}) " +
                    $"to ({end.X},{end.Y})");
            // Every leg with a way is sent, so the client draws the path the server hits along (see Show), and the leg
            // is for those it was sent to.
            var holders = saw;
            if (!boxed)
            {
                double length = 0;
                for (int i = 1; i < points.Count; i++) length += Distance(points[i - 1], points[i]);
                holders = await Update(view, points, length);
            }

            var contacted = new HashSet<uint>();
            // Sending a leg can wait, and the runner may have changed meanwhile.
            if (runner() is not { } drawn) return;
            double scheduled = AreaTime(drawn);
            for (int segment = 1; segment < points.Count; segment++)
            {
                var (from, to) = (points[segment - 1], points[segment]);
                var previous = from;
                double seconds = Distance(from, to) / speed;
                int steps = Math.Max(1, (int)Math.Ceiling(seconds * 1_000 / FrameMs));
                for (int step = 1; step <= steps; step++)
                {
                    if (runner() is not { } waiting) return;
                    double fraction = step / (double)steps;
                    double wait = scheduled + seconds * fraction - AreaTime(waiting);
                    if (wait > 0) await AreaDelay(waiting, wait, stopping);
                    if (!live() || runner() is not { } current) return;
                    var next = ((int)Math.Round(from.X + (to.X - from.X) * fraction),
                        (int)Math.Round(from.Y + (to.Y - from.Y) * fraction));
                    var last = previous;
                    await Hit(holders, current, contacted, width, spot => (last == next ? Distance(spot, next) <= width
                        : double.IsFinite(VolcanicFissureSweep.ContactDistance(last, next, spot, width)))
                        && Visible(next, spot));
                    previous = next;
                }
                scheduled += seconds;
            }

            if (!live() || runner() is not { } striker) return;
            var erupted = end;
            // Where each stands is read before the eruption's hits wait on their sends.
            var standing = PlayersNear(striker, erupted, blast)
                .Where(p => Visible(erupted, p.Walk.Position(AreaTime(p)))).Select(p => p.Id).ToArray();
            await Hit(holders, striker, contacted, blast,
                spot => Distance(spot, erupted) <= blast && Visible(erupted, spot));
            // Who the eruption caught is fixed now, as for the Snaking Fissure: walking out during the pause changes
            // nothing. `contacted` is this leg's alone, shared by its sweep and eruption (one hit per leg), so one the
            // sweep hit who stands in the eruption counts as caught.
            var caught = standing.Where(contacted.Contains).ToHashSet();
            // The eruption's hits wait on sends: the cast may have stopped meanwhile.
            if (count > 0 && live() && runner() is { } thrower)
            {
                var heading = new ProjectileVector(end.X - start.X, end.Y - start.Y);
                heading = heading.Length > 0 ? heading.Unit : new(1, 0);
                if (GameServer.Core.Diagnostics.ServerTrace.Combat)
                    Console.WriteLine($"[map-content] vaal fissure eruption {leg} at ({end.X},{end.Y}) " +
                        $"radius {blast}, " +
                        $"{count} molten projectiles radius {shot.AreaRadius}");
                var angles = RandomVolleyAngles(MonsterActionSequence, count, shown,
                    heading * VaalFissureMortarCells, (uint)leg);
                // One line for the cast: a release line per eruption and player would bury the log.
                if (!logged)
                    Console.WriteLine("[map-content] strongbox daemon ChestVaalVolcanicFissure: each eruption " +
                        "releases " +
                        $"{count} {mortar.Id}, the first from ({end.X},{end.Y})");
                logged = true;
                // Each member's session draws and tests its own copy of the same volley.
                ReleaseMercenaryProjectiles(thrower, [.. Members(thrower)], shown, body, molten, shot,
                    null, end, heading,
                    MonsterActionSequence, use => use with
                    {
                        Aim = use.Origin + heading * VaalFissureMortarCells,
                        Profile = use.Profile with
                        { Range = VaalFissureMortarCells, NativeVolley = new() { Angles = angles } },
                        Payload = ((HostileProjectileOffense)use.Payload!) with { AreaSight = BlastSees },
                    }, aimCells: VaalFissureMortarCells, logRelease: false);
            }
            if (leg == repeats || boxed) break;

            if (runner() is not { } resting) return;
            await AreaDelay(resting, SnakingFissureContinuation, stopping);
            if (!live() || runner() is not { } seeker) return;
            start = end;
            // A player a hit would pass over (ArenaHazards.Hit) is not sought, as the vortex does not seek one.
            end = PlayersNear(seeker, erupted, SnakingFissureRange)
                .Where(p => holders.Holds(p) && !p.Closed && !p.LeavingArea && p.PendingTransfer is null && !p.Paused
                    && !InGracePeriod(p))
                .Select(p => (p.Id, At: p.Walk.Position(AreaTime(p))))
                .Where(t => !caught.Contains(t.Id) && t.At != erupted
                    && SnakingFissureEnd(seeker, erupted, t.At) == t.At)
                .OrderBy(t => Distance(erupted, t.At)).ThenBy(t => t.Id)
                .Select(t => t.At).FirstOrDefault(erupted);
            if (end == start) end = SnakingFissureFallback(seeker, start, blast);
        }
        // The daemon stays while the last eruption's projectiles fly: their hits name it.
        if (runner() is { } remaining)
            await AreaDelay(remaining, 2.0 * VaalFissureMortarCells
                / Math.Max(1.0, ProjectileSpeed.CellsPerSecond(mortar.Speed, _ => 0, get)), stopping);
    }

    /// <summary>Ends the daemon's cast (see <see cref="Run"/>): the client plays the wind-up for the action's length,
    /// then the skill's effect.</summary>
    static async Task EndAction(Player player, uint id)
    {
        if (id == 0) return;
        await SendWorldRecord(player, id, InstanceProtocol.ActionEnded(id), "strongbox daemon cast ends");
    }

    /// <summary>Takes back the origin that a daemon which is not shared left with the player who spawned it
    /// (<see cref="SpawnedMonster.OriginOwner"/>): kept, that player's <c>LeaveArea</c> would go on sending its removal.
    /// Only an entry of the daemon's own variety is taken.</summary>
    static void ForgetDaemonOrigin(uint id, SpawnedMonster body)
    {
        if (body.OriginOwner is { } owner && owner.MinionOrigins.TryGetValue(id, out var origin) && origin.Row == body.Variety?.Row)
            owner.MinionOrigins.TryRemove(new(id, origin));
    }

    /// <summary>Takes a daemon away without needing a player to send through: off the area's monsters and its origins, and
    /// off every client through the area's shared delta. Off the area's frame the body waits for the frame, as the
    /// ambushes' clean-up does; its spawner's origin goes at once, also when something else has taken the body
    /// already.</summary>
    internal static void DropDaemon(GameArea area, InstanceState? instance, uint id, SpawnedMonster body, string log)
    {
        ForgetDaemonOrigin(id, body);
        long generation = area.DriverGeneration;
        void Drop(GameArea world)
        {
            if (!ReferenceEquals(world.Monsters.GetValueOrDefault(id), body)) return;
            body.Dead = true; body.Life = 0; body.ActionGeneration++;
            world.Monsters.Remove(id);
            instance?.World.MonsterOrigins.TryRemove(id, out _);
            // A returning viewer may have joined from this same body before deferred cleanup
            // ran. Across a driver restart retire only copies that the new driver presented.
            if (world.Owned)
                world.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id), log,
                    publishedOnly: generation != world.DriverGeneration);
        }
        if (generation != 0 && !area.Owned) area.Defer(Drop);
        else Drop(area);
    }

    static IEnumerable<Player> PlayersNear(Player player, (int X, int Y) at, double radius) => Members(player)
        .Where(c => c.Connection.PlayerSent && c.PlayerLife > 0 && Distance(c.Walk.Position(AreaTime(c)), at) <= radius);

    /// <summary>The Blade Vortex daemon's spot: toward the nearest living player within the seek range at the
    /// seek speed, so the vortex walks into its target like the player's own Vaal Blade Vortex does. As there, the spot
    /// keeps its fraction of a cell between ticks: rounding each step to a cell would change the speed. A player the
    /// hit would pass over (<c>ArenaHazards.Hit</c>: in the Grace Period, paused, on the way out) is not sought.</summary>
    static ProjectileVector SeekVortexSpot(Player source, ProjectileVector pos, double stepSeconds, double seekRange, double seekSpeed)
    {
        double bestDist = double.MaxValue;
        var next = pos;
        var session = ProjectilesFor(source);
        foreach (var p in Members(source).Where(c => c.Connection.PlayerSent && c.PlayerLife > 0
            && c.PendingTransfer is null && !c.Paused && !InGracePeriod(c)))
        {
            var spot = p.Walk.Position(AreaTime(p));
            var aim = new ProjectileVector(spot.X, spot.Y);
            var direction = aim - pos;
            double length = direction.Length;
            if (length > seekRange || length >= bestDist) continue;
            if (session.TraceTerrain(pos, aim) is not null) continue;
            double move = Math.Min(length, seekSpeed * stepSeconds);
            var step = length == 0 ? pos : TryStepVaalBladeVortex(source, session, pos, direction.Unit, move);
            if (step is not { } chosen) continue;
            bestDist = length;
            next = chosen;
        }
        return next;
    }

    static (int X, int Y) Cell(ProjectileVector at) => ((int)Math.Round(at.X), (int)Math.Round(at.Y));

    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>A spell hit on the players within the radius, through the player's own defences (as a shrine's spell).
    /// With <paramref name="only"/>, on those among them it accepts, asked as each one's turn comes.</summary>
    static async Task HitPlayers(Player source, (int X, int Y) at, double radius, DamageType type, DamagePacket packet,
        Func<Player, bool>? only = null)
    {
        // Read once: the source can leave between two hits, and the others are still where they were.
        var instance = source.Instance;
        foreach (var player in PlayersNear(source, at, radius).ToArray())
        {
            if (only is not null && !only(player)) continue;
            try { await HitPlayer(instance, player, type, packet); }
            catch (Exception ex) when (ex is not OperationCanceledException || !(CombatLifetime?.Stopping ?? default).IsCancellationRequested)
            { Console.WriteLine($"[map-content] strongbox daemon hit on {player.Id} failed: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    static async Task HitPlayer(InstanceState? instance, Player player, DamageType type, DamagePacket packet)
    {
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        int amount = (int)Math.Clamp(packet.Roll(AreaRng(player)).MinTotal, 0, int.MaxValue);
        if (amount <= 0 || player.Immune || InGracePeriod(player) || !TrySyntheticEnemyHit(player, type, amount, block: true, spell: true, suppress: true, out var hit, source: null, areaHit: true)) return;
        if (hit.Damage > 0)
        {
            var stats = CharacterPlayerStats(player);
            ApplyPlayerAilmentsLocked(player, DamagePacket.Of(type, amount, amount), hit.Taken,
                false, hit.Blocked, AreaTime(player), stats);
        }
        await SendWorldRecord(player, player.Id, PlayerLifeUpdate(player), "strongbox daemon hit");
        await SendPlayerEnergyShield(player);
        if (hit.Mana != hit.ManaBefore) await SendPlayerMana(player, "strongbox daemon mana");
        if (player.PlayerLife > 0) await SendRage(player);
        if (player.PlayerLife == 0) await PlayerDied(player, "death from a strongbox daemon");
    }

    static void Ailment(Player source, (int X, int Y) at, double radius, PlayerElementalAilments.Kind kind, double magnitude, double seconds)
    {
        foreach (var player in PlayersNear(source, at, radius).ToArray())
        {
            try
            {
                if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Immune || InGracePeriod(player)) continue;
                double duration, after;
                using (ProjectileMutation(player, advance: false))
                {
                    if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Immune || InGracePeriod(player)) continue;
                    var stats = CharacterPlayerStats(player);
                    double now = AreaTime(player);
                    var defences = PlayerElementalDefencesAt(player, now, stats.GetValueOrDefault);
                    duration = seconds * LetheShadeAilmentDuration(stats.GetValueOrDefault);
                    ApplyPlayerAilmentsLocked(player, now, a => a.Inflict(kind, magnitude, duration, now, defences, player.IncomingHitRandom));
                    after = player.ElementalAilments.Magnitude(kind, now);
                }
                Console.WriteLine($"[map-content] strongbox daemon {kind} {magnitude:0.#} for {duration:0.#} s on {CharacterName(player)}: " +
                    (after > 0 ? $"active ({after:0.#})" : "avoided or immune"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !(CombatLifetime?.Stopping ?? default).IsCancellationRequested)
            { Console.WriteLine($"[map-content] strongbox daemon {kind} on {player.Id} failed: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    /// <summary>One of the daemon's curses on the players near the box: routed through <see cref="Game.AddPlayerDebuff"/>
    /// so it deduplicates with monster, pillar, Harbinger, and map curses and respects area time and curse immunity.</summary>
    static async Task Curse(Player source, (int X, int Y) at, double radius, (string Name, ushort Buff) curse,
        Dictionary<uint, int> skillStats, double seconds)
    {
        foreach (var player in PlayersNear(source, at, radius).ToArray())
        {
            try
            {
                if (player.Immune || InGracePeriod(player)) continue;
                double casterMore = Math.Max(0, 1 + skillStats.GetValueOrDefault(Stat.CurseEffectPlusPctFinalVsPlayers) / 100d);
                var stats = skillStats.Where(p => CurseOnPlayerStats.Contains(Stats.Name(p.Key) ?? ""))
                    .ToDictionary(p => p.Key, p => p.Value);
                if (Stats.Key("you_are_cursed_with_" + curse.Name) is uint flag) stats[flag] = 1;
                await AddPlayerDebuff(player, curse.Buff, 0, stats, seconds, endsOnDeath: false, casterMore: casterMore);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !(CombatLifetime?.Stopping ?? default).IsCancellationRequested)
            { Console.WriteLine($"[map-content] strongbox daemon {curse.Name} curse on {player.Id} failed: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    /// <summary>Every corpse near the box explodes (and is consumed): each an area hit around it. The art is the official
    /// one: MiscAnimated <c>StrongboxExplosion</c> (Metadata/Effects/Spells/monsters_effects/strongbox_explode/rig.ao),
    /// whose one-shot "animate" clip carries <c>Audio/…/Chests/Strongbox/NewStrongBoxExplode.ogg</c> — the box's own
    /// explosion sound.</summary>
    sealed record CorpseExplosion(int Radius, DamagePacket Damage, double Interval, double Next);

    // One scan per cast interval across the party, with a final pass for the last guard before rewards.
    static async Task TickCorpseExplosion(Player player, Area area, Box box, bool finished)
    {
        if (!area.Explosions.TryGetValue(box.Index, out var pending) || pending.Cycle != box.Cycle) return;
        var spell = pending.Spell;
        double now = AreaTime(player);
        if (!finished && now < spell.Next) return;
        if (finished) area.Explosions.Remove(box.Index);
        else area.Explosions[box.Index] = (box.Cycle, spell with { Next = now + spell.Interval });
        await ExplodeCorpses(player, (box.X, box.Y), spell.Radius, spell.Damage);
    }

    static async Task ExplodeCorpses(Player player, (int X, int Y) at, int radius, DamagePacket damage)
    {
        var corpses = new List<(uint Id, (int X, int Y) At, bool Remove)>();
        double now = AreaTime(player);
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (!m.Hostile || !m.Dead || m.CorpseConsumed || m.Ailments.Shattered || Game.IsSpectreCorpse(m)) continue;
            var spot = m.Walk.Position(now);
            if (Distance(spot, at) > radius) continue;
            m.CorpseConsumed = true;
            corpses.Add((id, spot, !m.CreatedAsCorpse));
        }
        if (corpses.Count == 0) return;
        Console.WriteLine($"[map-content] strongbox corpse explosion: {corpses.Count} corpse(s) within {radius} cells of ({at.X}, {at.Y})");
        var instance = player.Instance;
        var world = player.Area;
        foreach (var (id, spot, remove) in corpses)
        {
            // The sends and hits before this one can outlast the player: a peer still there carries on.
            if (remove) await RemoveEffect(LiveAreaPlayer(player, instance), world, id);
            if (LiveAreaPlayer(player, instance) is not { } viewer) continue;
            _ = ShowArt(viewer, spot, StrongboxExplodeAo, 1.5, playClip: true);
            await HitPlayers(viewer, spot, radius, DamageType.Fire, damage);
        }
    }

    /// <summary>The monsters that died near the box rise again with Onslaught (20% more attack, cast and movement speed),
    /// as the box's guards: its loot waits for them too.</summary>
    static async Task Revive(Player player, Area area, Box box, int radius, CancellationToken stopping)
    {
        var instance = player.Instance;
        var world = player.Area;
        var dead = new List<(uint Id, MonsterCatalog.Variety Variety, byte Level, MonsterRarity Rarity,
            MonsterModSet Mods, (int X, int Y) At, bool Remove)>();
        double now = AreaTime(player);
        foreach (var (id, m) in world.Monsters)
            if (m.Hostile && m.Dead && !m.CorpseConsumed && !m.Ailments.Shattered && !Game.IsSpectreCorpse(m) && m.Variety is { } variety
                && Distance(m.Walk.Position(now), (box.X, box.Y)) <= radius * 2)
            {
                m.CorpseConsumed = true;
                dead.Add((id, variety, (byte)m.Level, m.Rarity, m.Mods, m.Walk.Position(now), !m.CreatedAsCorpse));
            }
        if (dead.Count == 0) return;
        var onslaught = new MonsterModSet([], [], new MonsterModEffects(new Dictionary<uint, int>
        {
            [Stat.AttackSpeedPlusPct] = 20, [Stat.CastSpeedPlusPct] = 20, [Stat.BaseMovementVelocityPlusPct] = 20,
        }));
        var risen = new List<uint>();
        using (HoldMonstersRemaining(player))
        {
            foreach (var (id, variety, level, rarity, mods, at, remove) in dead)
            {
                // The sends and spawns before this one can outlast the player: a peer still there carries on.
                if (remove) await RemoveEffect(LiveAreaPlayer(player, instance), world, id);
                if (stopping.IsCancellationRequested || LiveAreaPlayer(player, instance) is not { } reviver) break;
                // Rebuild native modifiers from the corpse's affix rolls before applying the box's Onslaught.
                uint again = await ReviveMonster(reviver, variety, level, rarity, at, mods, onslaught, bulk: true);
                // Leaving before the create is admitted returns 0 with nothing spawned: the next peer raises that corpse.
                while (again == 0 && !stopping.IsCancellationRequested
                    && !ReferenceEquals(LiveAreaPlayer(reviver, instance), reviver)
                    && LiveAreaPlayer(player, instance) is { } peer)
                    again = await ReviveMonster(reviver = peer, variety, level, rarity, at, mods, onslaught, bulk: true);
                if (again != 0) risen.Add(again);
            }
        }
        if (risen.Count > 0 && LiveAreaPlayer(player, instance) is { } counter) await SendRemainingMonsters(counter);
        await area.Gate.WaitAsync();
        try
        {
            if (area.Boxes is { } boxes && boxes[box.Index] is { Phase: 1 } current && current.Id == box.Id)
            {
                lock (current.Guards) current.Guards.AddRange(risen);
                // Saved even with nobody left, so a guard that rose stays the box's (a player's instance never changes).
                Keep(LiveAreaPlayer(player, instance) ?? player, area);
            }
        }
        finally { area.Gate.Release(); }
        Console.WriteLine($"[map-content] strongbox 0x{box.Id:x}: {risen.Count} monster(s) revived with Onslaught");
    }

    /// <summary>Deshret's sandstorms: its summon skill's waves of sandstorms, each physical ground around a spot near the
    /// box for the sandstorm's own skill duration; the damage is the sandstorm monster's skill's per-minute damage.</summary>
    static async Task Sandstorms(Func<Player?> runner, Area area, Box box, SkillCatalog catalog, int row, Random random, CancellationToken stopping)
    {
        if (runner() is not { } first) return;
        int level = AreaLevel(first);
        if (catalog.MonsterSummon(row, level) is not { } summon || Monsters.Find(summon.Variety.ToString()) is not { } storm) return;
        var stats = catalog.EffectStats(row, level).ToDictionary(s => s.Item1, s => s.Item2);
        int repeats = Math.Min(stats.GetValueOrDefault(Stat.SkillRepeatCount), MaxSandstormWaves - 1);
        int perWave = Math.Min(summon.Count, MaxSandstormsPerWave);
        int effect = (storm.GrantedEffects ?? []).FirstOrDefault(-1);
        var own = effect < 0 ? new Dictionary<uint, int>() : GolemData.Skill(catalog, effect, level).Stats;
        int Own(uint key) => own.GetValueOrDefault(key);
        var mapMods = DaemonAreaMods(first);
        double dps = Own(Stat.BasePhysicalDamageToDealPerMinute) / 60.0;
        dps = mapMods?.OverTime(dps, DamageType.Physical) ?? dps;
        double seconds = Own(Stat.BaseSkillEffectDuration) is int ms and > 0 ? ms / 1000.0 : 12;
        int radius = Own(Stat.ActiveSkillBaseAreaOfEffectRadius) is int r and > 0 ? r : 12;
        radius = (int)Math.Round(radius * (mapMods?.AreaScaleFactor ?? 1));
        int speed = stats.GetValueOrDefault(Stat.ActiveSkillCastSpeedPlusPctFinal);
        double interval = Math.Max(0.25, catalog.CastMs(row) / 1000.0 / Math.Max(0.05, 1 + speed / 100.0));
        // Each wave asks again: the opener's death or departure ends the cast.
        for (int wave = 0; wave <= repeats && runner() is { } player; wave++)
        {
            for (int i = 0; i < perWave; i++)
            {
                double angle = random.NextDouble() * Math.Tau, d = 6 + random.NextDouble() * 14;
                var spot = player.Layout.Near((box.X + (int)Math.Round(Math.Cos(angle) * d), box.Y + (int)Math.Round(Math.Sin(angle) * d)));
                AddZone(player, area, new(spot, radius, AreaTime(player) + seconds, DamageType.Physical, dps, null, 0),
                    "Metadata/Effects/Spells/ground_effects/sandstorm/ground_rig.ao");
            }
            await AreaDelay(player, interval, stopping);
        }
    }

    /// <summary>An effect object at a spot for a while; <paramref name="playClip"/> starts its first clip, which is what
    /// fires the clip's SoundEvents (an effect created by the server does not play them by itself).</summary>
    static async Task ShowArt(Player player, (int X, int Y) at, string art, double seconds, bool playClip = false, float scale = 1f)
    {
        // A caller resuming after the module's unload creates nothing.
        CancellationToken stopping = CombatLifetime?.Stopping ?? default;
        if (stopping.IsCancellationRequested) return;
        uint id = player.TakeObjectId();
        var shownIn = player.Instance;
        var area = player.Area;
        // The supported world send, callable from a daemon's continuation (the minion output queue is drained on the
        // area's frame).
        _ = SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(at.X, at.Y, art) { Scale = scale }.Blob()), null,
            afterCreation: () => playClip
                ? [InstanceProtocol.EnterWakeZone(id), InstanceProtocol.AnimationUpdate(id, 0, 0, 1)]
                : [InstanceProtocol.EnterWakeZone(id)]);
        await RemoveEffectAfter(player, shownIn, area, id, seconds, stopping);
    }

    /// <summary>Takes an effect object away after <paramref name="seconds"/> of area time, or at once when the module
    /// unloads first: the unload drops the area's timers, so a wait without <paramref name="stopping"/> would never
    /// end and the object would stay.</summary>
    static async Task RemoveEffectAfter(Player player, InstanceState? shownIn, GameArea area, uint id, double seconds,
        CancellationToken stopping)
    {
        try
        {
            await AreaDelay(player, seconds, stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { ArenaHazards.RetireObjects(area, [id]); return; }
        await RemoveEffect(shownIn is null ? null : Survivor(shownIn, player), area, id);
    }

    /// <summary>Takes an effect object away through <paramref name="viewer"/>; with none, or when that send is refused or
    /// throws (the viewer disconnecting, the module unloading), off the area's shared delta.</summary>
    static async Task RemoveEffect(Player? viewer, GameArea area, uint id)
    {
        if (viewer is not null)
        {
            try
            {
                if (await TrySendWorldRemoval(viewer, id, null)) return;
                Console.WriteLine($"[map-content] strongbox effect 0x{id:x} removal on {viewer.Id} refused");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[map-content] strongbox effect 0x{id:x} removal on {viewer.Id} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
        ArenaHazards.RetireObjects(area, [id]);
    }

    /// <summary>An effect object that starts its first clip — what fires its SoundEvents — and is removed after
    /// <paramref name="life"/> seconds. <paramref name="speed"/> times the clip's own timing: a meteor whose art contacts
    /// at 0.5 s played at 0.5/delay lands after the storm's drop delay.</summary>
    static async Task FallingArt(Player player, (int X, int Y) at, string art, double life, float speed = 1)
    {
        CancellationToken stopping = CombatLifetime?.Stopping ?? default;
        if (stopping.IsCancellationRequested) return;
        uint id = player.TakeObjectId();
        var shownIn = player.Instance;
        var area = player.Area;
        await SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(at.X, at.Y, art).Blob()),
            $"{art} at ({at.X}, {at.Y})");
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null);
        await SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 0, speed), null);
        // Not awaited: the caller's hit lands now. It runs in the frame, as SendAfter's work does.
        // The sends can outlast the player's stay: the wait is on the clock of someone still where the art is.
        _ = AreaFrames.Start(() => shownIn is null ? RemoveEffectAfter(player, shownIn, area, id, life, stopping)
            : Survivor(shownIn, player) is { } clock ? RemoveEffectAfter(clock, shownIn, area, id, life, stopping)
            : RemoveEffect(null, area, id));
    }

    static void AddZone(Player player, Area area, Zone zone, string art)
    {
        // The caustic cloud lays its ground after its awaited hit, which an unload can overtake.
        if (CombatLifetime?.Stopping.IsCancellationRequested == true) return;
        uint id = player.TakeObjectId();
        _ = SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(zone.At.X, zone.At.Y, art) { Flags0 = EffectObject.FixedRotation, Scale = Math.Max(1f, zone.Radius / 5f) }.Blob()), null,
            afterCreation: () => [InstanceProtocol.EnterWakeZone(id)]);
        lock (area.Zones) area.Zones.Add(zone with { Art = id, World = player.Area });
    }

    /// <summary>Called from <see cref="Tick"/>: each player's share of the zones' damage over time (an ailment-free degen,
    /// after resistance, through <c>TrapDegenPerSecond</c>), the zones' ailments, and the expired zones' art removed.</summary>
    static async Task TickZones(Player player, Area area)
    {
        double now = AreaTime(player);
        Zone[] zones, expired;
        lock (area.Zones)
        {
            expired = [.. area.Zones.Where(z => z.Until <= now)];
            area.Zones.RemoveAll(z => z.Until <= now);
            zones = [.. area.Zones];
        }
        // Sent outside the lock. The zone is already off the list, so a refused or failed send retires its art.
        foreach (var gone in expired) _ = RemoveEffect(player, gone.World ?? player.Area, gone.Art);
        var share = ZoneShare.GetOrCreateValue(player);
        double at = AreaTime(player);
        var here = player.Walk.Position(at);
        bool alive = player.PlayerLife > 0 && !player.Paused && !InGracePeriod(player);
        var inside = alive ? zones.Where(z => Distance(here, z.At) <= z.Radius).ToArray() : [];
        var contact = GroundContact.None;
        bool burning = false, chilled = false, shocked = false;
        foreach (var zone in inside)
        {
            if (zone.Type == DamageType.Fire && zone.Dps > 0) { contact |= GroundContact.Burning; burning = true; }
            if (zone.Ailment == "chill") { contact |= GroundContact.Chilled; chilled = true; }
            if (zone.Ailment == "shock") { contact |= GroundContact.Shocked; shocked = true; }
        }
        SetGroundContact(player, GroundContactSource.Strongbox, contact);
        if (inside.Length > 0 && UnaffectedByGround(player) is var unaffected)
            inside = [.. inside.Where(z => !(unaffected.Burning && z.Type == DamageType.Fire && z.Dps > 0
                || unaffected.Chilled && z.Ailment == "chill" || unaffected.Shocked && z.Ailment == "shock"))];
        var immune = inside.Length > 0 ? PlayerImmunities(player) : [];
        double burningScale = burning ? BurningGroundEffectFactor(player) : 1;
        Span<double> rates = stackalloc double[5];
        rates.Clear();
        foreach (var zone in inside)
        {
            if (zone.Dps <= 0 || zone.Type != DamageType.Chaos && immune.Contains(zone.Type)) continue;
            double raw = zone.Type == DamageType.Fire ? zone.Dps * burningScale : zone.Dps;
            if (raw <= 0) continue;
            double rate = zone.Type is DamageType.Physical or DamageType.Chaos ? raw
                : DamageModel.Mitigate(raw, DamageTakenResistance(player, zone.Type), MaxResistance(player, zone.Type));
            rates[(int)zone.Type] = Math.Max(rates[(int)zone.Type], rate);
        }
        player.Degens.Set(share, rates[(int)DamageType.Physical], rates[(int)DamageType.Fire], rates[(int)DamageType.Cold],
            rates[(int)DamageType.Lightning], chaos: 0, rawChaos: rates[(int)DamageType.Chaos]);
        share.Dps = player.Degens[share];
        var gameArea = player.Area;
        bool StillLive() => !retired && CurrentGameWork && ReferenceEquals(player.Area, gameArea)
            && !player.Closed && !player.LeavingArea;
        if (!StillLive()) return;
        await SyncHostileGroundBuff(player, share.BurnHolder, BurningGroundBuff, 0,
            burning && burningScale > 0 ? StrongboxBurningGroundStats : null);
        if (!StillLive()) return;
        await SyncHostileGroundBuff(player, share.ChillHolder, ChilledGroundBuff, 0,
            chilled ? StrongboxChilledGroundStats : null);
        if (!StillLive()) return;
        await SyncHostileGroundBuff(player, share.ShockHolder, ShockedGroundBuff, 0,
            shocked ? StrongboxShockedGroundStats : null);
    }

    static readonly IReadOnlyDictionary<uint, int> StrongboxBurningGroundStats =
        new Dictionary<uint, int> { [Stat.IsOnGroundFireBurn] = 1 };
    static readonly IReadOnlyDictionary<uint, int> StrongboxChilledGroundStats =
        new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = 10 };
    static readonly IReadOnlyDictionary<uint, int> StrongboxShockedGroundStats =
        new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = 15 };

    sealed class Exposure
    {
        public double Dps;
        public readonly object BurnHolder = new(), ChillHolder = new(), ShockHolder = new();
    }
    static readonly RuleTable<Player, Exposure> ZoneShare = new();

    /// <summary>The zones end with the module, whose next load knows none of them: their share of each player's degen,
    /// their ground contact and their art go now.</summary>
    static void RetireZones()
    {
        foreach (var (player, _) in ZoneShare)
            if (!player.Closed) LeaveZones(player, unloading: true);
        foreach (var (_, area) in Areas)
        {
            Zone[] zones;
            lock (area.Zones) { zones = [.. area.Zones]; area.Zones.Clear(); }
            foreach (var world in zones.GroupBy(z => z.World))
                if (world.Key is { } held) ArenaHazards.RetireObjects(held, [.. world.Select(z => z.Art)]);
        }
    }

    /// <summary>The zones' share of a leaving player's degen goes with them.</summary>
    static void LeaveZones(Player player, bool unloading = false)
    {
        SetGroundContact(player, GroundContactSource.Strongbox, GroundContact.None);
        if (!ZoneShare.TryGetValue(player, out var share)) return;
        player.Degens[share] = 0;
        share.Dps = 0;
        if (!unloading)
        {
            RetireHeldDebuff(player, share.BurnHolder);
            RetireHeldDebuff(player, share.ChillHolder);
            RetireHeldDebuff(player, share.ShockHolder);
        }
    }
}
