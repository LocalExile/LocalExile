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
    public async Task HotReload_unregisters_departed_players_and_notifies_active_players()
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
    }
}
