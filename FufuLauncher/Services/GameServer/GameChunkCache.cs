/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace FufuLauncher.Services.GameServer;

// The directory also belongs to HoYoPlay. Never remove it, its databases, or arbitrary files in it.
internal static class GameChunkCache
{
    // HoYoPlay's SophonLdiffReq uses ldiff for both pre_download_dir and ldiff_dir.
    public const string Patches = "ldiff";
    public const string Chunks = "chunk";

    internal sealed record Entry(string Name, long Size, DateTime LastWriteUtc);

    internal static void ValidateDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.LinkTarget != null ||
            directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Invalid chunk directory: {path}");
    }

    // Sophon uses an XXH64 and an MD5 separated by an underscore for both chunks and patches.
    internal static bool IsBlockName(string name) =>
        name.Length == 49 && name[16] == '_' &&
        name.AsSpan(0, 16).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0 &&
        name.AsSpan(17).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    internal static string BlockPath(string directory, string name)
    {
        if (!IsBlockName(name)) throw new InvalidDataException($"Invalid Sophon block: {name}");
        return Path.Combine(directory, name);
    }

    public static bool HasFiles(string directory)
    {
        ValidateDirectory(directory);
        return Directory.Exists(directory) && Directory.EnumerateFiles(directory)
            .Any(file => IsBlockName(Path.GetFileName(file)));
    }

    public static bool HasAllBlocks(string directory, IReadOnlyDictionary<string, long> blocks,
        CancellationToken token = default)
    {
        ValidateDirectory(directory);
        if (blocks.Count == 0) return false;
        foreach (var (name, size) in blocks)
        {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(BlockPath(directory, name));
            if (!file.Exists || file.Length != size || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
        }

        return true;
    }

    private static bool IsCacheFile(string name) => IsBlockName(name) ||
        (name.Length == 49 + 6 + 32 + 4 && name.AsSpan(49, 6).SequenceEqual(".fufu-") &&
         name.EndsWith(".tmp", StringComparison.Ordinal) && IsBlockName(name[..49]) &&
         Guid.TryParseExact(name.AsSpan(55, 32), "N", out _));

    public static Dictionary<string, List<Entry>> InspectGame(string gameDir)
    {
        var result = new Dictionary<string, List<Entry>>();
        foreach (string name in new[] { Patches, Chunks })
        {
            string directory = Path.Combine(gameDir, name);
            var files = Inspect(directory);
            if (files.Count > 0) result.Add(directory, files);
        }
        return result;
    }

    public static List<Entry> Inspect(string directory)
    {
        ValidateDirectory(directory);
        var entries = new List<Entry>();
        if (!Directory.Exists(directory)) return entries;

        foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
        {
            if (IsCacheFile(file.Name) && (file.Attributes & FileAttributes.ReparsePoint) == 0)
                entries.Add(new Entry(file.Name, file.Length, file.LastWriteTimeUtc));
        }
        return entries;
    }

    public static void DeleteUsed(string directory, IEnumerable<string> used)
    {
        ValidateDirectory(directory);
        foreach (var name in used)
        {
            var file = new FileInfo(BlockPath(directory, name));
            if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0)
                file.Delete();
        }
    }

    public static int Clear(string directory, IEnumerable<Entry> confirmed)
    {
        ValidateDirectory(directory);
        int skipped = 0;
        foreach (var entry in confirmed)
        {
            if (!IsCacheFile(entry.Name)) throw new InvalidDataException(entry.Name);
            try
            {
                var file = new FileInfo(Path.Combine(directory, entry.Name));
                if (!file.Exists) continue;
                if (file.Length != entry.Size || file.LastWriteTimeUtc != entry.LastWriteUtc ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    skipped++;
                    continue;
                }
                file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }
        return skipped;
    }
}
