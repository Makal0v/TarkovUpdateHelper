using System.Globalization;
using System.Text;

namespace TarkovUpdateHelper;

internal sealed class DownloadStateInfo
{
    public long Total { get; init; }
    public long End { get; init; }
    public int ChunkSize { get; init; }
    public HashSet<int> Done { get; init; } = new();

    public long DoneBytes
    {
        get
        {
            long bytes = 0;
            foreach (var i in Done)
            {
                if (i < 0) continue;
                var start = (long)i * ChunkSize;
                if (start >= End) continue;
                bytes += Math.Min(ChunkSize, End - start);
            }
            return bytes;
        }
    }
}

/// <summary>
/// 下载进度文件（放在 .partial 旁边）：头一行记录 total/end/chunk，之后每完成一块追加一行分块序号。
/// 用来支持暂停、断线后接着下（断点续传）。
/// </summary>
internal static class DownloadState
{
    private static readonly object Sync = new();

    public static string PathFor(string partialPath) => partialPath + ".state";

    public static DownloadStateInfo? Load(string partialPath)
    {
        try
        {
            var path = PathFor(partialPath);
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0) return null;
            var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4 || parts[0] != "v1") return null;
            var total = long.Parse(parts[1]["total=".Length..], CultureInfo.InvariantCulture);
            var end = long.Parse(parts[2]["end=".Length..], CultureInfo.InvariantCulture);
            var chunk = int.Parse(parts[3]["chunk=".Length..], CultureInfo.InvariantCulture);
            var info = new DownloadStateInfo { Total = total, End = end, ChunkSize = chunk };
            for (var n = 1; n < lines.Length; n++)
                if (int.TryParse(lines[n], NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) && idx >= 0) info.Done.Add(idx);
            return info;
        }
        catch { return null; }
    }

    public static void Reset(string partialPath, long total, long end, int chunkSize)
    {
        lock (Sync)
        {
            var path = PathFor(partialPath);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, $"v1 total={total} end={end} chunk={chunkSize}\n", Encoding.UTF8);
        }
    }

    public static void AppendChunk(string partialPath, int index)
    {
        lock (Sync)
        {
            try { File.AppendAllText(PathFor(partialPath), index.ToString(CultureInfo.InvariantCulture) + "\n", Encoding.UTF8); }
            catch { }
        }
    }

    public static void Delete(string partialPath)
    {
        lock (Sync) { try { var p = PathFor(partialPath); if (File.Exists(p)) File.Delete(p); } catch { } }
    }
}
