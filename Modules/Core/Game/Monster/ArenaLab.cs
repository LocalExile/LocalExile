using System.Text.Json;
using GameServer.Data.Terrain.Generation;

/// <summary>
/// Arena barriers: segments the player cannot walk through, raised by a fight (the Incarnation of Dread's,
/// <see cref="DreadFight"/>). Each segment becomes a chain of short invisible blockers (BossForceFieldDoor drawn with
/// Tools/invisible_blocker.ao, whose walk hull the client stamps); the ones marked <see cref="Barrier.RemoveOnDeath"/>
/// open when the boss dies, the others stay. The Moment of Reverence's hall has its own (<see cref="ReverenceHall"/>);
/// a developer can override them with <c>data/arenalab/&lt;area&gt;.json</c> (a local placement tool writes it).
/// </summary>
public static class ArenaLab
{
    public sealed record Barrier(int X1, int Y1, int X2, int Y2, bool RemoveOnDeath = true, string Name = "");
    public sealed record Layout(List<Barrier> Barriers);
    public sealed record Piece(int X, int Y, float Angle, float Scale);

    /// <summary>The model each piece is drawn with: Tools/invisible_blocker.ao, an invisible mesh with a walk hull of
    /// 7.2 x 11 units (the Blocker_Walk tool models are drawn on the ground).</summary>
    public const string PieceModel = "Metadata/Terrain/Doodads/Tools/invisible_blocker.ao";
    /// <summary>Cells per hull unit along a hull (the server's DoodadHull reading: Blocker_Walk_4_1, −92..92 units, closes
    /// 95 cells at scale 1).</summary>
    const double CellsPerUnit = 0.5;
    /// <summary>A piece's scale, and its step along its barrier (cells): the hull's long side (11 units) turned along it,
    /// overlapping; at 0.6 the wall is about 4 cells thick with the player's ring (9 at scale 1).</summary>
    const float PieceScale = 0.6f;
    public const double PieceLength = 3;
    /// <summary>The hull's long side is its y: a piece is turned a quarter more than its barrier.</summary>
    const double PieceTurn = Math.PI / 2;
    /// <summary>The Moment of Reverence's rope openings: server-only PostGenerationBlocker lines (projectile hulls only).</summary>
    public const string ReverenceOpeningType = "Metadata/Terrain/EndGame/MapAtlasMemoryBoss3/Objects/PostGenerationBlocker";
    /// <summary>Its two lines in the arrival corridor are not openings of the hall.</summary>
    const int ReverenceCorridorEndX = 140;
    /// <summary>Their hull's half length at scale 1 (Blocker_Proj_8_1_01: −92..92 units).</summary>
    const double OpeningHalfUnits = 92;

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string PathFor(string area) => Path.GetFullPath(Path.Combine("data", "arenalab", area + ".json"));

    /// <summary>The saved barriers of <paramref name="area"/>, or null when none were saved (or the file is unreadable).</summary>
    public static List<Barrier>? Saved(string area)
    {
        try
        {
            string path = PathFor(area);
            return File.Exists(path) ? JsonSerializer.Deserialize<Layout>(File.ReadAllText(path), Json)?.Barriers : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[arenalab] {area}: barriers unreadable, the defaults stand: {e.Message}");
            return null;
        }
    }

    /// <summary>The room's own openings as barriers (the Moment of Reverence's rope openings), each removed on death.</summary>
    public static List<Barrier> Defaults(IEnumerable<PlacedTileObject> roomObjects) =>
        [.. roomObjects.Where(o => o.Type == ReverenceOpeningType && o.X >= ReverenceCorridorEndX).Select(o =>
        {
            double half = OpeningHalfUnits * (o.Scale > 0 && !float.IsNaN(o.Scale) ? o.Scale : 1) * CellsPerUnit;
            double dx = Math.Cos(o.Rotation) * half, dy = Math.Sin(o.Rotation) * half;
            return new Barrier((int)Math.Round(o.X - dx), (int)Math.Round(o.Y - dy), (int)Math.Round(o.X + dx),
                (int)Math.Round(o.Y + dy), true, "rope opening");
        })];

    /// <summary>The Moment of Reverence's hall, closed while the fight lasts (placed and played live, 2026-12-10): the
    /// outer walls stand for good, the openings to the corridor and the rest of the area (true) fall with the boss.</summary>
    static readonly Barrier[] ReverenceHall =
    [
        new(327, 268, 322, 191, true),
        new(161, 186, 323, 186, false),
        new(322, 360, 328, 281, true),
        new(154, 366, 328, 366, false),
        new(151, 291, 151, 365, false),
        new(151, 260, 151, 195, false),
        new(142, 285, 82, 285, false),
        new(142, 264, 83, 264, false),
        new(152, 288, 152, 259, true),
        new(131, 265, 131, 285, true),
    ];

    /// <summary>The barriers a fight in <paramref name="area"/> raises: the arenalab page's saved ones, else the hall's
    /// own (the Moment of Reverence), else the room's openings.</summary>
    public static List<Barrier> For(string area, IEnumerable<PlacedTileObject> roomObjects) =>
        Saved(area) ?? (area == "MapWorldsMemoryBoss3" ? [.. ReverenceHall] : Defaults(roomObjects));

    /// <summary>The pieces a segment is drawn with: as few as cover it, evenly along it, each turned along it (the
    /// rotation the room lines use: atan2 of the direction in cells).</summary>
    public static List<Piece> Pieces(Barrier b)
    {
        double dx = b.X2 - b.X1, dy = b.Y2 - b.Y1, length = Math.Sqrt(dx * dx + dy * dy);
        float angle = (float)(Math.Atan2(dy, dx) + PieceTurn);
        int count = Math.Max(1, (int)Math.Ceiling(length / PieceLength));
        float scale = PieceScale;
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            double t = (i + 0.5) / count;
            return new Piece((int)Math.Round(b.X1 + dx * t), (int)Math.Round(b.Y1 + dy * t), angle, scale);
        })];
    }

    /// <summary>The cells a segment closes to the player (the pieces' walk hulls, as the server and client stamp them).</summary>
    public static HashSet<(int X, int Y)> Cells(Barrier b)
    {
        var cells = new HashSet<(int X, int Y)>();
        foreach (var p in Pieces(b)) cells.UnionWith(ServerLevels.ModelWalkCells(PieceModel, p.X, p.Y, p.Angle, p.Scale));
        return cells;
    }

    /// <summary>The barrier cells given to each player (<see cref="Give"/>): <c>Player.DoorBarriers</c> is not cleared on
    /// an area change, so they are taken back when the player leaves (<see cref="Leaving"/>, GameEvents.PlayerLeaving).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Dictionary<uint, IReadOnlySet<(int X, int Y)>>> Given = new();

    public static void Give(Player player, uint id, IReadOnlySet<(int X, int Y)> cells)
    {
        lock (Given) Given.GetOrCreateValue(player)[id] = cells;
    }

    public static void TakeBack(Player player, uint id)
    {
        lock (Given) if (Given.TryGetValue(player, out var given)) given.Remove(id);
    }

    public static Task Leaving(Player player, string why)
    {
        lock (Given)
        {
            if (!Given.TryGetValue(player, out var given) || given.Count == 0) return Task.CompletedTask;
            bool dirty = false;
            foreach (var (id, cells) in given)
                if (player.DoorBarriers.TryGetValue(id, out var current) && ReferenceEquals(current, cells))
                    dirty |= player.DoorBarriers.Remove(id);
            given.Clear();
            if (dirty) player.UpdateBarrier();
        }
        return Task.CompletedTask;
    }

    /// <summary>The fights' records (the arenalab page's Replay tab): one JSON line per event, <c>t</c> in seconds from
    /// the record's start, in <c>data/arenalab/fights</c>; the newest <see cref="KeptFights"/> are kept.</summary>
    public static string FightsFolder => Path.GetFullPath(Path.Combine("data", "arenalab", "fights"));
    const int KeptFights = 40;
    static readonly JsonSerializerOptions Line = new(JsonSerializerDefaults.Web);

    public sealed class Recorder
    {
        readonly StreamWriter writer;
        readonly double start;
        readonly Lock gate = new();
        bool closed;
        public string Name { get; }

        Recorder(string name, StreamWriter writer, double start) { Name = name; this.writer = writer; this.start = start; }

        public static Recorder? Start(string area, double now, object header)
        {
            // Only where the arenalab tool's folder exists (a developer's checkout): a server never writes fight records.
            if (!Directory.Exists(Path.GetDirectoryName(FightsFolder))) return null;
            try
            {
                Directory.CreateDirectory(FightsFolder);
                foreach (var old in new DirectoryInfo(FightsFolder).GetFiles("*.jsonl").OrderByDescending(f => f.Name).Skip(KeptFights - 1))
                    old.Delete();
                string name = $"{area}-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl";
                var recorder = new Recorder(name, new StreamWriter(Path.Combine(FightsFolder, name)) { AutoFlush = true }, now);
                recorder.Note(now, "start", header);
                return recorder;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[arenalab] cannot record the fight: {e.Message}");
                return null;
            }
        }

        public void Note(double now, string kind, object? data = null)
        {
            lock (gate)
            {
                if (closed) return;
                try { writer.WriteLine(JsonSerializer.Serialize(new { t = Math.Round(now - start, 2), kind, data }, Line)); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { closed = true; }
            }
        }

        public void Close()
        {
            lock (gate)
            {
                if (closed) return;
                closed = true;
                try { writer.Dispose(); } catch (IOException) { }
            }
        }
    }

    /// <summary>One setting of a boss's skills on the arenalab page's "Compétences boss" tab: read by the fight each time
    /// the skill is used, so a saved change takes at the next cast.</summary>
    public sealed record Knob(string Key, string Skill, string Label, string Description, double Default, double Min,
        double Max, double Step, string Unit);

    /// <summary>Incarnation of Dread's settings. A cell is the server's unit: a Volatile Orb's burst is 9 cells.</summary>
    public static readonly IReadOnlyList<Knob> DreadKnobs =
    [
        new("tele.radius", "Teleport Slam", "Rayon", "Taille de la zone où il retombe : qui est dedans prend le coup.", 57, 5, 80, 1, "cases"),
        new("tele.hideAt", "Teleport Slam", "Disparition dans le sol", "Moment où il disparaît après avoir commencé à plonger : plus tard = on voit plus longtemps la plongée (il réapparaît à 1,95 s).", 1.59, 0.8, 1.9, 0.01, "s"),
        new("tele.mult", "Teleport Slam", "Dégâts ×", "Multiplie les dégâts de base du boss (1 = coup normal). Le centre fait encore plus mal.", 2, 0.1, 15, 0.1, "×"),
        new("tele.cooldown", "Teleport Slam", "Recharge", "Temps minimum entre deux Teleport Slam.", 15, 3, 60, 1, "s"),
        new("harness.safe", "Incinération of Dread", "Zone protégée", "Rayon autour du boss où l'explosion finale ne touche pas.", 30, 5, 60, 1, "cases"),
        new("harness.dmgMin", "Incinération of Dread", "Dégâts min", "Dégâts de feu de l'explosion, hors de la zone protégée (avant résistances).", 40000, 0, 200000, 1000, ""),
        new("harness.dmgMax", "Incinération of Dread", "Dégâts max", "Dégâts de feu maximum de l'explosion.", 50000, 0, 200000, 1000, ""),
        new("harness.cooldown", "Incinération of Dread", "Recharge", "Temps minimum entre deux Incinération.", 33, 5, 120, 1, "s"),
        new("orb.cooldown", "Boules (Volatile Orbs)", "Recharge", "Temps minimum entre deux salves de 4 boules.", 12, 3, 60, 1, "s"),
        new("orb.mouth", "Boules (Volatile Orbs)", "Sortie devant lui", "Où elles naissent : 0 = dans son corps (le cou), plus = devant lui.", 0, 0, 15, 1, "cases"),
        new("orb.growSeconds", "Boules (Volatile Orbs)", "Mèche en plus", "Temps ajouté à sa durée de vie avant qu'elle explose d'elle-même (elle fonce sur toi dès sa sortie).", 0, 0, 3, 0.1, "s"),
        new("orb.stopSeconds", "Boules (Volatile Orbs)", "Arrêt avant l'explosion", "Quand elle te touche : temps où elle reste immobile en se chargeant (couleur plus vive) avant d'exploser.", 1, 0, 3, 0.1, "s"),
        new("orb.startSpeed", "Boules (Volatile Orbs)", "Vitesse au départ", "Vitesse en plus dès sa sortie, avant l'accélération (0 = vitesse normale).", 60, 0, 200, 10, "%"),
        new("orb.accel", "Boules (Volatile Orbs)", "Accélération", "Vitesse gagnée par seconde de vol.", 40, 0, 200, 5, "%/s"),
        new("orb.accelMax", "Boules (Volatile Orbs)", "Accélération max", "Plafond de la vitesse gagnée.", 200, 0, 500, 10, "%"),
        new("orb.fuse", "Boules (Volatile Orbs)", "Durée de vie", "Au bout de ce temps elle explose où elle est.", 9, 2, 30, 1, "s"),
        new("orb.burstRadius", "Boules (Volatile Orbs)", "Rayon de l'explosion", "Taille de l'explosion quand elle touche.", 9, 2, 30, 1, "cases"),
        new("orb.groundSize", "Boules (Volatile Orbs)", "Taille de la flaque ×", "Taille de la flaque de chaos laissée au sol (1 = taille de base).", 2, 0.2, 5, 0.1, "×"),
        new("orb.groundSeconds", "Boules (Volatile Orbs)", "Durée de la flaque", "Combien de temps la flaque reste.", 20, 1, 120, 1, "s"),
        new("static.duration", "Salve (Centipede Barrage)", "Static Burst : durée", "Pendant combien de temps, depuis le début de l'incantation, il crépite d'éclairs devant lui.", 4, 0.5, 5.8, 0.1, "s"),
        new("static.every", "Salve (Centipede Barrage)", "Static Burst : fréquence", "Temps entre deux éclairs affichés (plus petit = plus d'éclairs).", 1, 0.05, 1, 0.05, "s"),
        new("static.hitEvery", "Salve (Centipede Barrage)", "Static Burst : délai entre deux touches", "Un même joueur ne peut être touché qu'une fois par ce délai, quel que soit le nombre d'éclairs.", 0.5, 0.1, 3, 0.1, "s"),
        new("static.range", "Salve (Centipede Barrage)", "Static Burst : portée", "Longueur des éclairs.", 40, 10, 80, 1, "cases"),
        new("static.angle", "Salve (Centipede Barrage)", "Static Burst : ouverture", "Demi-angle du cône devant lui : qui est dedans est touché.", 30, 5, 90, 5, "°"),
        new("static.life", "Salve (Centipede Barrage)", "Static Burst : durée d'un éclair", "Temps pendant lequel chaque éclair reste affiché.", 1, 0.1, 3, 0.05, "s"),
        new("static.mult", "Salve (Centipede Barrage)", "Static Burst : dégâts ×", "Multiplie les dégâts des éclairs (choc et sap).", 1, 0.1, 5, 0.1, "×"),
        new("barrage.shots", "Salve (Centipede Barrage)", "Tirs par côté", "Projectiles tirés pendant que la tête tourne d'un côté (autant au retour).", 5, 1, 15, 1, ""),
        new("barrage.sweep", "Salve (Centipede Barrage)", "Durée d'un balayage", "Temps pour tirer les projectiles d'un côté.", 0.6, 0.1, 3, 0.05, "s"),
        new("barrage.arc", "Salve (Centipede Barrage)", "Angle", "Demi-angle couvert par le balayage, de part et d'autre de toi.", 36, 5, 90, 1, "°"),
        new("barrage.cooldown", "Salve (Centipede Barrage)", "Recharge", "Temps minimum entre deux salves.", 26, 3, 90, 1, "s"),
        new("ice.ahead", "Double slam (pic de glace)", "Distance du pic", "Où le pic de glace sort : au bout de la fissure, devant lui, quelle que soit ta position (contre les joueurs à distance).", 50, 5, 80, 1, "cases"),
        new("ice.turn", "Double slam (pic de glace)", "Orientation de la fissure", "Correction d'angle de l'effet de fissure pour qu'il parte bien droit devant le boss, vers le pic (comme pour les traits de feu).", 90, -180, 180, 15, "°"),
        new("ice.radius", "Double slam (pic de glace)", "Rayon de l'explosion", "Taille de l'explosion de froid quand le laser touche le pic.", 15, 4, 50, 1, "cases"),
        new("ice.mult", "Double slam (pic de glace)", "Dégâts ×", "Multiplie les dégâts du laser de glace pour l'explosion.", 1, 0, 10, 0.1, "×"),
        new("coldbeam.length", "Double slam (pic de glace)", "Longueur du laser", "Portée du laser de glace.", 60, 10, 150, 1, "cases"),
        new("coldbeam.width", "Double slam (pic de glace)", "Largeur du laser", "Demi-largeur du laser de glace.", 6, 1, 20, 1, "cases"),
        new("doubleslam.cooldown", "Double slam (pic de glace)", "Recharge", "Temps minimum entre deux double slam.", 40, 5, 120, 1, "s"),
        new("eyebeam.length", "Rayon des yeux (Eyebeam)", "Longueur", "Portée du laser et des boules de l'anneau.", 70, 10, 150, 1, "cases"),
        new("eyebeam.width", "Rayon des yeux (Eyebeam)", "Largeur", "Demi-largeur du rayon.", 7, 1, 20, 1, "cases"),
        new("eyebeam.cooldown", "Rayon des yeux (Eyebeam)", "Recharge", "Temps minimum entre deux rayons.", 26, 3, 90, 1, "s"),
        new("eyebeam.shots", "Rayon des yeux (Eyebeam)", "Nombre de lasers", "Combien de fois il tire son laser électrique droit devant lui.", 3, 1, 10, 1, ""),
        new("eyebeam.firstAt", "Rayon des yeux (Eyebeam)", "Durée de la charge", "Temps de charge (il devient bleu) avant le premier laser.", 3.4, 0.5, 5, 0.1, "s"),
        new("eyebeam.gap", "Rayon des yeux (Eyebeam)", "Écart entre lasers", "Temps entre deux lasers.", 0.5, 0.1, 2, 0.05, "s"),
        new("eyebeam.ringOrbs", "Rayon des yeux (Eyebeam)", "Boules de l'anneau", "Nombre de directions de l'anneau de boules expulsé au premier laser.", 24, 4, 48, 1, ""),
        new("eyebeam.ringGaps", "Rayon des yeux (Eyebeam)", "Trous dans l'anneau", "Directions laissées vides pour pouvoir passer.", 3, 0, 12, 1, ""),
        new("skill.rest", "Attaques de base", "Pause entre deux grosses compétences", "Après la fin de chaque grosse compétence, il attend au moins ce temps avant d'en lancer une autre (il marche ou fait ses attaques de base en attendant). Empêche deux compétences collées l'une à l'autre.", 5, 0, 15, 0.5, "s"),
        new("melee.cooldown", "Attaques de base", "Coup de tête : recharge", "Temps minimum entre deux attaques de base au contact (coup de tête).", 2, 0.5, 10, 0.1, "s"),
        new("melee.between", "Attaques de base", "Attaques de base entre deux compétences", "Après chaque grosse compétence, il fait ce nombre d'attaques de base (coup de tête ou coup de patte) si tu restes près de lui. 0 = comme avant (il n'en faisait presque jamais).", 2, 0, 6, 1, ""),
        new("cascade.cooldown", "Attaques de base", "Coup de patte : recharge", "Temps minimum entre deux coups de patte (l'onde qui part en ligne vers toi).", 2, 1, 30, 0.5, "s"),
        new("portal.edgeGap", "Phases roses", "Portails : écart au bord", "Distance entre les 3 gros portails et le mur / tes barrières rouges.", 6, 0, 40, 1, "cases"),
        new("portal.orbRange", "Phases roses", "Portée des boules des portails", "Jusqu'où vont les boules tirées par les portails.", 115, 30, 250, 5, "cases"),
        new("phase.facing", "Phases roses", "Direction d'arrivée au centre", "Direction dans laquelle il marche sur les derniers mètres avant sa canalisation (0 = vers l'est / le fond de la salle, 180 = vers l'entrée). À régler pour qu'il ne se retourne pas en commençant.", 180, -180, 180, 15, "°"),
        new("phase.walkMax", "Phases roses", "Temps de marche max", "S'il n'est pas arrivé au centre après ce temps, il y est placé.", 8, 2, 20, 0.5, "s"),
        new("phase.slamFrom", "Phases roses", "Teleport Slam si loin du centre", "Au-delà de cette distance du centre, il y va en Teleport Slam au lieu de marcher.", 50, 0, 150, 5, "cases"),
        new("cold.loop", "Phase 1 (75 %) : froid", "Durée d'une vague", "Temps pendant lequel les sphères de froid restent avant de réapparaître ailleurs.", 2.4, 0.6, 10, 0.1, "s"),
        new("cold.groundSeconds", "Phase 1 (75 %) : froid", "Durée du sol gelé", "Combien de temps reste le sol qui ralentit. 0 = il disparaît en même temps que la sphère.", 0, 0, 10, 0.1, "s"),
        new("fire.hold", "Phase 2 : traits de feu", "Durée après apparition complète", "Le trait s'allonge en 3 s (vitesse fixée par l'animation du jeu), puis reste ce temps-là ; ensuite la vague suivante apparaît, et après la dernière on revient à la 1re.", 5.1, 0, 15, 0.1, "s"),
        new("fire.hitEvery", "Phase 2 : traits de feu", "Coup toutes les…", "Tant que tu restes dans un trait de feu, il te frappe (et t'enflamme) à cet intervalle.", 0.5, 0.2, 3, 0.1, "s"),
        new("chaos.loop", "Phase 3 (25 %) : chaos", "Durée d'une vague", "Temps pendant lequel les portails du chaos restent avant de réapparaître ailleurs.", 2.4, 0.6, 10, 0.1, "s"),
        new("chaos.shots", "Phase 3 (25 %) : chaos", "Petite boule : nombre", "Nombre de petites boules tirées par chaque portail dans chaque sens (à 0,15 s d'écart). Jeu d'origine : 3.", 1, 0, 20, 1, ""),
        new("chaos.hitSize", "Phase 3 (25 %) : chaos", "Petite boule : taille de la hitbox", "Multiplie la zone qui touche des petites boules (1 = normale), pour coller à la grosse sphère visuelle.", 2, 1, 10, 0.5, "×"),
        new("chaos.hidden", "Phase 3 (25 %) : chaos", "Petite boule invisible", "1 = les petites boules sont invisibles (elles touchent toujours) : on ne voit que la grosse sphère du portail. 0 = visibles.", 1, 0, 1, 1, ""),
        new("chaos.shotDelay", "Phase 3 (25 %) : chaos", "Petite boule : moment", "Moment du tir par rapport à la pulsation du portail. Jeu d'origine : 0.", 1, -0.5, 2, 0.05, "s"),
        new("chaos.shotSpeed", "Phase 3 (25 %) : chaos", "Petite boule : vitesse", "Vitesse des petites boules (100 = normale, jeu d'origine).", 1500, 20, 1500, 10, "%"),
        new("chaos.reach", "Phase 3 (25 %) : chaos", "Petite boule : portée", "Jusqu'où vont les petites boules, dans les deux sens. Jeu d'origine : 60.", 200, 10, 200, 5, "cases"),
        new("sphere.cold.shots", "Phase 1 (75 %) : froid", "Sphères électriques : projectiles", "Nombre de projectiles que chacune des 3 grandes sphères électriques tire à chaque fois.", 14, 1, 200, 1, ""),
        new("sphere.cold.speed", "Phase 1 (75 %) : froid", "Sphères électriques : vitesse", "Vitesse de leurs projectiles (100 = normale).", 100, 20, 1000, 10, "%"),
        new("sphere.fire.shots", "Phase 2 : traits de feu", "Sphères de froid : projectiles", "Nombre de projectiles que chacune des 3 grandes sphères de froid tire à chaque fois.", 14, 1, 200, 1, ""),
        new("sphere.fire.speed", "Phase 2 : traits de feu", "Sphères de froid : vitesse", "Vitesse de leurs projectiles (100 = normale).", 100, 20, 1000, 10, "%"),
        new("sphere.chaos.shots", "Phase 3 (25 %) : chaos", "Sphères de feu : projectiles", "Nombre de projectiles que chacune des 3 grandes sphères de feu tire à chaque fois.", 14, 1, 200, 1, ""),
        new("sphere.chaos.speed", "Phase 3 (25 %) : chaos", "Sphères de feu : vitesse", "Vitesse de leurs petites boules de feu (100 = normale).", 100, 20, 1000, 10, "%"),
        new("ember.turn", "Phase 2 : traits de feu", "Orientation du trait", "Correction d'angle de l'effet de feu pour qu'il suive bien la ligne qui fait les dégâts (à ajuster si le trait part de travers).", 90, -180, 180, 15, "°"),
        new("rose.delay", "Phases roses", "Délai des roses", "Temps avant chaque rose : la 1re après le début de la phase, la 2e après avoir rendu la 1re.", 5, 0, 30, 0.5, "s"),
        new("rose.tint", "Phases roses", "Reflet sur le boss", "Durée du reflet de couleur sur le boss quand tu lui rends une rose.", 3, 0, 15, 0.5, "s"),
    ];

    public static string SkillsPath(string boss) => Path.GetFullPath(Path.Combine("data", "arenalab", $"{boss}-skills.json"));

    static readonly Lock tuneGate = new();
    static Dictionary<string, double> tuned = [];
    static DateTime tunedStamp = DateTime.MinValue;
    static long tunedCheck;

    /// <summary>The saved values of the page (missing: the knob's default); the file is looked at once a second.</summary>
    public static double Tune(string key)
    {
        lock (tuneGate)
        {
            long tick = Environment.TickCount64;
            if (tick - tunedCheck > 1000)
            {
                tunedCheck = tick;
                string path = SkillsPath("dread");
                var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (stamp != tunedStamp)
                {
                    tunedStamp = stamp;
                    try { tuned = stamp == DateTime.MinValue ? [] : JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(path)) ?? []; }
                    catch (Exception e) when (e is IOException or JsonException) { tuned = []; }
                }
            }
            if (tuned.TryGetValue(key, out double value)) return value;
        }
        return DreadKnobs.FirstOrDefault(k => k.Key == key)?.Default ?? 0;
    }

    /// <summary>A fire source of rose phase 2 placed on the page: where, which way (degrees, 0 = east, 90 = south)
    /// and in which wave it opens.</summary>
    public sealed record Ember(double X, double Y, double Angle, int Wave);
    /// <summary>The kinds of sphere the page places: each rose phase's wave portals (cold, fire, chaos: the phase's
    /// name) and its three standing super portals ("tri-" + the phase's name).</summary>
    public static readonly string[] PlacementKinds = ["cold", "fire", "chaos", "tri-cold", "tri-fire", "tri-chaos", "roses"];
    public static string PlacementPath(string kind) => Path.GetFullPath(Path.Combine("data", "arenalab",
        kind == "fire" ? "dread-embers.json" : $"dread-place-{kind}.json"));
    /// <summary>The sources the room's markers gave in the last fight, for the page to start from.</summary>
    public static readonly List<Ember> FireDefaults = [];
    /// <summary>Where each phase's three super portals stood in the last fight (the page's starting point).</summary>
    public static readonly Dictionary<string, List<Ember>> TriangleDefaults = [];
    static readonly Dictionary<string, (List<Ember>? List, DateTime Stamp, long Check)> placed = [];

    /// <summary>The page's spheres of one kind, or null (the game's own); each file is looked at once a second.</summary>
    public static List<Ember>? SavedPlacement(string kind)
    {
        lock (tuneGate)
        {
            long tick = Environment.TickCount64;
            placed.TryGetValue(kind, out var entry);
            if (tick - entry.Check > 1000)
            {
                string path = PlacementPath(kind);
                var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (stamp != entry.Stamp || entry.Check == 0)
                {
                    try { entry.List = stamp == DateTime.MinValue ? null : JsonSerializer.Deserialize<List<Ember>>(File.ReadAllText(path), Json); }
                    catch (Exception e) when (e is IOException or JsonException) { entry.List = null; }
                    entry.Stamp = stamp;
                }
                entry.Check = tick;
                placed[kind] = entry;
            }
            return entry.List is { Count: > 0 } list ? list : PlacedDefaults.GetValueOrDefault(kind);
        }
    }

    /// <summary>The hall's own placements (played live, 2026-12-10): the fire phase's sources in four waves, each phase's
    /// three super portals and the roses' spots. The cold and chaos phases keep the room's markers.</summary>
    static readonly Dictionary<string, List<Ember>> PlacedDefaults = new()
    {
        ["fire"] =
        [
            new(320, 243, 180, 2), new(157, 305, 0, 2), new(317, 360, -153, 3), new(162, 193, 27, 3),
            new(316, 194, 146, 4), new(163, 358, -33, 4), new(274, 191, 90, 1), new(211, 356, -91, 1)
        ],
        ["tri-cold"] =
        [
            new(290, 215, 0, 1), new(194, 325, 0, 1), new(295, 329, 0, 1)
        ],
        ["tri-fire"] =
        [
            new(182, 213, 0, 1), new(299, 274, 0, 1), new(185, 335, 0, 1)
        ],
        ["tri-chaos"] =
        [
            new(295, 210, 0, 1), new(178, 338, 0, 1), new(185, 218, 0, 1)
        ],
        ["roses"] =
        [
            new(303, 238, 0, 1), new(262, 204, 0, 1), new(178, 311, 0, 1), new(218, 344, 0, 1), new(210, 306, 0, 1),
            new(263, 250, 0, 1), new(294, 279, 0, 1), new(260, 308, 0, 1), new(210, 247, 0, 1), new(190, 223, 0, 1),
            new(282, 328, 0, 1), new(188, 269, 0, 1), new(242, 320, 0, 1), new(238, 233, 0, 1)
        ],
    };
}
