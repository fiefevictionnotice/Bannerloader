namespace CILauncher.Core;

/// <summary>
/// Takes the launcher's copy of both mods out of the game's Modules folder, so a Workshop or manual copy is
/// the only one left. Touches nothing but Modules/BHMod, Modules/BH.Armory and this launcher's install record.
/// </summary>
public static class ModpackRemover
{
    public sealed record Result(int Files, long Bytes, IReadOnlyList<string> Folders);

    public static readonly string[] ModuleIds = { GameLocator.ModpackModuleId, GameLocator.ArmoryModuleId };

    /// <summary>The folders that Remove would delete, for the confirmation text.</summary>
    public static IReadOnlyList<string> Existing(string gamePath)
        => ModuleIds
            .Select(id => SafePaths.CombineUnderRoot(Path.GetFullPath(gamePath), "Modules/" + id))
            .Where(Directory.Exists)
            .ToList();

    public static Result Remove(string gamePath)
    {
        if (!GameLocator.IsGameRoot(gamePath))
            throw new InvalidOperationException("The game folder is not set.");

        var files = 0;
        long bytes = 0;
        var removed = new List<string>();
        foreach (var folder in Existing(gamePath))
        {
            var info = new DirectoryInfo(folder);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                // A link to somewhere else (Vortex, a manual junction): drop the link, leave what it points at.
                Directory.Delete(folder, false);
                removed.Add(folder);
                continue;
            }

            foreach (var file in info.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                files++;
                bytes += file.Length;
                if ((file.Attributes & FileAttributes.ReadOnly) != 0)
                    file.Attributes &= ~FileAttributes.ReadOnly;
            }

            Directory.Delete(folder, true);
            removed.Add(folder);
        }

        var record = InstallRecordStore.PathFor(gamePath);
        if (File.Exists(record))
            File.Delete(record);
        return new Result(files, bytes, removed);
    }
}
