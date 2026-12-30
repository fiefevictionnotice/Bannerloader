namespace CILauncher.Core;

public sealed record WorkshopModule(string Id, string Directory, string? Version);

/// <summary>What Steam has downloaded for the two Bloodhold Workshop items, and whether it is the live release.</summary>
public sealed record WorkshopState
{
    public static readonly WorkshopState None = new();

    public WorkshopModule? Event { get; init; }
    public WorkshopModule? Armory { get; init; }

    /// <summary>Both items are on this PC.</summary>
    public bool Subscribed => Event != null && Armory != null;

    /// <summary>Both items are here, the Event version is the live one, and the files are the feed's files.</summary>
    public bool MatchesLive { get; init; }

    /// <summary>Why MatchesLive is false, for the log.</summary>
    public string? Mismatch { get; init; }
}

/// <summary>
/// Reads the Steam Workshop copies of Bloodhold Event and Bloodhold Armory. Never writes to them.
/// Used to offer the switch from this launcher's Modules copy to the Workshop one, and only once the
/// Workshop copy is complete: deleting the Modules copy while Steam is still downloading would leave
/// the player with nothing to join with.
/// </summary>
public static class WorkshopCopy
{
    public static WorkshopState Inspect(string gamePath, string? steamPath, ModpackManifest? manifest)
    {
        var found = Find(gamePath, steamPath);
        found.TryGetValue(GameLocator.ModpackModuleId, out var eventModule);
        found.TryGetValue(GameLocator.ArmoryModuleId, out var armory);
        var state = new WorkshopState { Event = eventModule, Armory = armory };
        if (!state.Subscribed)
            return state with { Mismatch = "not both on this PC" };
        if (manifest == null)
            return state with { Mismatch = "live version unknown" };

        var mismatch = Compare(manifest, found);
        return state with { MatchesLive = mismatch == null, Mismatch = mismatch };
    }

    private static Dictionary<string, WorkshopModule> Find(string gamePath, string? steamPath)
    {
        var found = new Dictionary<string, WorkshopModule>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in GameLocator.WorkshopContentRoots(gamePath, steamPath))
        {
            IEnumerable<string> directories;
            try
            {
                directories = Directory.EnumerateDirectories(root).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var directory in directories)
            {
                var module = GameLocator.ReadModuleAt(directory);
                if (module == null || !GameLocator.IsManaged(module.Id) || found.ContainsKey(module.Id))
                    continue;
                found[module.Id] = new WorkshopModule(module.Id, Path.GetFullPath(directory), module.Version);
            }
        }

        return found;
    }

    /// <summary>
    /// Null when the Workshop copies hold the feed's release. SubModule.xml and everything under bin must be
    /// there with the feed's size, because those decide whether a server lets the player in. A few other
    /// files may differ, since the Workshop upload and the feed are not always byte for byte the same set.
    /// </summary>
    private static string? Compare(ModpackManifest manifest, Dictionary<string, WorkshopModule> modules)
    {
        var eventVersion = modules[GameLocator.ModpackModuleId].Version;
        if (!string.Equals(eventVersion, manifest.Version, StringComparison.Ordinal))
            return $"Workshop has {eventVersion ?? "no version"}, live is {manifest.Version}";

        var total = modules.Keys.ToDictionary(id => id, _ => 0, StringComparer.OrdinalIgnoreCase);
        var loose = modules.Keys.ToDictionary(id => id, _ => 0, StringComparer.OrdinalIgnoreCase);
        string? firstLoose = null;
        foreach (var file in manifest.Files)
        {
            var path = SafePaths.NormalizeModulePath(file.Path);
            var root = SafePaths.ModuleRoot(path);
            var id = root.Substring("Modules/".Length);
            if (!modules.TryGetValue(id, out var module))
                continue;

            var inside = path.Substring(root.Length + 1);
            total[id]++;
            if (SameSize(module.Directory, inside, file.Size))
                continue;
            if (IsRequired(inside))
                return "Workshop copy is missing or has another " + path;
            loose[id]++;
            firstLoose ??= path;
        }

        foreach (var id in modules.Keys)
        {
            if (total[id] == 0)
                return "the feed lists no files for " + id;
            if (loose[id] > Math.Max(2, total[id] / 100))
                return $"{loose[id]} of {total[id]} {id} files are missing or differ, first {firstLoose}";
        }

        return null;
    }

    private static bool IsRequired(string pathInsideModule)
        => pathInsideModule.Equals("SubModule.xml", StringComparison.OrdinalIgnoreCase)
           || pathInsideModule.StartsWith("bin/", StringComparison.OrdinalIgnoreCase);

    private static bool SameSize(string moduleDirectory, string pathInsideModule, long size)
    {
        try
        {
            var info = new FileInfo(SafePaths.CombineUnderRoot(moduleDirectory, pathInsideModule));
            return info.Exists && info.Length == size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }
}

public static partial class GameLocator
{
    /// <summary>The module in this folder, read from its SubModule.xml. Null when there is none.</summary>
    public static InstalledModule? ReadModuleAt(string directory) => TryReadModule(directory);
}
