using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;

static class Game
{
    const string AppId = "1943730", RelGame = "common/Wicked Island/WickedIsland";

    /// --game <folder> (the install folder, "Wicked Island"); otherwise the game is looked up in every Steam library.
    public static string? Override;
    static string? gameDir;
    public static string GameDir => gameDir ??= FindGame();

    /// The game's own folder of presets and saves (it may not exist yet).
    public static string SavedDir
    {
        get
        {
            const string rel = "WickedIsland/Saved";
            if (OperatingSystem.IsWindows())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), rel);
            var steamapps = Path.GetFullPath(Path.Combine(GameDir, "../../.."));
            return Path.Combine(steamapps, "compatdata", AppId, "pfx/drive_c/users/steamuser/AppData/Local", rel);
        }
    }

    /// The installed build according to Steam's manifest; null when the game isn't in a Steam library.
    public static string? Build
    {
        get
        {
            var manifest = Path.GetFullPath(Path.Combine(GameDir, $"../../../appmanifest_{AppId}.acf"));
            if (!File.Exists(manifest)) return null;
            return File.ReadLines(manifest).Select(l => l.Split('"')).FirstOrDefault(p => p.Length >= 4 && p[1] == "buildid")?[3];
        }
    }

    static string FindGame()
    {
        static bool IsGame(string d) => Directory.Exists(Path.Combine(d, "Content/Paks"));
        if (Override is { } o)
        {
            foreach (var d in new[] { o, Path.Combine(o, "WickedIsland") }) if (IsGame(d)) return Path.GetFullPath(d);
            throw new DirectoryNotFoundException($"{o} doesn't look like the game: no WickedIsland/Content/Paks in it");
        }
        foreach (var lib in SteamLibraries())
        {
            var d = Path.Combine(lib, "steamapps", RelGame);
            if (IsGame(d)) return d;
        }
        throw new DirectoryNotFoundException("Wicked Island wasn't found in any Steam library; pass --game \"<.../steamapps/common/Wicked Island>\"");
    }

    /// Steam's own folder and the libraries listed in its libraryfolders.vdf (native and Flatpak Steam, Windows).
    static IEnumerable<string> SteamLibraries()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] roots = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam")]
            : [home + "/.local/share/Steam", home + "/.steam/steam", home + "/.var/app/com.valvesoftware.Steam/.local/share/Steam"];
        foreach (var root in roots)
        {
            yield return root;
            var vdf = Path.Combine(root, "steamapps/libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            foreach (var line in File.ReadLines(vdf))   //   "path"   "/mnt/games/SteamLibrary"
            {
                var parts = line.Split('"');
                if (parts.Length >= 4 && parts[1] == "path") yield return parts[3].Replace("\\\\", "\\");
            }
        }
    }

    /// The repository's tools folder when run from a build in it; null in the packaged version (tools/package.sh).
    static readonly string? ToolsDir = FindToolsDir();
    static string? FindToolsDir()
    {
        var d = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
        return File.Exists(Path.Combine(d, "wi-export/wi-export.csproj")) ? d : null;
    }
    /// The packaged version's folder: the exporter is in its subfolder "exporter".
    static string PackageDir => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    /// Mappings and the Oodle library
    public static string CacheDir => ToolsDir is { } t ? Path.Combine(t, ".cache") : PackageDir;
    public static string ModelsDir => ToolsDir is { } t ? Path.GetFullPath(Path.Combine(t, "../models")) : Path.Combine(PackageDir, "models");

    public static DefaultFileProvider Mount()
    {
        var usmap = Path.Combine(CacheDir, "WickedIsland.usmap");
        if (!File.Exists(usmap)) throw new FileNotFoundException($"missing {usmap}: dump the game's mappings with UE4SS first (see the README)");
        var oodle = Path.Combine(CacheDir, OodleHelper.OODLE_NAME_LINUX);
        if (!File.Exists(oodle)) { Directory.CreateDirectory(CacheDir); var p = oodle; OodleHelper.DownloadOodleDll(ref p); oodle = p; }
        OodleHelper.Initialize(oodle);

        // WI_PAKS_DIR: another Paks folder (e.g. links to the game's containers + a mod, to read the game as it is modded)
        var paks = Environment.GetEnvironmentVariable("WI_PAKS_DIR") ?? Path.Combine(GameDir, "Content/Paks");
        var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly,
            new VersionContainer(EGame.GAME_UE5_8), StringComparer.OrdinalIgnoreCase);
        provider.MappingsContainer = new FileUsmapTypeMappingsProvider(usmap);
        provider.ReadScriptData = Environment.GetEnvironmentVariable("WI_SCRIPT") == "1";   // blueprint bytecode in "dump"
        provider.Initialize();
        provider.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        provider.PostMount();
        return provider;
    }

    /// "/Game/Foo/Bar.Bar" or "WickedIsland/Content/Foo/Bar" -> "WickedIsland/Content/Foo/Bar"
    public static string PackagePath(string p)
    {
        p = p.Trim();
        var q = p.IndexOf('\''); if (q >= 0) p = p[(q + 1)..].TrimEnd('\'');
        var dot = p.LastIndexOf('.'); if (dot > p.LastIndexOf('/')) p = p[..dot];
        if (p.StartsWith("/Game/")) p = "WickedIsland/Content/" + p["/Game/".Length..];
        return p.TrimStart('/');
    }
}
