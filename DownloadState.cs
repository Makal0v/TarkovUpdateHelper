using System.Globalization;
using System.Text;

namespace TarkovUpdateHelper;

internal sealed class DownloadStateInfo
{
    public long Total { get; init; }
    public long End { get; init; }
    public int ChunkSize { get; init; }
    public string? UrlPath { get; init; }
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
            if (parts.Length < 4 || (parts[0] != "v1" && parts[0] != "v2")) return null;
            var total = long.Parse(parts[1]["total=".Length..], CultureInfo.InvariantCulture);
            var end = long.Parse(parts[2]["end=".Length..], CultureInfo.InvariantCulture);
            var chunk = int.Parse(parts[3]["chunk=".Length..], CultureInfo.InvariantCulture);
            string? urlPath = null;
            if (parts.Length >= 5 && parts[4].StartsWith("url=", StringComparison.Ordinal))
                urlPath = Uri.UnescapeDataString(parts[4]["url=".Length..]);
            var info = new DownloadStateInfo { Total = total, End = end, ChunkSize = chunk, UrlPath = urlPath };
            for (var n = 1; n < lines.Length; n++)
                if (int.TryParse(lines[n], NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) && idx >= 0) info.Done.Add(idx);
            return info;
        }
        catch { return null; }
    }

    public static void Reset(string partialPath, long total, long end, int chunkSize, string? urlPath = null)
    {
        lock (Sync)
        {
            var path = PathFor(partialPath);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var urlPart = string.IsNullOrEmpty(urlPath) ? "" : $" url={Uri.EscapeDataString(urlPath)}";
            File.WriteAllText(path, $"v2 total={total} end={end} chunk={chunkSize}{urlPart}\n", Encoding.UTF8);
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

internal sealed record StagedPatchMeta(string UrlPath, long Total, long DownloadEnd, int LeaveChunks);

/// <summary>
/// 已完成暂存 .update 的配套元数据（放在 .update 旁边，文件名 .update.meta）。
/// 只有元数据与当前补丁路径、总长度、已下载范围及留块数全部匹配时，排队预下载才会安全复用。
/// </summary>
internal static class StagedPatchMetaStore
{
    public static string PathFor(string updatePath) => updatePath + ".meta";

    public static void Save(string updatePath, StagedPatchMeta meta)
    {
        var path = PathFor(updatePath);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var content = $"v1\nurl={meta.UrlPath}\ntotal={meta.Total.ToString(CultureInfo.InvariantCulture)}\nend={meta.DownloadEnd.ToString(CultureInfo.InvariantCulture)}\nleave={meta.LeaveChunks.ToString(CultureInfo.InvariantCulture)}\n";
        File.WriteAllText(path, content, Encoding.UTF8);
    }

    public static StagedPatchMeta? Load(string updatePath)
    {
        try
        {
            var path = PathFor(updatePath);
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path);
            if (lines.Length < 5 || lines[0].Trim() != "v1") return null;
            string? url = null;
            long total = -1, end = -1;
            int leave = -1;
            foreach (var raw in lines.Skip(1))
            {
                if (raw.StartsWith("url=", StringComparison.Ordinal)) url = raw[4..];
                else if (raw.StartsWith("total=", StringComparison.Ordinal)) long.TryParse(raw[6..], NumberStyles.Integer, CultureInfo.InvariantCulture, out total);
                else if (raw.StartsWith("end=", StringComparison.Ordinal)) long.TryParse(raw[4..], NumberStyles.Integer, CultureInfo.InvariantCulture, out end);
                else if (raw.StartsWith("leave=", StringComparison.Ordinal)) int.TryParse(raw[6..], NumberStyles.Integer, CultureInfo.InvariantCulture, out leave);
            }
            if (string.IsNullOrEmpty(url) || total <= 0 || end <= 0 || leave < 0) return null;
            return new StagedPatchMeta(url, total, end, leave);
        }
        catch { return null; }
    }

    public static bool CanReuse(string updatePath, string urlPath, long total, long downloadEnd, int leaveChunks)
    {
        if (!File.Exists(updatePath) || File.Exists(updatePath + ".partial")) return false;
        if (new FileInfo(updatePath).Length != total) return false;
        var meta = Load(updatePath);
        if (meta is null) return false;
        return string.Equals(meta.UrlPath, urlPath, StringComparison.OrdinalIgnoreCase)
            && meta.Total == total
            && meta.DownloadEnd == downloadEnd
            && meta.LeaveChunks == leaveChunks;
    }

    /// <summary>
    /// 写缓存前校验暂存文件与配套 .meta：拒绝补丁路径不符，或当前留块数小于实际已下载范围（避免把占位字节标为已完成）。
    /// </summary>
    public static string? ValidateForWrite(string updatePath, string urlPath, int requestedLeave, long launcherChunkSize = 5 * 1024 * 1024)
    {
        if (!File.Exists(updatePath)) return "暂存的 .update 文件不存在。";
        var metaPath = PathFor(updatePath);
        if (!File.Exists(metaPath))
            return "暂存文件缺少配套元数据（.meta），无法确认已下载范围与留块数，为避免写入未完成占位字节，请重新下载该补丁。";
        var meta = Load(updatePath);
        if (meta is null)
            return "暂存元数据文件（.meta）已损坏或格式无效，无法确认已完成范围，请重新下载。";
        if (!string.Equals(meta.UrlPath, urlPath, StringComparison.OrdinalIgnoreCase))
            return $"暂存元数据与当前补丁不匹配（{meta.UrlPath} vs {urlPath}），请重新下载。";
        var fileLen = new FileInfo(updatePath).Length;
        if (fileLen != meta.Total)
            return $"暂存文件长度与元数据不符（{fileLen:N0} vs {meta.Total:N0}），请重新下载。";
        var totalChunks = (meta.Total + launcherChunkSize - 1) / launcherChunkSize;
        var neededEnd = Math.Min(meta.Total, Math.Max(0, totalChunks - Math.Max(1, requestedLeave)) * launcherChunkSize);
        if (meta.DownloadEnd < neededEnd)
            return $"当前留块数（{requestedLeave}）小于暂存文件实际已下载范围对应的留块数（{meta.LeaveChunks}）。\n为避免把未下载的占位字节标成已完成，请将「留块数」调回至少 {meta.LeaveChunks}，或重新下载该补丁。";
        return null;
    }

    public static void Delete(string updatePath)
    {
        try { var p = PathFor(updatePath); if (File.Exists(p)) File.Delete(p); } catch { }
    }
}
