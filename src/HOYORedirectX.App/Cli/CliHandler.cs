using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using HOYORedirectX.Core;
using HOYORedirectX.Core.Apps;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;

namespace HOYORedirectX.App.Cli;

/// <summary>
/// Command-line interface for HOYORedirectX (--status, --enable, --disable, --set-target, --export, --import, --version).
/// Notifies any running GUI instance via Named Pipe after mutating config.
/// </summary>
public static class CliHandler
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    public static bool IsCliInvocation(string[] args)
        => args.Length > 0
           && args[0].StartsWith("--", StringComparison.Ordinal)
           && !IsSilentTrayStartupArg(args[0]);

    public static bool IsSilentTrayStartupArg(string? arg)
        => string.Equals(arg, StartupManager.MinimizedArg, StringComparison.OrdinalIgnoreCase)
           || string.Equals(arg, "--tray", StringComparison.OrdinalIgnoreCase);

    public static int Run(string[] args)
    {
        AttachConsole(-1);

        string baseDir = AppContext.BaseDirectory.TrimEnd('\\');
        string stubPath = Path.Combine(baseDir, AppInfo.StubExe);
        var config = new ConfigService(baseDir);
        config.Load();

        string cmd = args[0].ToLowerInvariant();
        try
        {
            return cmd switch
            {
                "--version" => PrintVersion(),
                "--help" or "-h" => PrintHelp(),
                "--status" => PrintStatus(config, stubPath),
                "--enable" => Toggle(config, stubPath, Option(args, "--game"), enable: true),
                "--disable" => Toggle(config, stubPath, Option(args, "--game"), enable: false),
                "--profile" => SwitchProfile(config, ValueAfter(args, "--profile"), Option(args, "--game")),
                "--launch" => LaunchGame(config, stubPath, ValueAfter(args, "--launch"), Option(args, "--profile")),
                "--set-target" => SetTarget(config, args),
                "--export" => Export(config, ValueAfter(args, "--export")),
                "--import" => Import(config, ValueAfter(args, "--import")),
                _ => Unknown(cmd)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static int PrintVersion()
    {
        Console.WriteLine($"{AppInfo.ProductName} {AppInfo.Version}");
        return 0;
    }

    private static int PrintHelp()
    {
        Console.WriteLine($"{AppInfo.ProductName} v{AppInfo.Version}");
        Console.WriteLine("Usage:");
        Console.WriteLine("  HOYORedirectX.exe --status");
        Console.WriteLine("  HOYORedirectX.exe --enable  [--game <id>]");
        Console.WriteLine("  HOYORedirectX.exe --disable [--game <id>]");
        Console.WriteLine("  HOYORedirectX.exe --profile <nameOrId> [--game <id>]");
        Console.WriteLine("  HOYORedirectX.exe --launch  [<id>] [--profile <nameOrId>]");
        Console.WriteLine("  HOYORedirectX.exe --set-target <id> <path> [--after] [--args <str>] [--mode auto|self|target]");
        Console.WriteLine("  HOYORedirectX.exe --export <file>");
        Console.WriteLine("  HOYORedirectX.exe --import <file>");
        Console.WriteLine("  HOYORedirectX.exe --version");
        return 0;
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"unknown command: {cmd} (use --help)");
        return 2;
    }

    private static int PrintStatus(ConfigService config, string stubPath)
    {
        Console.WriteLine($"version  : {AppInfo.Version}");
        Console.WriteLine($"base     : {config.BaseDir}");
        Console.WriteLine($"config   : {config.ConfigPath}");
        Console.WriteLine($"stub     : {stubPath} (exists={File.Exists(stubPath)})");
        Console.WriteLine($"launcher : {(string.IsNullOrEmpty(config.Data.LauncherDir) ? "(none)" : config.Data.LauncherDir)}");
        Console.WriteLine();

        foreach (GameProfile g in GameCatalog.GetAllWithCustom(config.Data.CustomGames))
        {
            GameConfigData gc = config.Data.GetOrCreateGame(g.Id);
            LaunchProfilePreset active = gc.EnsureActiveProfile(g.DefaultTarget);
            IfeoStatus st = IfeoRedirect.GetStatus(gc.ExePath, stubPath);
            Console.WriteLine($"[{g.Id}] {g.DisplayName}");
            Console.WriteLine($"  exe    : {(string.IsNullOrEmpty(gc.ExePath) ? "(none)" : gc.ExePath)}");
            Console.WriteLine($"  profile: {active.Name} ({active.Id})");
            Console.WriteLine($"  ifeo   : {st.State} {(st.RawValue is not null ? $"({st.RawValue})" : "")}");
            Console.WriteLine($"  mode   : {active.LaunchMode} (effective={config.Data.EffectiveLaunchMode(g.Id)})");
            Console.WriteLine($"  targets: {active.Targets.Count(t => t.Enabled)} enabled / {active.Targets.Count} total");
        }
        return 0;
    }

    private static int SwitchProfile(ConfigService config, string? profileArg, string? gameIdArg)
    {
        if (string.IsNullOrWhiteSpace(profileArg))
        {
            Console.Error.WriteLine("usage: --profile <nameOrId> [--game <id>]");
            return 2;
        }

        GameProfile game = string.IsNullOrWhiteSpace(gameIdArg)
            ? GameCatalog.Find(config.Data.SelectedGameId, config.Data.CustomGames)
            : GameCatalog.TryFind(gameIdArg, config.Data.CustomGames) ?? throw new ArgumentException($"unknown game id: {gameIdArg}");

        GameConfigData gc = config.Data.GetOrCreateGame(game.Id);
        gc.EnsureActiveProfile(game.DefaultTarget);
        LaunchProfilePreset? match = gc.Profiles.FirstOrDefault(p =>
            string.Equals(p.Id, profileArg, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.Name, profileArg, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            Console.Error.WriteLine($"profile not found for {game.Id}: {profileArg}");
            return 1;
        }

        gc.ActiveProfileId = match.Id;
        config.Save();
        NotifyRunningGui("RELOAD");
        Console.WriteLine($"{game.Id}: active profile set to {match.Name} ({match.Id})");
        return 0;
    }

    private static int LaunchGame(ConfigService config, string stubPath, string? gameIdArg, string? profileArg)
    {
        GameProfile game = string.IsNullOrWhiteSpace(gameIdArg) || gameIdArg.StartsWith("--", StringComparison.Ordinal)
            ? GameCatalog.Find(config.Data.SelectedGameId, config.Data.CustomGames)
            : GameCatalog.TryFind(gameIdArg, config.Data.CustomGames) ?? throw new ArgumentException($"unknown game id: {gameIdArg}");

        if (!string.IsNullOrWhiteSpace(profileArg))
        {
            int sw = SwitchProfile(config, profileArg, game.Id);
            if (sw != 0) return sw;
        }

        GameConfigData gc = config.Data.GetOrCreateGame(game.Id);
        if (string.IsNullOrWhiteSpace(gc.ExePath) || !File.Exists(gc.ExePath))
        {
            Console.Error.WriteLine($"game executable not found for {game.Id}");
            return 1;
        }
        if (!File.Exists(stubPath))
        {
            Console.Error.WriteLine($"stub not found: {stubPath}");
            return 1;
        }

        var psi = new ProcessStartInfo(stubPath)
        {
            Arguments = CommandLineQuoter.Join(["--shortcut", gc.ExePath]),
            UseShellExecute = false,
            WorkingDirectory = config.BaseDir
        };
        using Process? _ = Process.Start(psi);
        Console.WriteLine($"{game.Id}: launched via stubw --shortcut");
        return 0;
    }

    private static int Toggle(ConfigService config, string stubPath, string? gameIdArg, bool enable)
    {
        GameProfile game = string.IsNullOrWhiteSpace(gameIdArg)
            ? GameCatalog.Find(config.Data.SelectedGameId, config.Data.CustomGames)
            : GameCatalog.TryFind(gameIdArg, config.Data.CustomGames) ?? throw new ArgumentException($"unknown game id: {gameIdArg}");

        GameConfigData gc = config.Data.GetOrCreateGame(game.Id);
        if (string.IsNullOrWhiteSpace(gc.ExePath) || !File.Exists(gc.ExePath))
        {
            Console.Error.WriteLine($"game executable not found for {game.Id}");
            return 1;
        }
        if (enable && !File.Exists(stubPath))
        {
            Console.Error.WriteLine($"stub not found: {stubPath}");
            return 1;
        }

        bool ok = enable
            ? IfeoRedirect.Enable(gc.ExePath, stubPath)
            : IfeoRedirect.Disable(gc.ExePath, stubPath);

        if (!ok)
        {
            Console.Error.WriteLine($"failed to {(enable ? "enable" : "disable")} redirect for {game.Id}");
            return 1;
        }

        config.Data.RedirectIntentOn = enable;
        config.Save();
        NotifyRunningGui("RELOAD");
        Console.WriteLine($"{game.Id}: {(enable ? "enabled" : "disabled")}");
        return 0;
    }

    private static int SetTarget(ConfigService config, string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: --set-target <id> <path> [--after] [--args <str>] [--mode auto|self|target]");
            return 2;
        }

        GameProfile game = GameCatalog.TryFind(args[1]) ?? throw new ArgumentException($"unknown game id: {args[1]}");
        string targetPath = args[2];
        bool after = HasFlag(args, "--after");
        string targetArgs = Option(args, "--args") ?? "";
        string? modeStr = Option(args, "--mode");

        GameConfigData gc = config.Data.GetOrCreateGame(game.Id);
        gc.Targets.Add(new TargetEntry
        {
            Path = targetPath,
            Args = targetArgs,
            AfterGame = after,
            Enabled = true
        });
        gc.TargetsCustomized = true;

        if (!string.IsNullOrWhiteSpace(modeStr))
        {
            gc.LaunchMode = modeStr.ToLowerInvariant() switch
            {
                "self" => LaunchMode.BySelf,
                "target" => LaunchMode.ByTarget,
                _ => LaunchMode.Auto
            };
        }

        config.Save();
        NotifyRunningGui("RELOAD");
        Console.WriteLine($"{game.Id}: added target {targetPath}");
        return 0;
    }

    private static int Export(ConfigService config, string? file)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            Console.Error.WriteLine("usage: --export <file>");
            return 2;
        }
        if (!config.ExportTo(file)) return 1;
        Console.WriteLine($"exported to {file}");
        return 0;
    }

    private static int Import(ConfigService config, string? file)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            Console.Error.WriteLine("usage: --import <file>");
            return 2;
        }
        if (!config.ImportFrom(file, out string? error))
        {
            Console.Error.WriteLine($"import failed: {error}");
            return 1;
        }
        NotifyRunningGui("RELOAD");
        Console.WriteLine($"imported from {file}");
        return 0;
    }

    public static string? Option(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    public static string? ValueAfter(string[] args, string name) => Option(args, name);

    public static bool HasFlag(string[] args, string name)
        => args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    public static void NotifyRunningGui(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", AppInfo.PipeName, PipeDirection.Out);
            client.Connect(300);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(message);
        }
        catch
        {
            // GUI not running; ignore.
        }
    }
}
