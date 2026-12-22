using System.Globalization;
using System.Text;

namespace DeskCanvas.DataSources.Harness;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
            // 非交互终端可能不支持设置编码。
        }

        var mode = args.Length > 0 ? args[0].Trim().TrimStart('-').ToLowerInvariant() : "live";
        try
        {
            switch (mode)
            {
                case "selftest":
                case "test":
                    return await SelfTests.RunAsync();

                case "live":
                case "watch":
                    return await LiveRunner.RunLiveAsync(ParseSeconds(args, defaultValue: 0), snapshotOnly: false);

                case "once":
                    return await LiveRunner.RunLiveAsync(ParseSeconds(args, defaultValue: 4), snapshotOnly: true);

                case "diagnose":
                case "diag":
                    return await LiveRunner.RunDiagnoseAsync();

                case "help":
                case "h":
                case "?":
                case "":
                    LiveRunner.PrintHelp();
                    return 0;

                default:
                    Console.Error.WriteLine($"未知模式：{args[0]}");
                    LiveRunner.PrintHelp();
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"未处理异常：{ex.GetType().Name}: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    private static int ParseSeconds(string[] args, int defaultValue)
    {
        for (var i = 1; i < args.Length; i++)
        {
            if ((args[i] == "--seconds" || args[i] == "-s") && i + 1 < args.Length
                && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
                && seconds >= 0)
            {
                return seconds;
            }
        }

        return defaultValue;
    }
}
