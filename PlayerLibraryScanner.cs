using System.IO;
using System.Text.RegularExpressions;

namespace SpotiFetch;

/// <summary>Finds MP3s in the configured library that may be missing from history.json.</summary>
internal static class PlayerLibraryScanner
{
    private static readonly Regex DuplicateSuffix = new(@" \(\d+\)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static List<DownloadTrack> Scan(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory)) return [];

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var result = new List<DownloadTrack>();
        var folderNumbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> paths;
        try { paths = Directory.EnumerateFiles(rootDirectory, "*.mp3", options).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(); }
        catch (IOException) { return result; }
        catch (UnauthorizedAccessException) { return result; }

        foreach (var path in paths)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0) continue;

                var folder = info.DirectoryName ?? rootDirectory;
                folderNumbers.TryGetValue(folder, out var number);
                number++;
                folderNumbers[folder] = number;

                var baseName = DuplicateSuffix.Replace(Path.GetFileNameWithoutExtension(info.Name), "");
                var separator = baseName.LastIndexOf(" - ", StringComparison.Ordinal);
                var title = separator > 0 ? baseName[..separator].Trim() : baseName.Trim();
                var artist = separator > 0 && separator + 3 < baseName.Length ? baseName[(separator + 3)..].Trim() : "";
                if (title.Length == 0) continue;

                result.Add(new DownloadTrack
                {
                    Number = number,
                    Title = title,
                    Artist = artist,
                    Status = "Concluído",
                    Progress = 100,
                    FilePath = info.FullName,
                    FileSizeBytes = info.Length,
                    CompletedAt = info.LastWriteTime
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return result;
    }
}
