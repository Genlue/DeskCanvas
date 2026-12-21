using System.Diagnostics;
using System.Globalization;
using DeskCanvas.Runtime;
using DeskCanvas.Services;
using DeskWidgets.Models;

namespace DeskWidgets.Services;

public enum DriveKind
{
    System = 0,
    LocalDisk = 1,
    Removable = 2,
    Network = 3,
}

public sealed record DriveEntry(
    string RootPath,
    string DriveLetter,
    string DisplayName,
    string FormatBadge,
    DriveKind Kind,
    long TotalBytes,
    long FreeBytes,
    long UsedBytes,
    double UsedFraction,
    int UsedPercent);

public static class StorageService
{
    public static async Task<IReadOnlyList<DriveEntry>> QueryDrivesAsync(
        StorageModel model,
        string owner,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SharedDriveSnapshot>? snapshots;
        try
        {
            using var lease = await SharedDataServices.Storage.AcquireAsync(owner, cancellationToken).ConfigureAwait(false);
            snapshots = lease.Snapshot.Value;
        }
        catch
        {
            return [];
        }

        if (snapshots == null || snapshots.Count == 0)
            return [];

        string systemRoot = string.Empty;
        try
        {
            systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? string.Empty;
        }
        catch { }

        HashSet<string>? hidden = model.HiddenDrives is { Count: > 0 }
            ? new HashSet<string>(model.HiddenDrives.Select(NormalizeDriveKey), StringComparer.OrdinalIgnoreCase)
            : null;

        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        var list = new List<DriveEntry>(snapshots.Count);

        foreach (var drive in snapshots)
        {
            var type = drive.DriveType;
            if (type != DriveType.Fixed &&
                !(model.ShowRemovableDrives && type == DriveType.Removable) &&
                !(model.ShowNetworkDrives && type == DriveType.Network))
            {
                continue;
            }

            if (drive.TotalBytes <= 0)
                continue;

            var rootPath = drive.Name;
            var driveLetter = rootPath.TrimEnd('\\', '/');
            if (hidden != null &&
                (hidden.Contains(NormalizeDriveKey(rootPath)) || hidden.Contains(NormalizeDriveKey(driveLetter))))
            {
                continue;
            }

            var total = drive.TotalBytes;
            var free = Math.Clamp(drive.FreeBytes, 0L, total);
            var used = Math.Clamp(total - free, 0L, total);
            var fraction = Math.Clamp((double)used / total, 0.0, 1.0);
            var percent = (int)Math.Round(fraction * 100.0);

            var isSystem = !string.IsNullOrEmpty(systemRoot) &&
                           string.Equals(rootPath.TrimEnd('\\'), systemRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

            var kind = isSystem
                ? DriveKind.System
                : type switch
                {
                    DriveType.Removable => DriveKind.Removable,
                    DriveType.Network => DriveKind.Network,
                    _ => DriveKind.LocalDisk,
                };

            var fallbackLabel = kind switch
            {
                DriveKind.System => isZh ? "系统" : "System",
                DriveKind.Removable => isZh ? "可移动磁盘" : "Removable",
                DriveKind.Network => isZh ? "网络磁盘" : "Network",
                _ => isZh ? "本地磁盘" : "Local Disk",
            };

            var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? fallbackLabel : drive.VolumeLabel.Trim();
            var format = string.IsNullOrWhiteSpace(drive.DriveFormat) ? string.Empty : drive.DriveFormat.Trim().ToUpperInvariant();

            list.Add(new DriveEntry(
                RootPath: rootPath,
                DriveLetter: driveLetter,
                DisplayName: label,
                FormatBadge: format,
                Kind: kind,
                TotalBytes: total,
                FreeBytes: free,
                UsedBytes: used,
                UsedFraction: fraction,
                UsedPercent: percent));
        }

        return list
            .OrderBy(d => (int)d.Kind)
            .ThenBy(d => d.DriveLetter, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<DriveEntry> CreatePreviewDrives()
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        const long gb = 1024L * 1024L * 1024L;
        return
        [
            new DriveEntry("C:\\", "C:", isZh ? "系统" : "System", "NTFS", DriveKind.System, 512 * gb, 148 * gb, 364 * gb, 0.71, 71),
            new DriveEntry("D:\\", "D:", isZh ? "工作盘" : "Data", "NTFS", DriveKind.LocalDisk, 1024 * gb, 430 * gb, 594 * gb, 0.58, 58),
            new DriveEntry("E:\\", "E:", isZh ? "媒体库" : "Media", "NTFS", DriveKind.LocalDisk, 2048 * gb, 310 * gb, 1738 * gb, 0.85, 85),
        ];
    }

    public static string NormalizeDriveKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        return key.Trim().TrimEnd('\\', '/').ToUpperInvariant();
    }

    public static string FormatBytes(long bytes, bool compact = false)
    {
        if (bytes <= 0) return compact ? "0G" : "0 GB";
        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;
        const double tb = gb * 1024.0;

        if (bytes >= tb)
        {
            var val = bytes / tb;
            var s = val >= 10 ? $"{val:0.#}" : $"{val:0.##}";
            return compact ? $"{s}T" : $"{s} TB";
        }

        if (bytes >= gb)
        {
            var val = bytes / gb;
            var s = val >= 100 ? $"{val:0}" : $"{val:0.#}";
            return compact ? $"{s}G" : $"{s} GB";
        }

        if (bytes >= mb)
        {
            var val = bytes / mb;
            return compact ? $"{val:0}M" : $"{val:0} MB";
        }

        return compact ? "<1M" : "< 1 MB";
    }

    public static string FormatMetric(DriveEntry d, StorageTextFormat format, bool compact = false)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        return format switch
        {
            StorageTextFormat.UsedAndTotal => $"{FormatBytes(d.UsedBytes, compact)} / {FormatBytes(d.TotalBytes, compact)}",
            StorageTextFormat.Percentage => $"{d.UsedPercent}%",
            _ => compact
                ? FormatBytes(d.FreeBytes, true)
                : (isZh ? $"{FormatBytes(d.FreeBytes)} 可用" : $"{FormatBytes(d.FreeBytes)} free"),
        };
    }

    public static void TryOpenInExplorer(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) return;
        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(rootPath)) return;
                Process.Start(new ProcessStartInfo
                {
                    FileName = rootPath,
                    UseShellExecute = true,
                });
            }
            catch { }
        });
    }
}
