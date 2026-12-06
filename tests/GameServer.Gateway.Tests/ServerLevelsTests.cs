namespace GameServer.Gateway.Tests;

public class ServerLevelsTests
{
    // A room of a day's Labyrinth is built with the day's node, which the client's log does not record, so the oracle (run
    // without one) does not match it: that leaves no Labyrinth room out, while it still leaves any other area out. The
    // committed baseline's Normal entry room is generated.
    [Fact]
    public void ALabyrinthRoomsOracleDoesNotLeaveItOut()
    {
        const string capture = """{"Hash":"match","Draws":3458,"TraceDraws":3990,"FirstDiff":"0x141530658 (port stopped)","Walk":0,"Projectile":0,"Placed":550,"Matched":550,"Captured":550,"Heights":-1,"Objects":0}""";
        const string mismatch = """{"Hash":"mismatch","Draws":0,"TraceDraws":0,"Walk":-1,"Projectile":-1,"Placed":0,"Matched":0,"Captured":0,"Heights":-1,"Objects":-1}""";
        string file = Path.Combine(Path.GetTempPath(), $"gate-baseline-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, $$"""
            {
              "capture 1_Labyrinth_OH_straight": {{capture}},
              "oracle 1_Labyrinth_OH_straight 820631882": {{mismatch}},
              "capture 1_1_1": {{capture}},
              "oracle 1_1_1 5": {{mismatch}}
            }
            """);
        try
        {
            var supported = GameServer.Core.World.ServerLevelAreas.Load(file);
            Assert.Contains("1_Labyrinth_OH_straight", supported);
            Assert.DoesNotContain("1_1_1", supported);
        }
        finally { File.Delete(file); }
        Assert.Contains("1_Labyrinth_OH_straight", GameServer.Core.World.ServerLevelAreas.Load(GameServer.Core.World.ServerLevelAreas.BaselineFile));
    }

    // A tier-16 Chateau (0x1d level 83) the client generated at seed 1174023763: tile hash 3728131682 in its
    // Client.txt and generation trace (2026-11-01). At its WorldAreas level (71) the topology pick differs
    // (chateau_1.dgr, not chateau_2.dgr) and so does the whole layout.
    [GameFilesFact]
    public void MapsAndMinesAreGeneratedAtTheLevelTheyArePlayedAt()
    {
        foreach (var (seed, level, hex, hash) in new[] {
            (13u, (byte)34, "2000000000000000120007200400010780800000", 3805635301u),
            (12u, (byte)34, "2000000000000000210007100100010740200000", 2409549327u),
            (1145791572u, (byte)36, "2000000006000000210007100200010C40100000", 3697733175u),
            (1099130544u, (byte)36, "20000000050000003100071001000111502100001340200000", 3436672513u) })
        {
            try
            {
                var scene = ServerLevels.PrepareDelve(seed, level, Convert.FromHexString(hex));
                Assert.NotNull(scene);
                Assert.Equal(hash, scene.TileHash);
                Assert.Same(scene, ServerLevels.For("Delve_Main", seed));
                string prefix = $"data/walkability/Delve_Main_seed{seed}";
                if (File.Exists(prefix + ".bin")) Assert.Equal(File.ReadAllBytes(prefix + ".bin"), scene.Walk);
                if (File.Exists(prefix + ".projectile.bin")) Assert.Equal(File.ReadAllBytes(prefix + ".projectile.bin"), scene.Projectile);
            }
            finally { ServerLevels.ForgetDelve(seed); }
        }

        const string chateau = "MapWorldsChateau";
        const uint chateauSeed = 1174023763;
        var atAreaLevel = ServerLevels.For(chateau, chateauSeed);
        Assert.NotNull(atAreaLevel);
        Assert.Equal(2796439874u, atAreaLevel.TileHash);

        Assert.Equal(3728131682u, ServerLevels.For(chateau, chateauSeed, 83)?.TileHash);
        Assert.Equal(chateauSeed, ServerLevels.PlayableSeed(chateau, chateauSeed, 83));
        // The lookups without a level (monster packs, heights, projectiles) get the level it is played at.
        Assert.Equal(3728131682u, ServerLevels.For(chateau, chateauSeed)?.TileHash);
    }

    [Fact]
    public void EveryExposedAtlasMapIsServerGeneratedWithRetryBudget()
    {
        var atlas = GameServer.Core.ClientTables.Table("AtlasNode");
        var worldAreas = GameServer.Core.ClientTables.Table("WorldAreas");
        var missing = new List<string>();
        int exposed = 0;
        foreach (var row in atlas)
        {
            if (row.Bool("NotOnAtlas")) continue;
            if (!row.Bool("IsNormalMap") && !row.Bool("IsUniqueMap")) continue;
            if (row.IntOrNull("Area1") is not int areaRow || areaRow < 0 || areaRow >= worldAreas.Count) continue;
            exposed++;
            string areaId = worldAreas[areaRow].Text("Id") ?? "";
            if (!ServerLevels.IsSupported(areaId)) missing.Add(areaId);
        }

        Assert.True(exposed >= 130, $"Expected all 3.29 exposed Atlas maps, found {exposed}");
        Assert.Empty(missing);
        Assert.True(ServerLevels.Replacements(1).Count() >= 64);
    }

    [GameFilesFact]
    public void ColosseumMarshesForkingRiverAndTwilightTempleResolvePlayableLayoutsAndBossPortals()
    {
        var allflame = new Dictionary<uint, int> { [22838] = 1 };

        // Colosseum & Marshes: seed 1 fails generation, so PlayableSeed must redirect to a valid layout.
        foreach (var (area, level) in new[] { ("MapWorldsColosseum", 69), ("MapWorldsMarshes", 69) })
        {
            uint seed = ServerLevels.PlayableSeed(area, 1, level, allflame, 59);
            var lvl = ServerLevels.For(area, seed, level);
            Assert.NotNull(lvl);
            Assert.True(lvl.Width > 0 && lvl.Height > 0);
            Assert.Contains(lvl.Exits, e => e.Kind == GameServer.Data.Terrain.Generation.ExitKind.Teleport && e.Target.HasValue);
        }

        // Forking River: Arena entrance teleport5 must land inside the boss arena, not collapse onto gate 0.
        uint frSeed = ServerLevels.PlayableSeed("MapWorldsForkingRiver", 1, 82, allflame, 59);
        var fr = ServerLevels.For("MapWorldsForkingRiver", frSeed, 82);
        Assert.NotNull(fr);
        var frArenaIn = Assert.Single(fr.Exits, e => e.Kind == GameServer.Data.Terrain.Generation.ExitKind.Teleport && e.Number == 5);
        var frArenaOut = Assert.Single(fr.Exits, e => e.Kind == GameServer.Data.Terrain.Generation.ExitKind.Teleport && e.Number == 6);
        Assert.NotEqual((frArenaIn.Object.X, frArenaIn.Object.Y), frArenaIn.Target);
        Assert.Equal((frArenaOut.Object.X, frArenaOut.Object.Y), frArenaIn.Target);

        // The Twilight Temple: both Solaris (tp1) and Lunaris (tp3) boss arena portals must be wired.
        uint ttSeed = ServerLevels.PlayableSeed("MapWorldsMoonTempleUnique", 1, 76, allflame, 59);
        var tt = ServerLevels.For("MapWorldsMoonTempleUnique", ttSeed, 76);
        Assert.NotNull(tt);
        Assert.Contains(tt.Exits, e => e.Kind == GameServer.Data.Terrain.Generation.ExitKind.Teleport && e.Number == 1 && e.Target.HasValue);
        Assert.Contains(tt.Exits, e => e.Kind == GameServer.Data.Terrain.Generation.ExitKind.Teleport && e.Number == 3 && e.Target.HasValue);
    }

    [GameFilesFact]
    public async Task ConcurrentModelHullLookupsAndLevelGenerationDoNotRace()
    {
        List<string> models;
        using (var zip = System.IO.Compression.ZipFile.OpenRead(GameServer.Data.Ggpk.GamePack.DefaultFile))
            models = [.. zip.Entries
                .Where(e => e.FullName.EndsWith(".ao", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.FullName)
                .Take(2000)];
        Assert.Equal(2000, models.Count);
        // Include probed .ao paths that are absent from the pack (which bypass GamePack's zip lock and
        // immediately hit TerrainCache._cache alongside live level generation and real .ao decodes).
        for (int i = 0; i < 6000; i++)
            models.Add($"Metadata/Effects/RaceProbe_{i}.ao");

        const int workers = 8;
        int chunk = models.Count / workers;
        using var start = new Barrier(workers + 1);
        var areas = new (string Area, uint Seed)[]
        {
            ("1_1_2", 101), ("1_1_3", 102), ("1_1_4_1", 103), ("1_2_1", 104),
            ("1_5_6", 1), ("1_1_2", 105), ("1_1_3", 106), ("1_2_1", 107),
        };
        var tasks = new List<Task>(workers + 1)
        {
            Task.Run(() =>
            {
                start.SignalAndWait();
                foreach (var (area, seed) in areas)
                {
                    var level = ServerLevels.For(area, seed);
                    Assert.True(level is not null, $"ServerLevels.For(\"{area}\", {seed}) failed: {ServerLevels.Error(area, seed)}");
                }
            })
        };
        for (int w = 0; w < workers; w++)
        {
            int from = w * chunk, to = from + chunk;
            tasks.Add(Task.Run(() =>
            {
                start.SignalAndWait();
                for (int i = from; i < to; i++)
                {
                    string m = models[i];
                    bool has = ServerLevels.HasModelHull(m);
                    var walk = ServerLevels.ModelWalkCells(m, 100, 100, 0f);
                    var sight = ServerLevels.ModelSightCells(m, 100, 100, 0f);
                    Assert.Equal(has, walk.Count > 0 || sight.Count > 0);
                }
            }));
        }

        await Task.WhenAll(tasks);

        // Verify legitimate hull lookup: a real model with a Hull vs one without, and empty path.
        Assert.False(ServerLevels.HasModelHull(""));
        Assert.Empty(ServerLevels.ModelWalkCells("", 100, 100, 0f));
        Assert.Empty(ServerLevels.ModelSightCells("", 100, 100, 0f));
        string? withHull = models.Take(2000).FirstOrDefault(ServerLevels.HasModelHull);
        Assert.NotNull(withHull);
        var hullWalk = ServerLevels.ModelWalkCells(withHull, 100, 100, 0f);
        Assert.NotEmpty(hullWalk);
        string? withoutHull = models.Take(2000).FirstOrDefault(m => !ServerLevels.HasModelHull(m));
        Assert.NotNull(withoutHull);
        Assert.Empty(ServerLevels.ModelWalkCells(withoutHull, 100, 100, 0f));
        Assert.Empty(ServerLevels.ModelSightCells(withoutHull, 100, 100, 0f));
    }
}
