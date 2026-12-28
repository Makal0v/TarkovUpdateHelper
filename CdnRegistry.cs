using System.Globalization;
using System.Text;

namespace TarkovUpdateHelper;

internal sealed class CdnRegistryEntry
{
    public string Host { get; set; } = "";
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
}

internal static class CdnRegistry
{
    // 内置默认节点（历史日志里出现过、实测可用）。新用户 / 清过记录也能直接选这些节点。
    private static readonly string[] DefaultHosts =
    {
        "cdn-11.eft-store.com",
        "cdn-14.eft-store.com",
        "node06-102.eft-store.com",
        "node06-103.eft-store.com",
        "node06-104.eft-store.com",
        "node06-105.eft-store.com",
        "node06-106.eft-store.com",
        "node06-107.eft-store.com",
        "node06-108.eft-store.com",
        "node06-109.eft-store.com",
        "node06-113.eft-store.com",
        "node06-114.eft-store.com",
    };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TarkovUpdateHelper");
    public static string FilePath => Path.Combine(Folder, "cdn_hosts.tsv");

    public static List<CdnRegistryEntry> Load()
    {
        var list = new List<CdnRegistryEntry>();
        try
        {
            if (!File.Exists(FilePath)) return list;
            foreach (var raw in File.ReadAllLines(FilePath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var parts = line.Split('\t');
                if (parts.Length == 0 || parts[0].Trim().Length == 0) continue;
                DateTime.TryParseExact(parts.Length > 1 ? parts[1] : "", "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first);
                DateTime.TryParseExact(parts.Length > 2 ? parts[2] : "", "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last);
                list.Add(new CdnRegistryEntry { Host = parts[0].Trim(), FirstSeen = first, LastSeen = last });
            }
        }
        catch { }
        return list;
    }

    public static List<string> Merge(IEnumerable<string> hosts)
    {
        var entries = Load();
        var byHost = entries.ToDictionary(e => e.Host, StringComparer.OrdinalIgnoreCase);
        var now = DateTime.Now;
        foreach (var raw in DefaultHosts)
        {
            var h = raw.ToLowerInvariant();
            if (byHost.ContainsKey(h)) continue;
            var seed = new CdnRegistryEntry { Host = h, FirstSeen = now, LastSeen = now };
            entries.Add(seed);
            byHost[h] = seed;
        }
        foreach (var raw in hosts)
        {
            var host = raw.Trim().ToLowerInvariant();
            if (host.Length == 0) continue;
            if (byHost.TryGetValue(host, out var existing)) existing.LastSeen = now;
            else
            {
                var entry = new CdnRegistryEntry { Host = host, FirstSeen = now, LastSeen = now };
                entries.Add(entry);
                byHost[host] = entry;
            }
        }
        try { Save(entries); } catch { }
        return entries.OrderBy(e => e.Host, StringComparer.OrdinalIgnoreCase).Select(e => e.Host).ToList();
    }

    private static void Save(IEnumerable<CdnRegistryEntry> entries)
    {
        Directory.CreateDirectory(Folder);
        var sb = new StringBuilder();
        sb.AppendLine("# Tarkov Update Helper - CDN 记录（自动维护，可手工编辑）");
        sb.AppendLine("# host\tfirstSeen\tlastSeen");
        foreach (var e in entries.OrderBy(e => e.Host, StringComparer.OrdinalIgnoreCase))
            sb.AppendLine($"{e.Host}\t{e.FirstSeen:yyyy-MM-dd HH:mm:ss}\t{e.LastSeen:yyyy-MM-dd HH:mm:ss}");
        File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
    }
}
