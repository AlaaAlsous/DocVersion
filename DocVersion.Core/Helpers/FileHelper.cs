using DocVersion.Core.Models;

namespace DocVersion.Core.Helpers;

public static class FileHelper
{
    private const string FORBIDDEN_CHARACTERS = "<>:\"|?*\\";

    private static readonly HashSet<string> reservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Returns the first file or folder name in the path that Windows cannot store, or null.</summary>
    public static string? FindForbiddenName(string path) => path.Split('/').FirstOrDefault(IsForbiddenName);

    private static bool IsForbiddenName(string name) =>
        name.Length > 0 &&
        (name[^1] is '.' or ' ' ||
         name.Any(character => character < ' ' || FORBIDDEN_CHARACTERS.Contains(character)) ||
         reservedNames.Contains(name.Split('.')[0].TrimEnd()));

    public static Dictionary<string, FileMetadata> GetFolderContent(string folderPath)
    {
        var result = new Dictionary<string, FileMetadata>();

        foreach (var file in Directory.GetFiles(folderPath))
        {
            try
            {
                var fileInfo = new FileInfo(file);
                long bytes = 0;
                try { if (fileInfo.Exists) bytes = fileInfo.Length; } catch { bytes = 0; }

                result[fileInfo.Name] = new FileMetadata
                {
                    Created = fileInfo.CreationTimeUtc.ToString("yyyy-MM-dd HH:mm:ss"),
                    Changed = fileInfo.LastWriteTimeUtc.ToString("yyyy-MM-dd HH:mm:ss"),
                    IsFile = true,
                    Bytes = bytes,
                    Extension = fileInfo.Extension
                };
            }
            catch
            {
                continue;
            }
        }

        foreach (var folder in Directory.GetDirectories(folderPath))
        {
            try
            {
                var folderInfo = new DirectoryInfo(folder);
                Dictionary<string, FileMetadata>? content = null;
                try { content = GetFolderContent(folder); } catch { content = null; }

                result[folderInfo.Name] = new FileMetadata
                {
                    Created = folderInfo.CreationTimeUtc.ToString("yyyy-MM-dd HH:mm:ss"),
                    Changed = folderInfo.LastWriteTimeUtc.ToString("yyyy-MM-dd HH:mm:ss"),
                    IsFile = false,
                    Bytes = CalculateDirectorySize(folder),
                    Extension = null,
                    Content = content
                };
            }
            catch
            {
                continue;
            }
        }

        return result;
    }

    public static long CalculateDirectorySize(string folderPath)
    {
        long totalBytes = 0;
        foreach (var file in Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories))
        {
            try { totalBytes += new FileInfo(file).Length; }
            catch { }
        }
        return totalBytes;
    }

    public static void PrepareDirectoryForDelete(string folder)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(path, FileAttributes.Normal); }
            catch { }
        }
        try { File.SetAttributes(folder, FileAttributes.Normal); }
        catch { }
    }
}
