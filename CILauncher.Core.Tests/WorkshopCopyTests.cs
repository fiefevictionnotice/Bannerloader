using CILauncher.Core;
using Xunit;

namespace CILauncher.Core.Tests;

public class WorkshopCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bml-workshop-" + Guid.NewGuid().ToString("N"));
    private readonly string _steam;
    private readonly string _game;
    private readonly ModpackManifest _manifest = new() { Version = "v2.9.0" };

    public WorkshopCopyTests()
    {
        _steam = Path.Combine(_root, "Steam");
        _game = Path.Combine(_steam, "steamapps", "common", "Mount & Blade II Bannerlord");
        Directory.CreateDirectory(Path.Combine(_game, "bin", "Win64_Shipping_Client"));
        File.WriteAllText(Path.Combine(_steam, "steam.exe"), "");
        File.WriteAllText(Path.Combine(_game, "bin", "Win64_Shipping_Client", "Bannerlord.exe"), "");
        Directory.CreateDirectory(Path.Combine(_game, "Modules", "Native"));
        File.WriteAllText(Path.Combine(_game, "Modules", "Native", "SubModule.xml"), "<Module><Id value=\"Native\"/></Module>");

        // The feed's release: what a complete Workshop copy has to hold.
        Add("BHMod", "SubModule.xml", Xml("BHMod", "v2.9.0"));
        Add("BHMod", "bin/Win64_Shipping_Client/BHMod.dll", "event code");
        Add("BHMod", "ModuleData/strings.xml", "strings");
        Add("BHMod", "rgl_log_test.txt", "only in the feed");
        Add("BH.Armory", "SubModule.xml", Xml("BH.Armory", "v1.1.0"));
        Add("BH.Armory", "AssetPackages/armor.tpac", "armor");
        Add("BH.Armory", "SceneObj/map/scene.xscene", "scene");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    [Fact]
    public void Complete_workshop_copy_of_the_live_version_matches()
    {
        WriteWorkshop("3856008777", "BHMod");
        WriteWorkshop("3856008327", "BH.Armory");
        // The old HCA item sits beside them and must not be taken for the Armory.
        Directory.CreateDirectory(Path.Combine(WorkshopRoot, "3745005399"));
        File.WriteAllText(Path.Combine(WorkshopRoot, "3745005399", "SubModule.xml"), Xml("HCAMod.Armory", "v1.0.6"));

        var state = WorkshopCopy.Inspect(_game, _steam, _manifest);

        Assert.True(state.Subscribed);
        Assert.True(state.MatchesLive, state.Mismatch);
        Assert.Equal("v2.9.0", state.Event!.Version);
        Assert.EndsWith("3856008327", state.Armory!.Directory);
    }

    [Fact]
    public void A_few_files_that_are_not_code_may_differ()
    {
        WriteWorkshop("3856008777", "BHMod");
        WriteWorkshop("3856008327", "BH.Armory");
        File.Delete(Path.Combine(WorkshopRoot, "3856008777", "rgl_log_test.txt"));
        File.WriteAllText(Path.Combine(WorkshopRoot, "3856008327", "SceneObj", "map", "shader_cache.bin"), "made by the game");

        Assert.True(WorkshopCopy.Inspect(_game, _steam, _manifest).MatchesLive);
    }

    [Fact]
    public void Only_one_of_the_two_items_is_not_enough()
    {
        WriteWorkshop("3856008777", "BHMod");

        var state = WorkshopCopy.Inspect(_game, _steam, _manifest);

        Assert.False(state.Subscribed);
        Assert.False(state.MatchesLive);
    }

    [Fact]
    public void Older_workshop_version_does_not_match()
    {
        WriteWorkshop("3856008777", "BHMod");
        WriteWorkshop("3856008327", "BH.Armory");
        File.WriteAllText(Path.Combine(WorkshopRoot, "3856008777", "SubModule.xml"), Xml("BHMod", "v2.8.6"));

        var state = WorkshopCopy.Inspect(_game, _steam, _manifest);

        Assert.True(state.Subscribed);
        Assert.False(state.MatchesLive);
        Assert.Contains("v2.8.6", state.Mismatch);
    }

    [Fact]
    public void Download_still_running_does_not_match()
    {
        WriteWorkshop("3856008777", "BHMod");
        WriteWorkshop("3856008327", "BH.Armory");
        // Steam has made the folder and the SubModule.xml, the code is not there yet.
        File.Delete(Path.Combine(WorkshopRoot, "3856008777", "bin", "Win64_Shipping_Client", "BHMod.dll"));
        Assert.False(WorkshopCopy.Inspect(_game, _steam, _manifest).MatchesLive);

        // The code is there but half written.
        File.WriteAllText(Path.Combine(WorkshopRoot, "3856008777", "bin", "Win64_Shipping_Client", "BHMod.dll"), "eve");
        Assert.False(WorkshopCopy.Inspect(_game, _steam, _manifest).MatchesLive);
    }

    [Fact]
    public void Armory_with_most_files_missing_does_not_match()
    {
        WriteWorkshop("3856008777", "BHMod");
        WriteWorkshop("3856008327", "BH.Armory");
        for (var index = 0; index < 4; index++)
            Add("BH.Armory", $"AssetPackages/more{index}.tpac", "not downloaded yet");

        var state = WorkshopCopy.Inspect(_game, _steam, _manifest);

        Assert.False(state.MatchesLive);
        Assert.Contains("BH.Armory", state.Mismatch);
    }

    [Fact]
    public void Unknown_live_version_never_matches()
    {
        WriteWorkshop("3856008777", "BHMod");
        WriteWorkshop("3856008327", "BH.Armory");

        var state = WorkshopCopy.Inspect(_game, _steam, null);

        Assert.True(state.Subscribed);
        Assert.False(state.MatchesLive);
    }

    private string WorkshopRoot => Path.Combine(_steam, "steamapps", "workshop", "content", "261550");

    private readonly Dictionary<string, string> _content = new();

    private void Add(string module, string path, string text)
    {
        var full = "Modules/" + module + "/" + path;
        _content[full] = text;
        _manifest.Files.Add(new ModpackFile { Path = full, Size = text.Length, Sha256 = "aa" });
    }

    private void WriteWorkshop(string item, string module)
    {
        var prefix = "Modules/" + module + "/";
        foreach (var pair in _content.Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var target = Path.Combine(WorkshopRoot, item, pair.Key.Substring(prefix.Length).Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, pair.Value);
        }
    }

    private static string Xml(string id, string version)
        => $"<Module><Name value=\"{id}\"/><Id value=\"{id}\"/><Version value=\"{version}\"/></Module>";
}
