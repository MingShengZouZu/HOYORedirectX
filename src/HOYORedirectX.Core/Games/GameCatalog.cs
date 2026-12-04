using System.Text.Json.Serialization;

namespace HOYORedirectX.Core.Games;

[JsonConverter(typeof(JsonStringEnumConverter<LaunchMode>))]
public enum LaunchMode
{
    /// <summary>有启用的「游戏前」目标时交给它拉起游戏，否则由本工具直接拉起。</summary>
    Auto = 0,
    /// <summary>始终由本工具拉起游戏；「游戏前」目标只做前置动作。</summary>
    BySelf = 1,
    /// <summary>始终由「游戏前」第三方启动器拉起游戏，本工具只等待游戏出现。</summary>
    ByTarget = 2
}

[JsonConverter(typeof(JsonStringEnumConverter<TargetTiming>))]
public enum TargetTiming
{
    BeforeGame = 0,
    AfterGame = 1,
    OnGameExit = 2
}

[JsonConverter(typeof(JsonStringEnumConverter<TargetWindowStyle>))]
public enum TargetWindowStyle
{
    Normal = 0,
    Minimized = 1,
    Hidden = 2,
    Stealth = 3
}

public sealed class CustomToolRule
{
    public string GameId { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Folders { get; set; } = [];
    public string Pattern { get; set; } = "";
    public TargetTiming Timing { get; set; } = TargetTiming.BeforeGame;
    public int DelaySeconds { get; set; }
    public string Description { get; set; } = "";
}

public sealed record GameProfile(
    string Id,
    string DisplayName,
    string ExeName,
    string DefaultTarget,
    string AccentHex,
    string IconAsset,
    bool IsCustom = false);

public sealed class CustomGameDefinition
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string AccentHex { get; set; } = "#4A90E2";
}

public sealed class TargetEntry
{
    public string Path { get; set; } = "";
    public string Args { get; set; } = "";
    public bool AfterGame { get; set; }
    public TargetTiming? Timing { get; set; }
    public int DelaySeconds { get; set; }
    public bool Enabled { get; set; } = true;
    public bool CloseOnGameExit { get; set; }
    public TargetWindowStyle WindowStyle { get; set; } = TargetWindowStyle.Normal;

    [JsonIgnore]
    public TargetTiming EffectiveTiming
    {
        get => Timing ?? (AfterGame ? TargetTiming.AfterGame : TargetTiming.BeforeGame);
        set
        {
            Timing = value;
            AfterGame = value == TargetTiming.AfterGame;
        }
    }

    [JsonIgnore]
    public string Display
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Path)) return "(未设置)";
            if (LaunchTarget.IsUri(Path)) return Path;
            try
            {
                string file = System.IO.Path.GetFileName(Path.Trim().Trim('"'));
                return string.IsNullOrEmpty(file) ? Path : file;
            }
            catch
            {
                return Path;
            }
        }
    }

    public TargetEntry Clone() => new()
    {
        Path = Path,
        Args = Args,
        AfterGame = AfterGame,
        Timing = EffectiveTiming,
        DelaySeconds = DelaySeconds,
        Enabled = Enabled,
        CloseOnGameExit = CloseOnGameExit,
        WindowStyle = WindowStyle
    };
}

public sealed class LaunchProfilePreset
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "默认预设";
    public LaunchMode LaunchMode { get; set; } = LaunchMode.Auto;
    public bool TargetsCustomized { get; set; }
    public List<TargetEntry> Targets { get; set; } = [];
}

public static class GameCatalog
{
    public const string GenshinId = "hk4e_cn";
    public const string StarRailId = "hkrpg_cn";
    public const string ZenlessId = "nap_cn";

    private static readonly GameProfile[] BuiltInItems =
    [
        new(GenshinId, "原神", "YuanShen.exe", "hutao://launch/", "#5B9AE8", "Assets/games/hk4e_cn.png"),
        new(StarRailId, "崩坏：星穹铁道", "StarRail.exe", "", "#8E7CE8", "Assets/games/hkrpg_cn.png"),
        new(ZenlessId, "绝区零", "ZenlessZoneZero.exe", "", "#E58B52", "Assets/games/nap_cn.png")
    ];

    public static IReadOnlyList<GameProfile> All => BuiltInItems;
    public static GameProfile Default => BuiltInItems[0];

    public static List<GameProfile> GetAllWithCustom(IEnumerable<CustomGameDefinition>? customGames)
    {
        var list = new List<GameProfile>(BuiltInItems);
        if (customGames is not null)
        {
            foreach (CustomGameDefinition cg in customGames)
            {
                if (string.IsNullOrWhiteSpace(cg.Id) || string.IsNullOrWhiteSpace(cg.ExeName)) continue;
                if (list.Any(x => string.Equals(x.Id, cg.Id, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(new GameProfile(
                    cg.Id,
                    string.IsNullOrWhiteSpace(cg.DisplayName) ? Path.GetFileNameWithoutExtension(cg.ExeName) : cg.DisplayName,
                    cg.ExeName,
                    "",
                    string.IsNullOrWhiteSpace(cg.AccentHex) ? "#4A90E2" : cg.AccentHex,
                    "",
                    IsCustom: true));
            }
        }
        return list;
    }

    public static GameProfile Find(string? id, IEnumerable<CustomGameDefinition>? customGames = null)
        => TryFind(id, customGames) ?? BuiltInItems[0];

    public static GameProfile? TryFind(string? id, IEnumerable<CustomGameDefinition>? customGames = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        foreach (GameProfile g in GetAllWithCustom(customGames))
        {
            if (string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase))
                return g;
        }
        return null;
    }

    public static GameProfile? FindByExe(string? exePath, IEnumerable<CustomGameDefinition>? customGames = null)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        string? name;
        try { name = Path.GetFileName(exePath.Trim().Trim('"')); }
        catch { return null; }
        if (string.IsNullOrEmpty(name)) return null;

        foreach (GameProfile g in GetAllWithCustom(customGames))
        {
            if (string.Equals(g.ExeName, name, StringComparison.OrdinalIgnoreCase))
                return g;
        }
        return null;
    }
}

public sealed record WindowStyleRecommendation(TargetWindowStyle Style, string Reason);

public static class LaunchTarget
{
    private static readonly string[] ScriptExtensions = [".bat", ".cmd", ".lnk", ".ps1"];
    private static readonly string[] ConsoleScriptExtensions = [".bat", ".cmd", ".ps1"];
    private static readonly string[] TrayLauncherHints = ["hutao", "starward", "collapse", "launcher"];

    public static bool IsUri(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        int i = target.IndexOf("://", StringComparison.Ordinal);
        return i > 0 && i < 16;
    }

    public static bool IsExecutable(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        string t = target.Trim().Trim('"');
        return t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsScript(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        try
        {
            string ext = Path.GetExtension(target.Trim().Trim('"'));
            return ScriptExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    public static bool IsSupportedFileTarget(string? target)
        => IsExecutable(target) || IsScript(target);

    /// <summary>
    /// Inspects the PE optional header to determine whether an .exe targets the Windows Console (CUI) subsystem.
    /// </summary>
    public static bool IsConsoleExecutable(string? exePath)
    {
        if (!IsExecutable(exePath)) return false;
        string path = exePath!.Trim().Trim('"');
        if (!File.Exists(path)) return false;

        try
        {
            using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buf = new byte[4096];
            int read = fs.Read(buf, 0, buf.Length);
            if (read < 0x40) return false;
            if (buf[0] != 'M' || buf[1] != 'Z') return false;

            int peOffset = BitConverter.ToInt32(buf, 0x3C);
            if (peOffset < 0 || peOffset + 24 + 70 > read) return false;
            if (buf[peOffset] != 'P' || buf[peOffset + 1] != 'E' || buf[peOffset + 2] != 0 || buf[peOffset + 3] != 0)
                return false;

            int optOffset = peOffset + 24;
            ushort magic = BitConverter.ToUInt16(buf, optOffset);
            if (magic != 0x010B && magic != 0x020B) return false;

            ushort subsystem = BitConverter.ToUInt16(buf, optOffset + 68);
            return subsystem == 3; // IMAGE_SUBSYSTEM_WINDOWS_CUI
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Recommends the most suitable window style for a target path or URI, with a plain-Chinese reason.
    /// </summary>
    public static WindowStyleRecommendation RecommendWindowStyle(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return new(TargetWindowStyle.Normal, "");

        string trimmed = targetPath.Trim().Trim('"');

        if (IsUri(trimmed))
            return new(TargetWindowStyle.Stealth, "检测到协议 URI，已推荐「隐身启动（进托盘）」：启动时隐藏窗口，游戏起来后自动收进托盘。");

        string ext;
        try { ext = Path.GetExtension(trimmed); }
        catch { ext = ""; }

        if (ConsoleScriptExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)))
            return new(TargetWindowStyle.Hidden, "检测到脚本文件，已推荐「隐藏窗口」：后台静默执行，不弹黑色命令行框。");

        if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase))
            return new(TargetWindowStyle.Normal, "检测到快捷方式，默认按其自身设定打开；如不想看到界面可按需改选。");

        if (IsExecutable(trimmed))
        {
            if (IsConsoleExecutable(trimmed))
                return new(TargetWindowStyle.Hidden, "检测到命令行程序，已推荐「隐藏窗口」：后台运行不弹黑框。");

            string fileName = "";
            try { fileName = Path.GetFileNameWithoutExtension(trimmed); }
            catch { }

            if (!string.IsNullOrEmpty(fileName) &&
                TrayLauncherHints.Any(h => fileName.Contains(h, StringComparison.OrdinalIgnoreCase)))
            {
                return new(TargetWindowStyle.Stealth, "检测到常见图形启动器，已推荐「隐身启动（进托盘）」：尽量不弹窗，游戏起来后自动收进托盘。");
            }

            return new(TargetWindowStyle.Normal, "检测到普通图形程序，默认正常打开；如希望后台运行可改为「最小化启动」或「隐身启动」。");
        }

        return new(TargetWindowStyle.Normal, "");
    }

    public static string DescribeWindowStyle(TargetWindowStyle style) => style switch
    {
        TargetWindowStyle.Normal => "默认窗口：按程序原本方式正常打开，适合需要手动点按钮或查看界面的工具。",
        TargetWindowStyle.Minimized => "最小化启动：启动后自动缩到任务栏，适合普通桌面软件；部分强行置顶的新架构启动器可能会忽略此设置。",
        TargetWindowStyle.Hidden => "隐藏窗口：不创建可见窗口，最适合 .bat / .cmd / .ps1 脚本与命令行工具，彻底不弹黑框；对带界面的软件通常无效。",
        TargetWindowStyle.Stealth => "隐身启动（进托盘）：面向自带系统托盘的图形启动器或协议 URI。启动时透明隐藏并跳过任务栏，游戏起来后自动收进托盘；若超时会自动恢复显示。",
        _ => ""
    };
}
