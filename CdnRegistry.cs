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
