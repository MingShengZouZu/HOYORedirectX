using System.Text;

namespace HOYORedirectX.Core.Apps;

/// <summary>
/// Inspects PE headers to distinguish console (CUI) executables from GUI executables.
/// </summary>
public static class ExeKind
{
    public static bool IsConsole(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 0x100) return false;

            using var reader = new BinaryReader(fs);
            fs.Position = 0x3C;
            int peOffset = reader.ReadInt32();
            if (peOffset <= 0 || peOffset > fs.Length - 0x60) return false;

            fs.Position = peOffset;
            if (reader.ReadUInt32() != 0x00004550) return false; // "PE\0\0"

            fs.Position = peOffset + 0x5C;
            ushort subsystem = reader.ReadUInt16();
            return subsystem == 3; // IMAGE_SUBSYSTEM_WINDOWS_CUI
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Implements exact Windows CommandLineToArgvW argument quoting rules,
/// including doubling backslashes immediately preceding quotes or the closing quote.
/// </summary>
public static class CommandLineQuoter
{
    public static string Quote(string? arg)
    {
        if (string.IsNullOrEmpty(arg)) return "\"\"";

        bool needsQuotes = false;
        foreach (char c in arg)
        {
            if (c is ' ' or '\t' or '\n' or '\v' or '"')
            {
                needsQuotes = true;
                break;
            }
        }
        if (!needsQuotes) return arg;

        var sb = new StringBuilder(arg.Length + 4);
        sb.Append('"');

        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }

        if (backslashes > 0)
        {
            sb.Append('\\', backslashes * 2);
        }

        sb.Append('"');
        return sb.ToString();
    }

    public static string Join(IEnumerable<string> args)
        => string.Join(" ", args.Select(Quote));
}
