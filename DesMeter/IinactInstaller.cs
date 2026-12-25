using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DesMeter;

internal static class IinactInstaller
{
    private const string InternalName = "IINACT";

    internal static volatile bool Busy;
    internal static volatile bool Failed;
    internal static volatile string Status = string.Empty;

    internal static void StartInstall()
    {
        if (Busy) return;
        Busy = true;
        Failed = false;
        Status = "Adding IINACT repository and installing...";
        _ = Task.Run(InstallAsync);
    }

    private static async Task InstallAsync()
    {
        try
        {
            var asm = Plugin.PluginInterface.GetType().Assembly;

            var http = GetService(asm, "Dalamud.Networking.Http.HappyHttpClient");
            var repoType = asm.GetType("Dalamud.Plugin.Internal.Types.PluginRepository", throwOnError: true)!;
            var repo = Activator.CreateInstance(repoType, http, IinactLink.RepoUrl, true)
                       ?? throw new InvalidOperationException("Could not create PluginRepository.");

            var reloadTask = (Task)repoType.GetMethod("ReloadAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                                           .Invoke(repo, null)!;
            await reloadTask.ConfigureAwait(false);

            var master = repoType.GetProperty("PluginMaster", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?
                                 .GetValue(repo) as IEnumerable;
            object? manifest = null;
            if (master != null)
            {
                foreach (var entry in master)
                {
                    if (entry == null) continue;
                    var name = GetPropOrField(entry, "InternalName") as string;
                    if (string.Equals(name, InternalName, StringComparison.OrdinalIgnoreCase))
                    {
                        manifest = entry;
                        break;
                    }
                }
            }

            if (manifest == null)
                throw new InvalidOperationException("IINACT entry not found in repository feed.");

            var cfg = GetService(asm, "Dalamud.Configuration.Internal.DalamudConfiguration");
            var repoList = GetPropOrField(cfg, "ThirdRepoList") as IList
                           ?? throw new InvalidOperationException("ThirdRepoList unavailable.");

            var hasRepo = false;
            foreach (var item in repoList)
            {
                var url = GetPropOrField(item, "Url") as string;
                if (SameUrl(url, IinactLink.RepoUrl))
                {
                    hasRepo = true;
                    SetPropOrField(item, "IsEnabled", true);
                    break;
                }
            }

            if (!hasRepo)
            {
                var repoSettingsType = asm.GetType("Dalamud.Configuration.ThirdPartyRepoSettings", throwOnError: true)!;
                var entry = Activator.CreateInstance(repoSettingsType)
                            ?? throw new InvalidOperationException("Could not create ThirdPartyRepoSettings.");
                SetPropOrField(entry, "Url", IinactLink.RepoUrl);
                SetPropOrField(entry, "IsEnabled", true);
                repoList.Add(entry);
            }

            cfg.GetType().GetMethod("QueueSave", BindingFlags.Instance | BindingFlags.Public)?.Invoke(cfg, null);

            var pm = GetService(asm, "Dalamud.Plugin.Internal.PluginManager");
            var setRepos = pm.GetType().GetMethod("SetPluginReposFromConfigAsync", BindingFlags.Instance | BindingFlags.Public);
            if (setRepos?.Invoke(pm, new object[] { true }) is Task reposTask)
                await reposTask.ConfigureAwait(false);

            var reasonType = asm.GetType("Dalamud.Plugin.PluginLoadReason", throwOnError: true)!;
            var installerReason = Enum.ToObject(reasonType, 2);

            var installMethod = pm.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                                  .FirstOrDefault(m => m.Name == "InstallPluginAsync" && m.GetParameters().Length == 3)
                                ?? throw new InvalidOperationException("PluginManager.InstallPluginAsync not found.");

            var installTask = (Task)installMethod.Invoke(pm, new object[] { manifest, false, installerReason })!;
            await installTask.ConfigureAwait(false);

            var result = installTask.GetType().GetProperty("Result")?.GetValue(installTask);
            var loaded = result != null && GetPropOrField(result, "IsLoaded") is true;

            if (loaded)
            {
                Status = "IINACT installed — connecting...";
                Failed = false;
                Plugin.Log.Information("Installed IINACT via one-click installer.");
            }
            else
            {
                Status = "IINACT downloaded — enable it in /xlplugins if not loaded.";
                Failed = false;
                Plugin.Log.Information("IINACT install completed; waiting for load.");
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"One-click IINACT install failed: {ex.Message}");
            Failed = true;
            Status = "Auto-install failed — use Copy Repo URL instead.";
        }
        finally
        {
            Busy = false;
        }
    }

    private static object GetService(Assembly asm, string serviceFullName)
    {
        var generic = asm.GetType("Dalamud.Service`1", throwOnError: true)!;
        var target = asm.GetType(serviceFullName, throwOnError: true)!;
        var closed = generic.MakeGenericType(target);
        return closed.GetMethod("Get", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!
                     .Invoke(null, null)
               ?? throw new InvalidOperationException($"Dalamud service {serviceFullName} returned null.");
    }

    private static object? GetPropOrField(object obj, string name)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var t = obj.GetType();
        if (t.GetProperty(name, flags) is { } prop) return prop.GetValue(obj);
        if (t.GetField(name, flags) is { } field) return field.GetValue(obj);
        return null;
    }

    private static void SetPropOrField(object obj, string name, object? value)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var t = obj.GetType();
        if (t.GetProperty(name, flags) is { CanWrite: true } prop) { prop.SetValue(obj, value); return; }
        if (t.GetField(name, flags) is { } field) field.SetValue(obj, value);
    }

    private static bool SameUrl(string? a, string? b)
        => string.Equals(a?.Trim().TrimEnd('/'), b?.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
