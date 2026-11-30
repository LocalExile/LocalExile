namespace GameServer.Gateway.Tests;

public sealed class HotReloadIntegrityTests
{
    [Fact]
    public void ModHost_reload_invokes_Reloaded_outside_gate_without_deadlocking_dependent_mods_host()
    {
        string root = Path.Combine(Path.GetTempPath(), "le-hotreload-deadlock-" + Guid.NewGuid().ToString("N"));
        try
        {
            string modulesDir = Path.Combine(root, "Modules");
            string modsDir = Path.Combine(root, "Mods");
            string baseDir = Path.Combine(modulesDir, "Base");
            string userDir = Path.Combine(modsDir, "user");
            Directory.CreateDirectory(baseDir);
            Directory.CreateDirectory(userDir);

            File.WriteAllText(Path.Combine(baseDir, "module.json"), """{ "id": "Base", "version": "1.0.0" }""");
            File.WriteAllText(Path.Combine(baseDir, "Base.cs"),
                "public sealed class BaseModule : IModule { public void Load(IModuleContext module) { } }");
            File.WriteAllText(Path.Combine(userDir, "mod.json"), """{ "id": "user", "version": "1.0.0", "depends": ["Base"] }""");
            File.WriteAllText(Path.Combine(userDir, "user.cs"),
                "public sealed class UserMod : IMod { public void Load(IModContext mod) { } }");

            var lines = new List<string>();
            using var modules = new ModHost(modulesDir, lines.Add, modules: true)
            {
                Wanted = () => new HashSet<string>(["Base"], StringComparer.OrdinalIgnoreCase),
                SettingsFolder = Path.Combine(root, "data", "modules"),
            };
            using var mods = new ModHost(modsDir, lines.Add)
            {
                Modules = modules,
                SettingsFolder = Path.Combine(root, "data", "mods"),
            };
            modules.Start(watch: false);
            mods.Start(watch: false);
            Assert.True(modules.IsLoaded("Base"), string.Join("\n", lines));
            Assert.True(mods.IsLoaded("user"), string.Join("\n", lines));

            bool gateFreeDuringReloaded = false;
            modules.Reloaded += affected =>
            {
                // ServerMods.LoadMissing -> Dependency -> Modules.LoadedModule acquires modules._gate from another thread.
                // If Reloaded runs while modules._gate is held, concurrent mod + module reloads AB-BA deadlock.
                var probe = Task.Run(() => modules.IsLoaded("Base"));
                gateFreeDuringReloaded = probe.Wait(TimeSpan.FromSeconds(5)) && probe.Result;
                if (gateFreeDuringReloaded) mods.ReloadUsersOf(affected);
            };

            modules.Reload("Base");
            Assert.True(gateFreeDuringReloaded, "ModHost.Reload invoked Reloaded while still holding _gate");
            Assert.True(mods.IsLoaded("user"), string.Join("\n", lines));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task HotReload_unregisters_departed_players_and_kept_areas_drop_unloaded_rules()
    {
        var layout = new AreaLayout(0x1111, "test_area", 64, 64, 32, 32, (_, _) => true, []);
        var departing = new Player(layout, 1, 12345);
        var active = new Player(layout, 2, 12346);
        var activeReplies = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        active.Commands = new ChatCommands
        {
            Send = (_, _) => Task.CompletedTask,
            Reply = text => { activeReplies.TrySetResult(text); return Task.CompletedTask; },
        };

        HotReload.Register(departing);
        HotReload.Register(active);
        try
        {
            Assert.True(HotReload.IsRegistered(departing));
            Assert.True(HotReload.IsRegistered(active));

            // Departing player is removed immediately without waiting for any hot-reload notification.
            HotReload.Unregister(departing);
            Assert.False(HotReload.IsRegistered(departing));

            // Closed players are never registered.
            departing.Closed = true;
            HotReload.Register(departing);
            Assert.False(HotReload.IsRegistered(departing));

            // Active players still receive hot-reload messages.
            HotReload.Tell("Modules: reloaded test");
            string received = await activeReplies.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("Modules: reloaded test", received);
        }
        finally
        {
            HotReload.Unregister(departing);
            HotReload.Unregister(active);
        }

        const string game = "test-area-game", independent = "test-area-independent";
        var league = new LeagueRuntime(new GameServer.Core.Accounts.League("Test", "Test", false, false),
            new HashSet<string>([game, independent], StringComparer.OrdinalIgnoreCase));
        var first = new Player(layout, 3, 12346) { Instance = new(), LeagueModule = league };
        var returning = new Player(layout, 4, 12346) { Instance = first.Instance, LeagueModule = league };
        var frames = first.Frames;
        using var reading = new CancellationTokenSource();
        using var registration = GameEvents.AreaStarted.Add(independent, (a, _) =>
            a.Systems.Add("independent", AreaPhase.Bookkeeping, _ => { }, source: independent));
        using var original = new GameEventsTests.TestModuleContext(game);
        using var activeReload = new GameEventsTests.TestModuleContext(game);
        using var intermediate = new GameEventsTests.TestModuleContext(game);
        using var current = new GameEventsTests.TestModuleContext(game);
        try
        {
            AreaSetup.Load(original);
            frames.Attach(first, new ClientInbox(), reading);
            var initial = await NextFrame(first);
            string[] expected = initial.Where(s => ReferenceEquals(s.Source, original.Lifetime)).Select(s => s.Name).ToArray();
            Assert.Contains("wake zone", expected);
            Assert.Single(initial, s => Equals(s.Source, independent));

            // A change in another league must not run the independent module's setup a second time.
            using (GameEvents.AreaStarted.Add("other-league", (_, _) => { }))
                Assert.Single(await NextFrame(first), s => Equals(s.Source, independent));

            Unload(original);
            AreaSetup.Load(activeReload);
            var activeSystems = await NextFrame(first);
            Assert.Equal(expected, activeSystems.Where(s => ReferenceEquals(s.Source, activeReload.Lifetime)).Select(s => s.Name));
            Assert.Single(activeSystems, s => Equals(s.Source, independent));
            Assert.DoesNotContain(activeSystems, s => ReferenceEquals(s.Source, original.Lifetime));

            var stopped = frames.Wait(first, PlayerUpdateRole.MonsterAction, int.MaxValue, reading.Token);
            frames.Detach(first);
            await stopped.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(frames.Running);
            Unload(activeReload);
            AreaSetup.Load(intermediate);
            Unload(intermediate);
            AreaSetup.Load(current);

            frames.Attach(returning, new ClientInbox(), reading);
            var restored = await NextFrame(returning);
            Assert.Equal(expected, restored.Where(s => ReferenceEquals(s.Source, current.Lifetime)).Select(s => s.Name));
            Assert.Single(restored, s => Equals(s.Source, independent));
            Assert.Equal(expected.Length + 1, restored.Length);
        }
        finally
        {
            frames.Detach(first);
            frames.Detach(returning);
            Unload(original);
            Unload(activeReload);
            Unload(intermediate);
            Unload(current);
        }

        async Task<AreaSystems.AreaSystem[]> NextFrame(Player player)
        {
            await frames.Wait(player, PlayerUpdateRole.MonsterAction, Program.FrameMs, reading.Token).WaitAsync(TimeSpan.FromSeconds(5));
            return await frames.Run(() => Task.FromResult(player.Area.Systems.All.ToArray()));
        }

        static void Unload(GameEventsTests.TestModuleContext context)
        {
            if (!context.Lifetime.IsActive) return;
            context.Dispose();
            GameEventOwners.Release(context.Manifest.Id, GameEventOwners.ModuleRank);
        }
    }
}
