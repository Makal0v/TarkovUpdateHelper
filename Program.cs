namespace TarkovUpdateHelper;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--unmark-last")
        {
            try
            {
                var msg = CacheWriter.PatchBitmap(args[1], int.Parse(args[2]));
                Console.WriteLine(msg);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        if (args.Length >= 4 && args[0] == "--write-cache")
        {
            var resultFile = Path.Combine(Path.GetDirectoryName(args[1])!, "cache_write_result.txt");
            try
            {
                var leave = args.Length >= 5 ? int.Parse(args[4]) : 5;
                var msg = CacheWriter.Write(args[1], args[2], args[3], leave, args.Length >= 6 ? args[5] : null).Message;
                File.WriteAllText(resultFile, msg);
                Console.WriteLine(msg);
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(resultFile, "ERROR: " + ex.Message);
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new Form1());
        return 0;
    }
}
