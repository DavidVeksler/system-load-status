using System.IO;

namespace SystemLoad.Sensors;

internal static class FolderSize
{
    // Use the length returned by directory enumeration. Never open file contents or follow junctions.
    public static async Task<(long? Bytes, bool Partial)> MeasureAsync(string folder, CancellationToken token)
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) return (null, true);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        long total = 0;
        bool partial = false;
        int entries = 0;
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var item in dir.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (item is DirectoryInfo child) pending.Push(child);
                    else if (item is FileInfo file) total += file.Length;
                    if (++entries % 1000 == 0) await Task.Delay(20, token);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { partial = true; }
        }
        return (total, partial);
    }
}
