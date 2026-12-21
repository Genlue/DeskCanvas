using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using DeskCanvas.Core;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Core.Models.Attributes;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Locales;
using GridSettings = DeskCanvas.Core.Models.Settings.Grid;
using SettingsWindow = DeskCanvas.Views.Settings;

namespace DeskCanvas.Services;

public sealed partial class GlassUiBridgeService
{
    private JsonObject BuildProfilesList()
    {
        var arr = new JsonArray();
        foreach (var name in profileService.GetProfiles()) arr.Add(name);
        return new JsonObject
        {
            ["active"] = profileService.GetActiveProfile(),
            ["profiles"] = arr,
        };
    }

    private async Task<JsonNode> SwitchProfileAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return new JsonObject { ["switched"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.SwitchProfile(name);
        });

        return new JsonObject { ["switched"] = ok, ["active"] = profileService.GetActiveProfile() };
    }

    private async Task<JsonNode> CreateProfileAsync(JsonObject? @params)
    {
        var name = @params?["name"]?.GetValue<string>()?.Trim();
        var copyCurrent = @params?["copyCurrent"]?.GetValue<bool>() ?? true;
        if (string.IsNullOrWhiteSpace(name))
            return new JsonObject { ["created"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.CreateProfile(name, copyCurrent);
        });

        return BuildProfilesList().Also(o => o["created"] = ok);
    }

    private async Task<JsonNode> DuplicateProfileAsync(JsonObject? @params)
    {
        var sourceName = @params?["sourceName"]?.GetValue<string>()?.Trim();
        var newName = @params?["newName"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(sourceName) || string.IsNullOrWhiteSpace(newName))
            return new JsonObject { ["duplicated"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.DuplicateProfile(sourceName, newName);
        });

        return BuildProfilesList().Also(o => o["duplicated"] = ok);
    }

    private async Task<JsonNode> RenameProfileAsync(JsonObject? @params)
    {
        var oldName = @params?["oldName"]?.GetValue<string>()?.Trim();
        var newName = @params?["newName"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName))
            return new JsonObject { ["renamed"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.RenameProfile(oldName, newName);
        });

        return BuildProfilesList().Also(o => o["renamed"] = ok);
    }

    private async Task<JsonNode> DeleteProfileAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return new JsonObject { ["deleted"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.DeleteProfile(name);
        });

        return BuildProfilesList().Also(o => o["deleted"] = ok);
    }

    private async Task<JsonNode> OpenWallpaperAlignAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            new Views.WallpaperAlignDialog(appSettingsProvider).Show();
        });
        return new JsonObject { ["opened"] = true };
    }

    private async Task<JsonNode> ResetGlassFaceAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cur = appSettingsProvider.Get();
            var g = cur.Theme.EffectiveLiquidGlass with { FaceOpacity = 100, FaceGain = 100, FaceFill = 100 };
            var updated = cur with { Theme = cur.Theme with { LiquidGlass = g.Normalize() } };
            appSettingsProvider.Save(updated);
            themeService.Apply(updated);
        });
        return BuildSettingsSnapshot();
    }

    private async Task<JsonNode> ResetLiquidGlassAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cur = appSettingsProvider.Get();
            var updated = cur with { Theme = cur.Theme with { LiquidGlass = new LiquidGlassSettings() } };
            appSettingsProvider.Save(updated);
            themeService.Apply(updated);
        });
        return BuildSettingsSnapshot();
    }

    private async Task<JsonNode> RefreshGlassWallpaperAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Views.Controls.LiquidGlassSurface.RefreshAll();
        });
        return new JsonObject { ["refreshed"] = true };
    }

    private static readonly System.Net.Http.HttpClient RegionHttp = new(DeskCanvas.Core.Services.ProxySettings.CreateHandler())
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private async Task<JsonNode> SearchRegionAsync(string? query)
    {
        var q = (query ?? string.Empty).Trim();
        var arr = new JsonArray();
        if (string.IsNullOrEmpty(q)) return new JsonObject { ["results"] = arr };

        // Offline China place index first so county-level districts can be chosen as default region.
        var localHits = DeskCanvas.Runtime.ChinaPlaceIndex.Search(q, 8);
        if (localHits.Count > 0)
        {
            foreach (var place in localHits)
            {
                arr.Add(new JsonObject
                {
                    ["name"] = place.Name,
                    ["subtitle"] = place.RegionLabel,
                    ["latitude"] = place.Latitude,
                    ["longitude"] = place.Longitude,
                });
            }
            return new JsonObject { ["results"] = arr };
        }

        var lang = System.Threading.Thread.CurrentThread.CurrentUICulture.TwoLetterISOLanguageName;
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(q)}&count=8&language={Uri.EscapeDataString(lang)}&format=json";
        using var resp = await RegionHttp.GetAsync(url).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in results.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var admin1 = item.TryGetProperty("admin1", out var a1) ? a1.GetString() ?? string.Empty : string.Empty;
                var country = item.TryGetProperty("country", out var co) ? co.GetString() ?? string.Empty : string.Empty;
                var lat = item.TryGetProperty("latitude", out var la) ? la.GetDouble() : 0;
                var lon = item.TryGetProperty("longitude", out var lo) ? lo.GetDouble() : 0;
                var sub = string.Join(" · ", new[] { admin1, country }.Where(x => !string.IsNullOrWhiteSpace(x)));
                arr.Add(new JsonObject
                {
                    ["name"] = name,
                    ["subtitle"] = sub,
                    ["latitude"] = lat,
                    ["longitude"] = lon,
                });
            }
        }
        return new JsonObject { ["results"] = arr };
    }

    private async Task<JsonNode> SetDefaultRegionAsync(JsonObject? @params)
    {
        var name = (@params?["name"]?.GetValue<string>() ?? string.Empty).Trim();
        var lat = @params?["latitude"]?.GetValue<double>() ?? 0;
        var lon = @params?["longitude"]?.GetValue<double>() ?? 0;
        if (string.IsNullOrEmpty(name)) throw new ArgumentException("地区名称不能为空");

        var region = new DefaultRegion(name, lat, lon);
        if (!region.IsValid) throw new ArgumentException("经纬度无效");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cur = appSettingsProvider.Get();
            appSettingsProvider.Save(cur with { DefaultRegion = region.Normalized() });
        });
        return BuildSettingsSnapshot();
    }

    private async Task<JsonNode> ClearDefaultRegionAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cur = appSettingsProvider.Get();
            appSettingsProvider.Save(cur with { DefaultRegion = null });
        });
        return BuildSettingsSnapshot();
    }

    private JsonObject OpenSystemUrl(string? urlOrKind)
    {
        var baseUpdate = appSettingsProvider.Get().EffectiveUpdateUrl;
        var repoRoot = ResolveRepositoryWebUrl(baseUpdate);

        var target = urlOrKind switch
        {
            // The configured update source is the api.github.com releases JSON endpoint by default;
            // "releases"/"repo" belong to the human-facing repository page, never the raw API URL.
            "releases" => repoRoot,
            "repo" => repoRoot,
            "issues" => repoRoot.TrimEnd('/') + "/issues",
            "upstream" => "https://github.com/creewick/uWidgets",
            _ => urlOrKind,
        };
        if (string.IsNullOrWhiteSpace(target) || (!target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            return new JsonObject { ["opened"] = false };
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            return new JsonObject { ["opened"] = true };
        }
        catch (Exception ex)
        {
            return new JsonObject { ["opened"] = false, ["error"] = ex.Message };
        }
    }

    /// <summary>
    /// Converts the configured update source into the browser-facing GitHub repository URL.
    /// <c>https://api.github.com/repos/{owner}/{repo}/releases/latest</c> and
    /// <c>https://github.com/{owner}/{repo}/releases/...</c> both map to
    /// <c>https://github.com/{owner}/{repo}</c>.
    /// </summary>
    private static string ResolveRepositoryWebUrl(string? updateUrl)
    {
        const string fallback = "https://github.com/Genlue/DeskCanvas";
        if (string.IsNullOrWhiteSpace(updateUrl)) return fallback;

        var raw = updateUrl.Trim();
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return fallback;

        if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            var segs = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length >= 3 && segs[0].Equals("repos", StringComparison.OrdinalIgnoreCase))
                return $"https://github.com/{segs[1]}/{segs[2]}";
            return fallback;
        }

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
        {
            var segs = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length >= 2)
                return $"https://github.com/{segs[0]}/{segs[1]}";
            return fallback;
        }

        // Non-GitHub custom source: drop any releases API/page suffix.
        var idx = raw.IndexOf("/releases", StringComparison.OrdinalIgnoreCase);
        return idx > "https://".Length ? raw[..idx] : raw;
    }

    private static JsonArray GetRunningProcesses()
    {
        var arr = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in FocusWatchService.EnumerateWindowedProcesses())
        {
            if (string.IsNullOrWhiteSpace(proc.Name) || !seen.Add(proc.Name))
                continue;
            arr.Add(new JsonObject
            {
                ["name"] = proc.Name,
                ["title"] = proc.Title ?? string.Empty,
            });
        }
        return arr;
    }

    private static JsonObject GetSystemFonts()
    {
        var arr = new JsonArray();
        foreach (var font in SystemFonts.GetFonts())
        {
            if (!string.IsNullOrWhiteSpace(font))
                arr.Add(font);
        }
        return new JsonObject { ["fonts"] = arr };
    }

    private static JsonObject GetSystemTimeZones()
    {
        var now = DateTimeOffset.UtcNow;
        var arr = new JsonArray();
        foreach (var tz in TimeZoneInfo.GetSystemTimeZones()
                     .OrderBy(t => t.BaseUtcOffset)
                     .ThenBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var offsetMinutes = (int)Math.Round(tz.GetUtcOffset(now).TotalMinutes);
            arr.Add(new JsonObject
            {
                ["id"] = tz.Id,
                ["displayName"] = tz.DisplayName,
                ["offsetMinutes"] = offsetMinutes,
            });
        }
        return new JsonObject { ["timeZones"] = arr };
    }

    private static JsonObject GetSystemBrowsers()
    {
        var arr = new JsonArray();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var browser in WebBrowsers.Detect())
        {
            var path = browser.Path ?? string.Empty;
            var baseId = !string.IsNullOrWhiteSpace(path)
                ? Path.GetFileNameWithoutExtension(path).ToLowerInvariant()
                : browser.Name.ToLowerInvariant().Replace(' ', '-');
            if (string.IsNullOrWhiteSpace(baseId))
                baseId = "browser";

            var id = baseId;
            var suffix = 2;
            while (!seenIds.Add(id))
            {
                id = $"{baseId}-{suffix++}";
            }

            arr.Add(new JsonObject
            {
                ["id"] = id,
                ["name"] = browser.Name,
                ["path"] = path,
            });
        }
        return new JsonObject { ["browsers"] = arr };
    }

    private JsonObject OpenSystemFolder(string? kind)
    {
        var folder = kind switch
        {
            "cache" => Const.CacheFolder,
            "profiles" => Const.ProfilesFolder,
            "widgets" => Const.WidgetsFolder,
            "spotlight" => appSettingsProvider.Get().EffectiveLauncher.EffectiveFolder,
            _ => Const.DataFolder,
        };

        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true,
            });
            return new JsonObject { ["opened"] = true, ["path"] = folder };
        }
        catch (Exception ex)
        {
            return new JsonObject { ["opened"] = false, ["error"] = ex.Message };
        }
    }

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderOpenDialog
    {
        [PreserveSig] int Show([In] IntPtr parent);
        void SetFileTypes([In] uint cFileTypes, [In] IntPtr rgFilterSpec);
        void SetFileTypeIndex([In] uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise([In] IntPtr pfde, out uint pdwCookie);
        void Unadvise([In] uint dwCookie);
        void SetOptions([In] uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder([In] IntPtr psi);
        void SetFolder([In] IntPtr psi);
        void GetFolder(out IntPtr ppsi);
        void GetCurrentSelection(out IntPtr ppsi);
        void SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult([MarshalAs(UnmanagedType.Interface)] out IFolderShellItem ppsi);
        void AddPlace([In] IntPtr psi, int fdap);
        void SetDefaultExtension([In, MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close([MarshalAs(UnmanagedType.Error)] int hr);
        void SetClientGuid([In] ref Guid guid);
        void ClearClientData();
        void SetFilter([In] IntPtr pFilter);
        void GetResults(out IntPtr ppenum);
        void GetSelectedItems(out IntPtr ppsai);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderShellItem
    {
        void BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
        void GetParent(out IFolderShellItem ppsi);
        void GetDisplayName([In] uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes([In] uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IFolderShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FolderOpenDialogCoClass { }

    private static Task<JsonObject> PickFolderAsync(string? title)
    {
        var tcs = new TaskCompletionSource<JsonObject>();
        var thread = new Thread(() =>
        {
            try
            {
                var dialog = (IFolderOpenDialog)new FolderOpenDialogCoClass();
                dialog.GetOptions(out uint options);
                const uint FOS_PICKFOLDERS = 0x00000020;
                const uint FOS_FORCEFILESYSTEM = 0x00000040;
                const uint FOS_PATHMUSTEXIST = 0x00000800;
                const uint SIGDN_FILESYSPATH = 0x80058000;
                dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
                if (!string.IsNullOrWhiteSpace(title))
                    dialog.SetTitle(title);

                var hr = dialog.Show(IntPtr.Zero);
                if (hr == 0)
                {
                    dialog.GetResult(out var item);
                    if (item != null)
                    {
                        item.GetDisplayName(SIGDN_FILESYSPATH, out var selectedPath);
                        if (!string.IsNullOrWhiteSpace(selectedPath))
                        {
                            tcs.TrySetResult(new JsonObject { ["picked"] = true, ["path"] = selectedPath });
                            return;
                        }
                    }
                }
                tcs.TrySetResult(new JsonObject { ["picked"] = false, ["path"] = "" });
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new JsonObject { ["picked"] = false, ["path"] = "", ["error"] = ex.Message });
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct COMDLG_FILTERSPEC
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string pszName;
        [MarshalAs(UnmanagedType.LPWStr)] public string pszSpec;
    }

    private static Task<JsonObject> PickImageFileAsync(string? title)
    {
        var tcs = new TaskCompletionSource<JsonObject>();
        var thread = new Thread(() =>
        {
            IntPtr filterPtr = IntPtr.Zero;
            var specs = new COMDLG_FILTERSPEC[]
            {
                new() { pszName = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif)", pszSpec = "*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif" },
                new() { pszName = "所有文件 (*.*)", pszSpec = "*.*" },
            };
            try
            {
                var dialog = (IFolderOpenDialog)new FolderOpenDialogCoClass();
                dialog.GetOptions(out uint options);
                const uint FOS_FORCEFILESYSTEM = 0x00000040;
                const uint FOS_PATHMUSTEXIST = 0x00000800;
                const uint FOS_FILEMUSTEXIST = 0x00001000;
                const uint SIGDN_FILESYSPATH = 0x80058000;
                dialog.SetOptions(options | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST);

                int structSize = Marshal.SizeOf<COMDLG_FILTERSPEC>();
                filterPtr = Marshal.AllocCoTaskMem(structSize * specs.Length);
                for (int i = 0; i < specs.Length; i++)
                {
                    Marshal.StructureToPtr(specs[i], IntPtr.Add(filterPtr, i * structSize), false);
                }
                dialog.SetFileTypes((uint)specs.Length, filterPtr);
                dialog.SetFileTypeIndex(1);

                if (!string.IsNullOrWhiteSpace(title))
                    dialog.SetTitle(title);

                var hr = dialog.Show(IntPtr.Zero);
                if (hr == 0)
                {
                    dialog.GetResult(out var item);
                    if (item != null)
                    {
                        item.GetDisplayName(SIGDN_FILESYSPATH, out var selectedPath);
                        if (!string.IsNullOrWhiteSpace(selectedPath))
                        {
                            tcs.TrySetResult(new JsonObject { ["picked"] = true, ["path"] = selectedPath });
                            return;
                        }
                    }
                }
                tcs.TrySetResult(new JsonObject { ["picked"] = false, ["path"] = "" });
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new JsonObject { ["picked"] = false, ["path"] = "", ["error"] = ex.Message });
            }
            finally
            {
                if (filterPtr != IntPtr.Zero)
                {
                    int structSize = Marshal.SizeOf<COMDLG_FILTERSPEC>();
                    for (int i = 0; i < specs.Length; i++)
                    {
                        Marshal.DestroyStructure<COMDLG_FILTERSPEC>(IntPtr.Add(filterPtr, i * structSize));
                    }
                    Marshal.FreeCoTaskMem(filterPtr);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler([In] IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, [Out] out IntPtr ppv);
        void GetPropertyStore([In] int flags, [In] ref Guid riid, [Out] out IntPtr ppv);
        void GetPropertyDescriptionList([In] IntPtr keyType, [In] ref Guid riid, [Out] out IntPtr ppv);
        void GetAttributes([In] int attribFlags, [In] uint sfgaoMask, [Out] out uint psfgaoAttribs);
        void GetCount([Out] out uint pdwNumItems);
        void GetItemAt([In] uint dwIndex, [MarshalAs(UnmanagedType.Interface)] out IFolderShellItem ppsi);
    }

    private static Task<JsonObject> PickFilesAsync(string? title, bool imagesOnly)
    {
        var tcs = new TaskCompletionSource<JsonObject>();
        var thread = new Thread(() =>
        {
            IntPtr filterPtr = IntPtr.Zero;
            var specs = imagesOnly
                ? new[]
                {
                    new COMDLG_FILTERSPEC { pszName = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif)", pszSpec = "*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif" },
                    new COMDLG_FILTERSPEC { pszName = "所有文件 (*.*)", pszSpec = "*.*" },
                }
                : new[]
                {
                    new COMDLG_FILTERSPEC { pszName = "所有文件 (*.*)", pszSpec = "*.*" },
                };
            try
            {
                var dialog = (IFolderOpenDialog)new FolderOpenDialogCoClass();
                dialog.GetOptions(out uint options);
                const uint FOS_ALLOWMULTISELECT = 0x00000200;
                const uint FOS_FORCEFILESYSTEM = 0x00000040;
                const uint FOS_PATHMUSTEXIST = 0x00000800;
                const uint FOS_FILEMUSTEXIST = 0x00001000;
                const uint SIGDN_FILESYSPATH = 0x80058000;
                dialog.SetOptions(options | FOS_ALLOWMULTISELECT | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST);

                int structSize = Marshal.SizeOf<COMDLG_FILTERSPEC>();
                filterPtr = Marshal.AllocCoTaskMem(structSize * specs.Length);
                for (int i = 0; i < specs.Length; i++)
                {
                    Marshal.StructureToPtr(specs[i], IntPtr.Add(filterPtr, i * structSize), false);
                }
                dialog.SetFileTypes((uint)specs.Length, filterPtr);
                dialog.SetFileTypeIndex(1);

                if (!string.IsNullOrWhiteSpace(title))
                    dialog.SetTitle(title);

                var hr = dialog.Show(IntPtr.Zero);
                var paths = new JsonArray();
                if (hr == 0)
                {
                    dialog.GetResults(out var arrayPtr);
                    if (arrayPtr != IntPtr.Zero)
                    {
                        try
                        {
                            var array = (IShellItemArray)Marshal.GetObjectForIUnknown(arrayPtr);
                            try
                            {
                                array.GetCount(out uint count);
                                for (uint i = 0; i < count; i++)
                                {
                                    try
                                    {
                                        array.GetItemAt(i, out var item);
                                        if (item == null) continue;
                                        try
                                        {
                                            item.GetDisplayName(SIGDN_FILESYSPATH, out var selectedPath);
                                            if (!string.IsNullOrWhiteSpace(selectedPath))
                                                paths.Add(selectedPath);
                                        }
                                        finally
                                        {
                                            try { Marshal.ReleaseComObject(item); } catch { }
                                        }
                                    }
                                    catch { }
                                }
                            }
                            finally
                            {
                                try { Marshal.ReleaseComObject(array); } catch { }
                            }
                        }
                        finally
                        {
                            Marshal.Release(arrayPtr);
                        }
                    }
                }
                tcs.TrySetResult(new JsonObject { ["picked"] = paths.Count > 0, ["paths"] = paths });
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new JsonObject { ["picked"] = false, ["paths"] = new JsonArray(), ["error"] = ex.Message });
            }
            finally
            {
                if (filterPtr != IntPtr.Zero)
                {
                    int structSize = Marshal.SizeOf<COMDLG_FILTERSPEC>();
                    for (int i = 0; i < specs.Length; i++)
                    {
                        Marshal.DestroyStructure<COMDLG_FILTERSPEC>(IntPtr.Add(filterPtr, i * structSize));
                    }
                    Marshal.FreeCoTaskMem(filterPtr);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    private static JsonObject ListImagesInFolder(string? folder)
    {
        var arr = new JsonArray();
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif",
            };
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
                             .Where(f => exts.Contains(Path.GetExtension(f)))
                             .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    arr.Add(file);
                }
            }
            catch { }
        }
        return new JsonObject { ["paths"] = arr };
    }

}
