using System;
using System.IO;

// Targeted entry: the HyperAppleGlass optics checks on their own.
if (args.ElementAtOrDefault(0) is "glass")
{
    Environment.Exit(LiquidGlassChecks.HyperGlassCheck.Run());
    return;
}

if (args.ElementAtOrDefault(0) == "wallpaper-layout")
{
    WallpaperLayoutCheck.Run(args.ElementAtOrDefault(1) ?? "dist/pw-Progman.png",
        args.ElementAtOrDefault(2) ?? "dist/glass-layout",
        args.ElementAtOrDefault(3) ?? "22", args.ElementAtOrDefault(4) == "1");
    return;
}

if (args.ElementAtOrDefault(0) == "layout-scan")
{
    WallpaperLayoutCheck.LayoutScan(args.ElementAtOrDefault(1)!, args.ElementAtOrDefault(2)!,
        args.ElementAtOrDefault(3) ?? "dist/glass-layout");
    return;
}

if (args.ElementAtOrDefault(0) == "verify-widget")
{
    WallpaperLayoutCheck.VerifyWidget(args.ElementAtOrDefault(1)!,
        args.ElementAtOrDefault(2)!, args.ElementAtOrDefault(3)!, args.ElementAtOrDefault(4) == "live");
    return;
}

var output = Path.GetFullPath(args.FirstOrDefault() ?? "dist/glass-checks");
Directory.CreateDirectory(output);

var failures = 0;
failures += LiquidGlassChecks.HyperGlassCheck.Run();
failures += SamplingCadenceCheck.Run();
failures += GlassSamplingCheck.Run();
failures += PatchPoolCheck.Run();
if (failures > 0)
{
    Console.WriteLine($"{failures} GLASS CHECK(S) FAILED");
    Environment.Exit(1);
}
Console.WriteLine("All glass checks passed.");
