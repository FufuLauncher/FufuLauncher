/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using System.Runtime.InteropServices;
using FufuLauncher.Services;
using FufuLauncher.Services.CodeSigning;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using FufuLauncher.Helpers;
using Sentry;

namespace FufuLauncher
{
    public static class Program
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length >= 2 &&
                string.Equals(args[0], "--backpack-elevated-inject", StringComparison.OrdinalIgnoreCase))
            {
                InitializeSubprocessLanguage(args);
                Environment.Exit(Services.Backpack.GameLaunchService.RunElevatedInjection(args[1]));
                return;
            }

            if (args.Length >= 2 && string.Equals(args[0], "--yae-inject", StringComparison.OrdinalIgnoreCase))
            {
                InitializeSubprocessLanguage(args);
                Environment.Exit(Services.Yae.YaeAchievementReader.RunElevatedInjection(args[1]));
                return;
            }

            if (TrustCertCli.IsTrustCertCommand(args))
            {
                InitializeSubprocessLanguage(args);
                Environment.Exit(TrustCertCli.Run(StripLanguageArgs(args)));
                return;
            }

            if (TrustCertCli.IsTrustDiagCommand(args))
            {
                InitializeSubprocessLanguage(args);
                Environment.Exit(TrustCertCli.RunDiagnostics(StripLanguageArgs(args)));
                return;
            }

            SentrySdk.Init(options =>
            {
                options.Dsn = ApiEndpoints.SentryDsn;
                options.Debug = false;
                options.AutoSessionTracking = true;
                options.TracesSampleRate = 1.0;
                options.ProfilesSampleRate = 1.0;

                var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                options.Release = $"FufuLauncher@{version}";
                options.Environment = "Production";

                options.AddIntegration(new ProfilingIntegration(
                    TimeSpan.FromMilliseconds(500)
                ));
            });

            if (args.Length > 0 && string.Equals(args[0], "--elevated-inject", StringComparison.OrdinalIgnoreCase))
            {
                AppPaths.EnsureDirectories();
                InitializeSubprocessLanguage(args);
                RunElevatedInjection(args);
                return;
            }

            var key = "FufuLauncher";

            if (args.Length > 0 && string.Equals(args[0], "restart", StringComparison.OrdinalIgnoreCase))
            {
                const int maxRetries = 50;
                const int retryDelayMs = 100;
                for (int i = 0; i < maxRetries; i++)
                {
                    var instance = AppInstance.FindOrRegisterForKey(key);
                    if (instance.IsCurrent)
                    {
                        goto startApp;
                    }

                    instance.UnregisterKey();
                    Thread.Sleep(retryDelayMs);
                }
            }

            var mainInstance = AppInstance.FindOrRegisterForKey(key);

            if (!mainInstance.IsCurrent)
            {
                var activationArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
                var task = mainInstance.RedirectActivationToAsync(activationArgs).AsTask();
                task.Wait();
                return;
            }

            startApp:
            Application.Start((p) =>
            {
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App();
            });
        }

        private static void RunElevatedInjection(string[] args)
        {
            var exitCode = 1;
            try
            {
                if (args.Length < 2)
                {
                    return;
                }

                var gameExePath = args[1];
                var launcher = new LauncherService();

                string dllPath;
                string commandLineArgs;
                var separatorIndex = Array.IndexOf(args, "--", 2);
                if (separatorIndex == -1 &&
                    TryParseLegacyElevatedInjection(args, out var legacyDllPath, out var legacyCommandLineArgs))
                {
                    dllPath = string.IsNullOrEmpty(legacyDllPath) ? ResolveInjectDllPath(launcher) : legacyDllPath;
                    commandLineArgs = legacyCommandLineArgs;
                }
                else
                {
                    if (separatorIndex == -1)
                    {
                        return;
                    }

                    foreach (var quarantined in PluginInjectionGuard.QuarantineRootStrayFiles())
                    {
                        DebugLog.Info("Program", $"[Program] Renamed leftover files in plugin root: {quarantined}");
                    }

                    var conflicts = PluginInjectionGuard.FindDuplicateDllNames(PluginConflictSettings.Read());
                    if (conflicts.Count > 0)
                    {
                        MessageBox(IntPtr.Zero,
                            PluginInjectionGuard.BuildConflictReport(conflicts),
                            "PluginDllConflict_Title".GetLocalized(), 0x30);
                        exitCode = 4;
                        return;
                    }

                    dllPath = ResolveInjectDllPath(launcher);


                    for (var i = 2; i < separatorIndex; i++)
                    {
                        if (string.Equals(args[i], "--preset", StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 < separatorIndex)
                            {
                                ApplyPreset(args[++i], Path.GetDirectoryName(dllPath) ?? string.Empty);
                            }
                        }
                    }

                    commandLineArgs = string.Join(" ", args
                        .Skip(separatorIndex + 1)
                        .Select(argument => GameLauncherService.QuoteArgument(argument)));
                }

                try
                {
                    var trustGate = new ModTrustGate(new CodeSigningTrustService());
                    var decision = trustGate.EvaluateForLoading(dllPath);
                    if (!decision.Allowed)
                    {
                        MessageBox(IntPtr.Zero,
                            string.Format("ModTrust_BlockedMsg".GetLocalized(), decision.Reason),
                            "ModTrust_BlockedTitle".GetLocalized(), 0x30);
                        exitCode = 3;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    DebugLog.Info("Program",
                        $"[Program] Pre-injection trust check exception (continuing injection): {ex.Message}");
                }

                var result = launcher.LaunchGameAndInject(gameExePath, dllPath, commandLineArgs, out var errorMessage,
                    out var pid);
                if (result != 0)
                {
                    var failureMessage =
                        string.Format("Program_InjectionFailed".GetLocalized(), errorMessage, result);
                    ElevatedInjectionResultFile.Write(failureMessage);
                    MessageBox(IntPtr.Zero, failureMessage, "Program_ErrorTitle".GetLocalized(), 0x10);
                }

                exitCode = result == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                var exceptionMessage = string.Format("Program_InjectionException".GetLocalized(), ex.Message);
                ElevatedInjectionResultFile.Write(exceptionMessage);
                MessageBox(IntPtr.Zero, exceptionMessage, "Program_ErrorTitle".GetLocalized(), 0x10);
            }
            finally
            {
                Environment.Exit(exitCode);
            }
        }

        private static bool TryParseLegacyElevatedInjection(string[] args, out string dllPath,
            out string commandLineArgs)
        {
            dllPath = string.Empty;
            commandLineArgs = string.Empty;

            if (args.Length != 5 ||
                !int.TryParse(args[3], out _) ||
                (!string.IsNullOrEmpty(args[2]) &&
                 !string.Equals(Path.GetExtension(args[2]), ".dll", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            dllPath = args[2];
            commandLineArgs = args[4];
            return true;
        }

        private static string ResolveInjectDllPath(LauncherService launcher)
        {
            var isLightweightMode = ReadIsLightweightMode();
            return PluginInjectionResolver.ResolvePrimaryDllPath(
                LightweightPluginService.PluginsDir,
                isLightweightMode,
                launcher.GetDefaultDllPath(),
                PluginGameVersionGuard.IsPluginUsable);
        }

        private static bool ReadIsLightweightMode()
        {
            try
            {
                var dbPath = AppPaths.LocalSettingsDb;
                if (!File.Exists(dbPath))
                {
                    return false;
                }

                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                    new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                    {
                        DataSource = dbPath,
                        Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly
                    }.ToString());
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT \"Value\" FROM \"Settings\" WHERE \"Key\" = $key LIMIT 1;";
                cmd.Parameters.AddWithValue("$key", LightweightPluginService.SettingKey);
                if (cmd.ExecuteScalar() is string raw)
                {
                    return PluginInjectionResolver.ParseBoolSetting(raw);
                }
            }
            catch (Exception ex)
            {
                DebugLog.Info("Program", $"[Program] Failed to read lightweight mode setting: {ex.Message}");
            }

            return false;
        }

        private static void ApplyPreset(string presetId, string pluginDirectory)
        {
            var fallbackPresetsRoot = Path.Combine(AppPaths.RootDir, "Data", "PluginPresets");
            var result = PluginInjectionResolver.TryApplyPreset(
                presetId,
                pluginDirectory,
                LightweightPluginService.PluginsDir,
                AppPaths.PluginPresetsDir,
                fallbackPresetsRoot,
                (iniPath, dict) =>
                {
                    var iniFile = new IniFile(iniPath);
                    iniFile.UpdateMultiple(dict);
                });

            if (!result.Applied)
            {
                DebugLog.Info("Program", $"[Program] Preset '{presetId}' was not applied: {result.Reason}");
            }
        }

        private static void InitializeSubprocessLanguage(string[] args)
        {
            try
            {
                for (var i = 0; i < args.Length - 1; i++)
                {
                    if (string.Equals(args[i], "--lang", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        var candidate = args[i + 1].Trim();
                        if (candidate.Length >= 2)
                        {
                            ResourceExtensions.SetLanguage(candidate);
                            return;
                        }
                    }
                }

                var language = ViewModels.AppLanguage.Default;
                var dbPath = AppPaths.LocalSettingsDb;
                if (File.Exists(dbPath))
                {
                    using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                        new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                        {
                            DataSource = dbPath,
                            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly
                        }.ToString());
                    connection.Open();
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = "SELECT \"Value\" FROM \"Settings\" WHERE \"Key\" = 'AppLanguage' LIMIT 1;";
                    if (cmd.ExecuteScalar() is string raw)
                    {
                        var trimmed = raw.Trim().Trim('"');
                        if (int.TryParse(trimmed, out var code))
                        {
                            language = (ViewModels.AppLanguage)code;
                        }
                    }
                }

                var culture = LanguagePreferenceResolver.Resolve(
                    language,
                    Windows.System.UserProfile.GlobalizationPreferences.Languages);
                ResourceExtensions.SetLanguage(culture);
            }
            catch
            {
            }
        }

        private static string[] StripLanguageArgs(string[] args)
        {
            var filtered = new List<string>(args.Length);
            for (var i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--lang", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length) i++;
                    continue;
                }
                filtered.Add(args[i]);
            }
            return filtered.ToArray();
        }
    }
}