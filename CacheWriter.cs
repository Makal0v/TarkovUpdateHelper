using System.Text;
using System.Text.RegularExpressions;

namespace TarkovUpdateHelper;

internal sealed record CacheWriteResult(string CachePath, string? BackupPath, int ChunkCount, int Marked, int Left, bool CreatedNew, int FooterLength)
{
    public string Message => $"已写入缓存: {CachePath} (chunks={ChunkCount}, marked={Marked}, left={Left}, footer={FooterLength})";
}

internal static class CacheWriter
{
    // 尾部 = 41 字节头（magic 28 + 4 + int32 1 + 1 + int32 chunkSize）+ 位图。
    // 位图长度 = ceil(分块数/8)，因此尾部长度随分块数变化：EFT 1954 块 = 286，EFT: Arena 1370 块 = 213。
    public const int HeaderLength = 41;
    public const int TailProbe = 4096;
    public const int MaxLeaveChunks = 200;
    private const string Magic = "MULTICHANNEL_DOWNLOADER_FILE";

    /// <summary>
    /// 把已下载的 .update 负载按启动器缓存格式写入 Temp 下的 .bsgu.mcd（负载 + 尾部头 + 位图）。
    /// 位图全满时启动器会卡在“等待中”，所以至少留 1 块未完成分块让它自己补下。
    /// </summary>
    public static CacheWriteResult Write(string updatePath, string tempFolder, string urlPath, int leaveChunks = 5, string? cacheFileNameHint = null)
    {
        if (!File.Exists(updatePath)) throw new FileNotFoundException("更新文件不存在", updatePath);
        if (!Directory.Exists(tempFolder)) throw new DirectoryNotFoundException(tempFolder);
        var prefix = BuildPrefix(urlPath);
        var cachePath = FindCacheFile(tempFolder, urlPath);
        var createNew = false;
        byte[] footer;
        int chunkSize;
        if (cachePath is null)
        {
            // 启动器每次启动都会删掉 Temp 里的 .mcd。若日志里提到过缓存文件名，就按已知格式直接新建一份。
            var hint = Path.GetFileName(cacheFileNameHint ?? string.Empty);
            if (hint.Length == 0 || !hint.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !hint.EndsWith(".mcd", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("未找到启动器生成的缓存文件（需先在启动器开始更新并暂停）");
            cachePath = Path.Combine(tempFolder, hint);
            createNew = true;
            chunkSize = 5 * 1024 * 1024;
            footer = Array.Empty<byte>();
        }
        else
        {
            (footer, chunkSize) = ReadFooter(cachePath);
        }
        var payloadLength = new FileInfo(updatePath).Length;
        if (!createNew)
        {
            // 替换已有缓存前先确认暂存的 .update 与启动器这份 .mcd 的负载大小一致，避免写出对不上号的缓存。
            var cachedPayload = new FileInfo(cachePath).Length - footer.Length;
            if (cachedPayload != payloadLength)
                throw new InvalidDataException($"暂存的 .update 与启动器当前缓存不匹配（{payloadLength:N0} 字节 vs 缓存负载 {cachedPayload:N0} 字节）。请删掉 Temp 里的 .mcd 后重新在启动器里点更新，或重新下载 .update。");
        }
        var chunkCount = (int)((payloadLength + chunkSize - 1) / chunkSize);
        var needBitmap = (chunkCount + 7) / 8;
        if (createNew)
        {
            footer = new byte[HeaderLength + needBitmap];
            Encoding.ASCII.GetBytes(Magic, footer);
            BitConverter.GetBytes(1).CopyTo(footer, 32);
            BitConverter.GetBytes(chunkSize).CopyTo(footer, 37);
        }
        else if (footer.Length < HeaderLength + needBitmap)
        {
            throw new InvalidDataException("分块数超出位图容量");
        }
        var footerLength = footer.Length;
        var leave = Math.Clamp(leaveChunks, 1, Math.Max(1, chunkCount - 1));
        var newFooter = (byte[])footer.Clone();
        Array.Clear(newFooter, HeaderLength, footerLength - HeaderLength);
        var marked = Math.Max(0, chunkCount - leave);
        for (var i = 0; i < marked; i++) newFooter[HeaderLength + i / 8] |= (byte)(1 << (i % 8));
        var newPath = cachePath + ".new";
        using (var src = File.OpenRead(updatePath))
        using (var dst = new FileStream(newPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan))
        {
            src.CopyTo(dst);
            dst.Write(newFooter, 0, newFooter.Length);
        }
        // 备份放在 Temp 同卷（改名即可）；旧实现放在暂存目录旁边，跨盘时会复制整份负载。
        if (createNew)
        {
            File.Move(newPath, cachePath);
            return new CacheWriteResult(cachePath, null, chunkCount, marked, chunkCount - marked, true, footerLength);
        }
        var backup = Path.Combine(tempFolder, Path.GetFileName(cachePath) + ".bak");
        File.Move(cachePath, backup, overwrite: true);
        try { File.Move(newPath, cachePath); }
        catch
        {
            try { if (File.Exists(backup)) File.Move(backup, cachePath, overwrite: true); } catch { }
            throw;
        }
        return new CacheWriteResult(cachePath, backup, chunkCount, marked, chunkCount - marked, false, footerLength);
    }

    /// <summary>缓存文件名前缀：{game}_live_<from>-<to>.（游戏取自 URL，EFT 与 Arena 互不干扰）。</summary>
    private static string BuildPrefix(string urlPath)
    {
        var ver = Regex.Match(urlPath, @"/updates/(?<from>[0-9.]+)-(?<to>[0-9.]+)_");
        if (!ver.Success) throw new InvalidDataException("链接不是 updates/<from>-<to>_... 形式");
        var gm = Regex.Match(urlPath, @"^/(?<game>eft|arena)/client/live/");
        var game = gm.Success ? gm.Groups["game"].Value.ToLowerInvariant() : "eft";
        return $"{game}_live_{ver.Groups["from"].Value}-{ver.Groups["to"].Value}.";
    }

    /// <summary>找与链接对应的现有启动器缓存（.bsgu.mcd）；没有则返回 null。</summary>
    public static string? FindCacheFile(string tempFolder, string urlPath)
    {
        if (!Directory.Exists(tempFolder)) return null;
        var prefix = BuildPrefix(urlPath);
        return Directory.EnumerateFiles(tempFolder, prefix + "*")
            .FirstOrDefault(f => f.EndsWith(".mcd", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>在 .mcd 尾部找 magic，返回尾部（头 + 位图）和分块大小。尾部长度随分块数变化。</summary>
    private static (byte[] Footer, int ChunkSize) ReadFooter(string mcdPath)
    {
        using var file = new FileStream(mcdPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length < HeaderLength) throw new InvalidDataException("缓存文件太小");
        var probe = (int)Math.Min(file.Length, TailProbe);
        var tail = new byte[probe];
        file.Seek(-probe, SeekOrigin.End);
        file.ReadExactly(tail);
        var idx = FindMagic(tail);
        if (idx < 0 || probe - idx < HeaderLength) throw new InvalidDataException("缓存文件尾部格式标记不匹配");
        var footer = new byte[probe - idx];
        Array.Copy(tail, idx, footer, 0, footer.Length);
        var chunkSize = BitConverter.ToInt32(footer, 37);
        if (chunkSize <= 0) chunkSize = 5 * 1024 * 1024;
        return (footer, chunkSize);
    }

    private static int FindMagic(byte[] buf)
    {
        var magic = Encoding.ASCII.GetBytes(Magic);
        for (var i = 0; i <= buf.Length - magic.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < magic.Length; j++)
                if (buf[i + j] != magic[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    public static string PatchBitmap(string mcdPath, int leaveLast)
    {
        using var fs = new FileStream(mcdPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        if (fs.Length < HeaderLength) throw new InvalidDataException("缓存文件太小");
        var probe = (int)Math.Min(fs.Length, TailProbe);
        var tail = new byte[probe];
        fs.Seek(-probe, SeekOrigin.End);
        fs.ReadExactly(tail);
        var idx = FindMagic(tail);
        if (idx < 0 || probe - idx < HeaderLength) throw new InvalidDataException("缓存文件尾部格式标记不匹配");
        var footer = new byte[probe - idx];
        Array.Copy(tail, idx, footer, 0, footer.Length);
        var footerLength = footer.Length;
        var chunkSize = BitConverter.ToInt32(footer, 37);
        if (chunkSize <= 0) chunkSize = 5 * 1024 * 1024;
        var payloadLength = fs.Length - footerLength;
        var chunkCount = (int)((payloadLength + chunkSize - 1) / chunkSize);
        if (footerLength < HeaderLength + (chunkCount + 7) / 8) throw new InvalidDataException("位图容量不足");
        Array.Clear(footer, HeaderLength, footerLength - HeaderLength);
        var done = Math.Max(0, chunkCount - Math.Max(0, leaveLast));
        for (var i = 0; i < done; i++) footer[HeaderLength + i / 8] |= (byte)(1 << (i % 8));
        fs.Seek(-footerLength, SeekOrigin.End);
        fs.Write(footer, 0, footerLength);
        fs.Flush();
        return $"位图已更新: 完成 {done}/{chunkCount} 块，留 {chunkCount - done} 块待启动器下载";
    }
}
