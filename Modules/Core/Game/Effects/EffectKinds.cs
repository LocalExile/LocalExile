/// <summary>The game's own effect kinds for <see cref="EffectRules"/>: what a rule can do, each with its named
/// parameters. A new kind is one entry here (or a mod's <see cref="EffectRules.Register"/>), then any row can use it.</summary>
public static partial class Game
{
    static bool _effectKinds;

    /// <summary>Registers the kinds below, once. EffectRules calls this before it reads its rows.</summary>
    public static void EnsureEffectKinds()
    {
        if (_effectKinds) return;
        _effectKinds = true;

        static bool AllyTarget(string word) => word is "self" or "players_area" or "allies_near";
        static bool AllyOrMinionTarget(string word) => word is "self" or "players_area" or "allies_near" or "minions";
        static bool EnemyTargetWord(string word) => word is "enemy" or "enemies_near" or "enemies_area";
        static bool OriginWord(string word) => word is "self" or "enemy";

        // Onslaught for "seconds": starts it or lengthens it, never shortens the one running (KillOnslaught).
        EffectRules.Register(new("onslaught", ["seconds", "radius"], ["to", "flags", "kinds"], fire =>
        {
            string to = fire.Word("to") ?? "self";
            double seconds = fire.Number("seconds");
            double radius = fire.Number("radius");
            string? flags = fire.Word("flags");
            bool excludeSelf = TargetFlag(flags, "exclude_self");
            bool playersOnly = TargetFlag(flags, "players_only");
            double now = ProjectileWorldTime(fire.Conn);
            foreach (var recipient in ResolvePlayersLocked(fire.Conn, to, radius, excludeSelf, now))
            {
                var onslaught = KillOnslaughtOf(recipient);
                if (recipient.PlayerLife == 0 || !onslaught.Extend(ReferenceEquals(recipient, fire.Conn) ? fire.Now : AreaTime(recipient), seconds)) continue;
                MarkPlayerStats(recipient, PlayerStatStep.Onslaught);
                if (onslaught.PresentationDue) PresentStats(recipient);
            }
            if (to == "minions" || (to == "allies_near" && !playersOnly))
                foreach (var (owner, minion) in ResolveMinionsLocked(fire.Conn, to, ParseTargetKinds(fire.Word("kinds")), radius, playersOnly, now))
                    if (minion.Fighter is { } fighter) GainMinionOnslaughtLocked(owner, fighter, now, seconds);
        }, (parameter, word) => parameter switch
        {
            "to" => AllyOrMinionTarget(word),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["radius"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "self", ["flags"] = "", ["kinds"] = "" },
        });

        // A buff for "seconds", by one of the client's BuffTemplates rows ("template") or by its BuffDefinitions Id
        // with a value per stat ("buff", "values"); "effect" scales its stats (percent, 100 = as given).
        EffectRules.Register(new("buff", ["seconds", "effect", "radius", .. Enumerable.Range(1, BuffValueSlots).Select(i => $"value_{i}")], ["to", "flags"], fire =>
        {
            var spec = BuffFor(fire);
            string to = fire.Word("to") ?? "self";
            double seconds = fire.Number("seconds");
            double effect = fire.Number("effect") / 100;
            double radius = fire.Number("radius");
            bool excludeSelf = TargetFlag(fire.Word("flags"), "exclude_self");
            double now = ProjectileWorldTime(fire.Conn);
            foreach (var recipient in ResolvePlayersLocked(fire.Conn, to, radius, excludeSelf, now))
                GainTimedBuffLocked(recipient, spec, seconds, effect, ReferenceEquals(recipient, fire.Conn) ? fire.Now : AreaTime(recipient));
        }, (parameter, word) => parameter != "to" || AllyTarget(word))
        {
            // value_1 ... value_8: the buff's stat values when they are values (NaN: not given).
            Defaults = new Dictionary<string, double>(Enumerable.Range(1, BuffValueSlots).Select(i => KeyValuePair.Create($"value_{i}", double.NaN))) { ["effect"] = 100, ["radius"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "self", ["flags"] = "" },
            Extra = ["template", "buff", "values"],
            Prepare = BuffSpecOf,
        });

        // Stats the target has while a "worn" rule stands ("stats": stat name to value): for self, item_self, or area.
        // "percent": how much of each listed number is given (100 unless said).
        EffectRules.Register(new("stats", ["percent"], ["to"], _ => { }, (_, word) => word is "self" or "item_self" or "area")
        {
            Defaults = new Dictionary<string, double> { ["percent"] = 100 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "self" },
            Extra = ["stats"],
            Prepare = effect =>
            {
                if (!effect.TryGetProperty("stats", out var listed) || listed.ValueKind != System.Text.Json.JsonValueKind.Object)
                    throw new FormatException("the effect \"stats\" needs \"stats\": stat name to value");
                List<(uint, int)> stats = [];
                foreach (var stat in listed.EnumerateObject())
                    stats.Add((Program.Stats.Key(stat.Name) ?? throw new FormatException($"unknown stat \"{stat.Name}\""), stat.Value.GetInt32()));
                return stats.ToArray();
            },
            Stand = standing =>
            {
                var listed = ((uint, int)[])standing.Data!;
                double percent = standing.Values[0];
                var scaled = percent == 100 ? listed
                    : listed.Select(s => (s.Item1, ActorScale.Saturate((long)Math.Round(s.Item2 * percent / 100, MidpointRounding.AwayFromZero)))).ToArray();
                string to = standing.Word("to") ?? "self";
                if (to == "self")
                {
                    GainStandingStats(standing.Conn, scaled, standing.On);
                    return;
                }
                var dict = new Dictionary<uint, int>(scaled.Length);
                foreach (var (k, v) in scaled)
                    if (v != 0) dict[k] = ActorScale.Saturate((long)dict.GetValueOrDefault(k) + v);
                if (dict.Count == 0) return;
                var set = GrantSets.GetOrCreateValue(standing.Conn);
                string key;
                lock (set) key = $"fx:{standing.Conn.Id}:{++set.Serial}:stats:{standing.Stat}";
                if (to == "item_self" && ResolveItem(standing.Source, null, to) is { } item)
                    SetItemRuleGrant(item.Item, key, dict, standing.On);
                else if (to == "area")
                    SetAreaRuleGrant(standing.Conn.Area, key, dict, () => standing.On() && !standing.Conn.Closed && !standing.Conn.LeavingArea);
            },
            StandOnly = true,
        });

        // A bundle of stats (Bundles.cs) for any actor, item, or the area (Grants.cs).
        EffectRules.Register(new("grant", ["roll", "effect", "radius", "seconds", "own", "count"], ["to", "of", "flags", "kinds"], GrantOnEvent,
            (parameter, word) => parameter switch
            {
                "to" => word is "enemies_area" or "enemies_near" or "enemy" or "self" or "players_area"
                    or "allies_near" or "minions" or "item_self" or "item_target" or "area",
                "of" => OriginWord(word),
                _ => true,
            })
        {
            Defaults = new Dictionary<string, double> { ["roll"] = 100, ["effect"] = 100, ["radius"] = 0, ["seconds"] = 0, ["own"] = 0, ["count"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["of"] = "self", ["flags"] = "", ["kinds"] = "" },
            Extra = ["bundle"],
            Prepare = effect => BundleOf(effect.TryGetProperty("bundle", out var bundle) ? bundle
                : throw new FormatException("the effect \"grant\" needs \"bundle\"")),
            Stand = StandGrant,
        });

        EnsureTriggeredSkills();
        EnsureGiverCarriers();

        // A debuff on enemy / enemies_near / enemies_area for "seconds" (its base duration).
        EffectRules.Register(new("debuff", ["seconds", "amount", "radius", "count"], ["debuff", "to", "of"], fire =>
        {
            var hit = fire.Event as HitLanded;
            var taken = fire.Event as ChargeEvent;
            double now = hit?.At ?? taken?.HitAt ?? ProjectileWorldTime(fire.Conn);
            var enemies = ResolveEnemiesLocked(fire.Conn, fire.Event, fire.Word("to") ?? "enemy",
                fire.Word("of") ?? "self", fire.Number("radius"), fire.Number("count"), now);
            if (enemies.Count == 0) return;
            var (own, skill) = (hit?.PlayerStats ?? taken?.PlayerStats, hit?.SkillStats);
            Func<uint, int> stats = own is not null || skill is not null
                ? key => (own?.GetValueOrDefault(key) ?? 0) + (skill?.GetValueOrDefault(key) ?? 0)
                : StatSourceValues(fire.Conn) is var fallback ? key => fallback.GetValueOrDefault(key) : _ => 0;
            string debuff = fire.Word("debuff") ?? "";
            double seconds = fire.Number("seconds"), amount = fire.Number("amount");
            foreach (var enemy in enemies)
                ApplyNamedDebuffLocked(fire.Conn, enemy.Monster, enemy.Id, debuff, seconds, amount, now, stats);
        }, (parameter, word) => parameter switch
        {
            "debuff" => NamedDebuff(word),
            "to" => EnemyTargetWord(word),
            "of" => OriginWord(word),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["amount"] = 0, ["radius"] = 0, ["count"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "enemy", ["of"] = "self" },
        });

        // A hex on enemy / enemies_near / enemies_area, as a cast of it at gem "level" would put it.
        EffectRules.Register(new("curse", ["level", "refresh_after", "radius", "count"], ["curse", "ignore", "to", "of"], fire =>
        {
            bool unlimited = EffectLimits.Ignores(fire, EffectLimits.CurseLimit);
            var hit = fire.Event as HitLanded;
            var taken = fire.Event as ChargeEvent;
            double now = hit?.At ?? taken?.HitAt ?? ProjectileWorldTime(fire.Conn);
            var enemies = ResolveEnemiesLocked(fire.Conn, fire.Event, fire.Word("to") ?? "enemy",
                fire.Word("of") ?? "self", fire.Number("radius"), fire.Number("count"), now);
            if (enemies.Count == 0) return;
            var stats = hit?.PlayerStats ?? taken?.PlayerStats ?? StatSourceValues(fire.Conn);
            int level = (int)Math.Round(fire.Number("level"));
            double refresh = fire.Number("refresh_after");
            string? curseName = fire.Word("curse");
            var rng = AreaRng(fire.Conn);
            foreach (var enemy in enemies)
            {
                string hex = HexNamed(curseName, rng);
                CurseOnHitLocked(fire.Conn, enemy.Monster, hex, level, stats, now, refresh, unlimited);
            }
        }, (parameter, word) => parameter switch
        {
            "to" => EnemyTargetWord(word),
            "of" => OriginWord(word),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["level"] = 1, ["refresh_after"] = 1, ["radius"] = 0, ["count"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["ignore"] = "", ["to"] = "enemy", ["of"] = "self" },
        });

        // An ailment without damage on enemy / enemies_near / enemies_area.
        EffectRules.Register(new("ailment", ["seconds", "amount", "radius", "count"], ["ailment", "to", "of"], fire =>
        {
            var hit = fire.Event as HitLanded;
            var taken = fire.Event as ChargeEvent;
            double now = hit?.At ?? taken?.HitAt ?? ProjectileWorldTime(fire.Conn);
            var enemies = ResolveEnemiesLocked(fire.Conn, fire.Event, fire.Word("to") ?? "enemy",
                fire.Word("of") ?? "self", fire.Number("radius"), fire.Number("count"), now);
            if (enemies.Count == 0) return;
            var stats = hit?.PlayerStats ?? taken?.PlayerStats ?? StatSourceValues(fire.Conn);
            string ailment = fire.Word("ailment") ?? "";
            double seconds = fire.Number("seconds"), amount = fire.Number("amount");
            foreach (var enemy in enemies)
                AilmentOnAttackerLocked(fire.Conn, enemy.Monster, ailment, seconds, amount, key => stats.GetValueOrDefault(key), now);
        }, (parameter, word) => parameter switch
        {
            "ailment" => AttackerAilment(word),
            "to" => EnemyTargetWord(word),
            "of" => OriginWord(word),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["seconds"] = 4, ["amount"] = 0, ["radius"] = 0, ["count"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "enemy", ["of"] = "self" },
        });

        // An ailment taken off self / players_area / allies_near at once.
        EffectRules.Register(new("remove", ["seconds", "radius"], ["what", "to", "flags"], fire =>
        {
            string what = fire.Word("what") ?? "";
            double seconds = fire.Number("seconds");
            double radius = fire.Number("radius");
            bool excludeSelf = TargetFlag(fire.Word("flags"), "exclude_self");
            double now = ProjectileWorldTime(fire.Conn);
            foreach (var recipient in ResolvePlayersLocked(fire.Conn, fire.Word("to") ?? "self", radius, excludeSelf, now))
                RemoveByRuleLocked(recipient, what, seconds, ReferenceEquals(recipient, fire.Conn) ? fire.Now : AreaTime(recipient));
        }, (parameter, word) => parameter switch
        {
            "what" => word is "bleeding" or "poison" or "chill_freeze" or "ignite" or "shock" or "corrupted_blood" or "elemental" or "ailments",
            "to" => AllyTarget(word),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["seconds"] = 0, ["radius"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "self", ["flags"] = "" },
        });

        // Direct damage dealt to enemy / enemies_near / enemies_area.
        EffectRules.Register(new("damage", ["minimum", "maximum", "percent_of_physical_taken", "radius", "count"], ["type", "to", "of"], fire =>
        {
            if (!Enum.TryParse<GameServer.Core.World.DamageType>(fire.Word("type"), true, out var type)) return;
            var hit = fire.Event as HitLanded;
            var taken = fire.Event as ChargeEvent;
            double now = hit?.At ?? taken?.HitAt ?? ProjectileWorldTime(fire.Conn);
            var enemies = ResolveEnemiesLocked(fire.Conn, fire.Event, fire.Word("to") ?? "enemy",
                fire.Word("of") ?? "self", fire.Number("radius"), fire.Number("count"), now);
            if (enemies.Count == 0) return;
            double low = fire.Number("minimum"), high = fire.Number("maximum");
            double physTaken = taken?.PhysicalTaken ?? 0;
            double pct = fire.Number("percent_of_physical_taken");
            var rng = AreaRng(fire.Conn);
            foreach (var enemy in enemies)
            {
                double amount = (high > low ? low + rng.NextDouble() * (high - low) : low) + physTaken * pct / 100;
                if (amount > 0)
                    DamageAttackerLocked(fire.Conn, enemy.Id, enemy.Monster, GameServer.Core.World.DamagePacket.Of(type, amount, amount), now);
            }
        }, (parameter, word) => parameter switch
        {
            "type" => word is "physical" or "fire" or "cold" or "lightning" or "chaos",
            "to" => EnemyTargetWord(word),
            "of" => OriginWord(word),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["minimum"] = 0, ["maximum"] = 0, ["percent_of_physical_taken"] = 0, ["radius"] = 0, ["count"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "enemy", ["of"] = "self" },
        });

        // Life, mana or energy shield recovered/lost at once on self / players_area / allies_near / minions.
        EffectRules.Register(new("recover", ["amount", "percent", "radius"], ["pool", "does", "to", "flags", "kinds"], fire =>
        {
            string pool = fire.Word("pool") ?? "";
            bool lose = fire.Word("does") == "lose";
            double amount = fire.Number("amount"), percent = fire.Number("percent");
            string to = fire.Word("to") ?? "self";
            double radius = fire.Number("radius");
            string? flags = fire.Word("flags");
            bool excludeSelf = TargetFlag(flags, "exclude_self");
            bool playersOnly = TargetFlag(flags, "players_only");
            double now = ProjectileWorldTime(fire.Conn);
            foreach (var recipient in ResolvePlayersLocked(fire.Conn, to, radius, excludeSelf, now))
                RecoverByRuleLocked(recipient, pool, lose, amount, percent);
            if (to == "minions" || (to == "allies_near" && !playersOnly))
                foreach (var (owner, minion) in ResolveMinionsLocked(fire.Conn, to, ParseTargetKinds(fire.Word("kinds")), radius, playersOnly, now))
                    RecoverMinionByRuleLocked(owner, minion, pool, lose, amount, percent);
        }, (parameter, word) => parameter switch
        {
            "does" => word is "gain" or "lose",
            "pool" => word is "life" or "mana" or "energy_shield",
            "to" => AllyOrMinionTarget(word),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["amount"] = 0, ["percent"] = 0, ["radius"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["does"] = "gain", ["to"] = "self", ["flags"] = "", ["kinds"] = "" },
        });

        // Records that something happened now, for "seconds" (4: "Recently").
        EffectRules.Register(new("remember", ["seconds"], [], fire =>
            fire.Conn.RecentEvents.Record((string)fire.Data!, ProjectileWorldTime(fire.Conn), fire.Number("seconds") is var seconds && seconds != 4 ? seconds : null))
        {
            Defaults = new Dictionary<string, double> { ["seconds"] = 4 },
            Extra = ["event"],
            Prepare = effect =>
            {
                string name = effect.TryGetProperty("event", out var given) ? given.GetString() ?? "" : "";
                if (name.Length == 0) throw new FormatException("the effect \"remember\" needs \"event\"");
                TrackRecentEvents([name]);
                return name;
            },
        });

        // Arcane Surge on self / players_area / allies_near.
        EffectRules.Register(new("arcane_surge", ["radius"], ["to", "flags"], fire =>
        {
            double now = (fire.Event as HitLanded)?.At ?? fire.Now;
            bool excludeSelf = TargetFlag(fire.Word("flags"), "exclude_self");
            foreach (var recipient in ResolvePlayersLocked(fire.Conn, fire.Word("to") ?? "self", fire.Number("radius"), excludeSelf, now))
                GainArcaneSurgeLocked(recipient, ReferenceEquals(recipient, fire.Conn) ? now : AreaTime(recipient));
        }, (parameter, word) => parameter != "to" || AllyTarget(word))
        {
            Defaults = new Dictionary<string, double> { ["radius"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "self", ["flags"] = "" },
        });

        // Phasing for "seconds" on self / players_area / allies_near.
        EffectRules.Register(new("phasing", ["seconds", "radius"], ["to", "flags"], fire =>
        {
            double seconds = fire.Number("seconds");
            bool excludeSelf = TargetFlag(fire.Word("flags"), "exclude_self");
            foreach (var recipient in ResolvePlayersLocked(fire.Conn, fire.Word("to") ?? "self", fire.Number("radius"), excludeSelf, ProjectileWorldTime(fire.Conn)))
                GainPhasing(recipient, seconds);
        }, (parameter, word) => parameter != "to" || AllyTarget(word))
        {
            Defaults = new Dictionary<string, double> { ["radius"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["to"] = "self", ["flags"] = "" },
        });

        // One more Spirit Charge, up to the character's limit.
        EffectRules.Register(new("spirit_charge", [], [], fire => GainSpiritChargeLocked(fire.Conn, fire.Now)));

        // Charges of "type" on self / players_area / allies_near / minions.
        bool Charge(EffectRules.Fire fire)
        {
            string word = fire.Word("type") ?? "";
            string does = fire.Word("does") ?? "gain";
            string to = fire.Word("to") ?? "self";
            int count = (int)Math.Round(fire.Number("count"));
            if (IsCountedCharge(word))
            {
                if (to != "self") return true;
                switch (does)
                {
                    case "lose_one": return TakeCountedChargeLocked(fire.Conn, word, fire.Now);
                    case "gain": GainCountedChargesLocked(fire.Conn, word, Math.Max(1, count), fire.Now); return true;
                    default: return true;
                }
            }
            ChargeType type;
            if (word == "random") type = Charges.Types[AreaRng(fire.Conn).Next(Charges.Types.Length)];
            else if (!Enum.TryParse(word, ignoreCase: true, out type)) return true;
            ChargeGains.Gain? gain = does switch
            {
                "to_maximum" => new(type, 1, "effect rule", ToMaximum: true),
                "lose_all" => new(type, ChargeGains.Gain.All, "effect rule"),
                "lose_one" => new(type, -1, "effect rule"),
                _ => count > 0 ? new(type, count, "effect rule") : null,
            };
            double radius = fire.Number("radius");
            string? flags = fire.Word("flags");
            bool excludeSelf = TargetFlag(flags, "exclude_self");
            bool playersOnly = TargetFlag(flags, "players_only");
            double now = ProjectileWorldTime(fire.Conn);
            if (gain is { } gained)
                foreach (var recipient in ResolvePlayersLocked(fire.Conn, to, radius, excludeSelf, now))
                    ChargesOf(recipient).Enqueue(new ChargeEvent.RuleGain(gained));
            if (to == "minions" || (to == "allies_near" && !playersOnly))
                foreach (var (owner, minion) in ResolveMinionsLocked(fire.Conn, to, ParseTargetKinds(fire.Word("kinds")), radius, playersOnly, now))
                    GrantMinionChargeByRuleLocked(owner, minion, type, does, count, now);
            return true;
        }
        EffectRules.Register(new("charge", ["count", "radius"], ["type", "does", "to", "flags", "kinds"], fire => Charge(fire), (parameter, word) => parameter switch
        {
            "does" => word is "gain" or "to_maximum" or "lose_all" or "lose_one",
            "to" => AllyOrMinionTarget(word),
            "type" => word == "random" || IsCountedCharge(word) || Enum.TryParse<ChargeType>(word, ignoreCase: true, out _),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["count"] = 1, ["radius"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["does"] = "gain", ["to"] = "self", ["flags"] = "", ["kinds"] = "" },
            Pays = Charge,
        });

        // Ground patch(es) placed at resolved ground point(s) (target "ground", "self", or "enemy").
        EffectRules.Register(new("ground", ["seconds", "radius", "count", "spread"], ["ground", "at", "of"], fire =>
        {
            double now = AreaTime(fire.Conn);
            int patchRadius = (int)Math.Round(fire.Number("radius"));
            double seconds = fire.Number("seconds");
            if (patchRadius <= 0 || seconds <= 0) return;
            var points = GroundPointsLocked(fire.Conn, fire.Event, fire.Word("at") ?? "self", fire.Word("of") ?? "self",
                fire.Number("count"), fire.Number("spread"), now);
            string kind = fire.Word("ground") ?? "";
            foreach (var point in points)
                PlaceRuleGroundLocked(fire.Conn, kind, point, patchRadius, seconds, now);
        }, (parameter, word) => parameter switch
        {
            "ground" => word is "consecrated_ground" or "chilled_ground" or "shocked_ground" or "profane_ground" or "smoke_cloud",
            "at" => word is "self" or "enemy" or "random",
            "of" => OriginWord(word),
            _ => true,
        })
        {
            Defaults = new Dictionary<string, double> { ["seconds"] = 4, ["radius"] = 12, ["count"] = 1, ["spread"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["at"] = "self", ["of"] = "self" },
        });
    }
}
