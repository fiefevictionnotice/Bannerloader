namespace CILauncher.Core;

/// <summary>Where the mod files are written: the game folder. The feed lists them as Modules/&lt;module&gt;/...</summary>
public sealed class InstallTarget
{
    public required string Root { get; init; }

    /// <summary>Module id to folders on this PC that may already hold some of its files. Read only.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? LocalCopies { get; init; }

    public static InstallTarget Game(string gamePath, IReadOnlyDictionary<string, IReadOnlyList<string>>? localCopies = null)
        => new() { Root = Path.GetFullPath(gamePath), LocalCopies = localCopies };

    public string Map(string manifestPath) => SafePaths.NormalizeModulePath(manifestPath);

    public string Absolute(string manifestPath)
        => SafePaths.CombineUnderRoot(Root, Map(manifestPath));

    /// <summary>Same file, same size, in another copy of the module. The caller still has to check the hash.</summary>
    public IEnumerable<string> LocalCandidates(ModpackFile file)
    {
        if (LocalCopies == null)
            yield break;
        var path = Map(file.Path);
        var root = SafePaths.ModuleRoot(path);
        if (!LocalCopies.TryGetValue(root.Substring("Modules/".Length), out var folders))
            yield break;

        var own = Absolute(file.Path);
        foreach (var folder in folders)
        {
            var candidate = SafePaths.CombineUnderRoot(folder, path.Substring(root.Length + 1));
            if (candidate.Equals(own, StringComparison.OrdinalIgnoreCase))
                continue;
            if (File.Exists(candidate) && new FileInfo(candidate).Length == file.Size)
                yield return candidate;
        }
    }

    public IReadOnlyList<string> ManagedDirectories(ModpackManifest manifest)
        => manifest.Files
            .Select(file => SafePaths.ModuleRoot(file.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(relative => SafePaths.CombineUnderRoot(Root, relative))
            .ToList();
}
