namespace GameServer.Gateway.Tests;

public class ModuleReloadInputTests
{
    [Fact]
    public void Published_modules_watch_custom_assembly_paths_and_script_inputs_but_not_runtime_state()
    {
        string root = Path.Combine(Path.GetTempPath(), "module-with-custom-layout");
        bool Input(string path) => ModHost.IsModuleInput(root, "plugins/runtime.dll", Path.Combine(root, path));
        Assert.False(Input("status.txt"));
        Assert.False(Input("logs/status.txt"));
        Assert.False(Input("state/save.json"));
        foreach (string change in new[] { "plugins", "plugins/runtime.dll", "plugins/runtime.pdb", "module.json", "Rules.cs" })
            Assert.True(Input(change), change);
    }

    [Fact]
    public void ModScripts_sources_include_root_and_server_subfolders_but_exclude_client()
    {
        string root = Path.Combine(Path.GetTempPath(), "mod-scripts-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Server"));
        Directory.CreateDirectory(Path.Combine(root, "Client"));
        try
        {
            string shared = Path.Combine(root, "Contract.cs");
            string server = Path.Combine(root, "Server", "Mod.cs");
            string client = Path.Combine(root, "Client", "ClientMod.cs");
            File.WriteAllText(shared, "// shared");
            File.WriteAllText(server, "// server");
            File.WriteAllText(client, "// client");

            string[] sources = ModScripts.Sources(root);
            Assert.Contains(shared, sources);
            Assert.Contains(server, sources);
            Assert.DoesNotContain(client, sources);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
