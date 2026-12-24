using System.Text;

namespace DbMink.Services;

public static class RedisCommandParser
{
    private static void AppendUtf8(List<byte> target, string text, ref int index)
    {
        char c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            target.AddRange(Encoding.UTF8.GetBytes(text.Substring(index, 2)));
            index++;
        }
        else target.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
    }

    public static IReadOnlyList<byte[]> ParseBytes(string line)
    {
        var result = new List<byte[]>();
        var current = new List<byte>();
        bool inSingle = false, inDouble = false, inToken = false, closedQuote = false;
        line ??= "";

        void FinishToken()
        {
            result.Add(current.ToArray());
            current.Clear();
            inToken = false;
            closedQuote = false;
        }

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (closedQuote && !char.IsWhiteSpace(c))
                throw new ArgumentException("引号闭合后必须跟空格，请检查参数边界。");

            if (inSingle)
            {
                if (c == '\'') { inSingle = false; closedQuote = true; inToken = true; }
                else if (c == '\\' && i + 1 < line.Length && (line[i + 1] == '\'' || line[i + 1] == '\\')) { i++; AppendUtf8(current, line, ref i); }
                else AppendUtf8(current, line, ref i);
                continue;
            }
            if (inDouble)
            {
                if (c == '"') { inDouble = false; closedQuote = true; inToken = true; }
                else if (c == '\\')
                {
                    if (i + 1 >= line.Length) throw new ArgumentException("转义符后缺少字符。");
                    char next = line[i + 1];
                    switch (next)
                    {
                        case 'n': current.Add(0x0A); i++; break;
                        case 'r': current.Add(0x0D); i++; break;
                        case 't': current.Add(0x09); i++; break;
                        case 'a': current.Add(0x07); i++; break;
                        case 'b': current.Add(0x08); i++; break;
                        case '\\': current.Add((byte)'\\'); i++; break;
                        case '"': current.Add((byte)'"'); i++; break;
                        case '\'': current.Add((byte)'\''); i++; break;
                        case 'x' when i + 3 < line.Length && Uri.IsHexDigit(line[i + 2]) && Uri.IsHexDigit(line[i + 3]):
                            current.Add(Convert.ToByte(line.Substring(i + 2, 2), 16)); i += 3; break;
                        default: i++; AppendUtf8(current, line, ref i); break;
                    }
                }
                else AppendUtf8(current, line, ref i);
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (inToken) FinishToken();
            }
            else if (c == '\'' && !inToken) { inSingle = true; inToken = true; }
            else if (c == '"' && !inToken) { inDouble = true; inToken = true; }
            else if (c is '\'' or '"') throw new ArgumentException("引号必须位于参数开头。");
            else { AppendUtf8(current, line, ref i); inToken = true; }
        }

        if (inSingle || inDouble) throw new ArgumentException("引号未闭合，请检查命令格式。");
        if (inToken) FinishToken();
        return result;
    }

    public static IReadOnlyList<string> SplitLines(string text)
    {
        var lines = new List<string>();
        text ??= "";
        bool inSingle = false, inDouble = false;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inSingle)
            {
                if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                if (c == '\'') inSingle = false;
                continue;
            }
            if (inDouble)
            {
                if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                if (c == '"') inDouble = false;
                continue;
            }
            if (c == '\'') inSingle = true;
            else if (c == '"') inDouble = true;
            else if (c == '\n')
            {
                var piece = text[start..i].Trim();
                if (piece.Length > 0) lines.Add(piece);
                start = i + 1;
            }
        }
        if (inSingle || inDouble) throw new ArgumentException("引号未闭合，请检查命令格式。");
        var tail = text[start..].Trim();
        if (tail.Length > 0) lines.Add(tail);
        return lines;
    }

    public static IReadOnlyList<IReadOnlyList<byte[]>> ParseBatch(string text) => SplitLines(text).Select(ParseBytes).Where(a => a.Count > 0).ToArray();

    public static bool IsDangerous(IReadOnlyList<byte[]> args, out string reason)
    {
        reason = "";
        if (args is null || args.Count == 0) return false;
        var command = Encoding.ASCII.GetString(args[0]).ToUpperInvariant();
        reason = command switch
        {
            "FLUSHALL" => "FLUSHALL 会清空整个 Redis 实例的全部数据库数据，操作不可撤销。",
            "FLUSHDB" => "FLUSHDB 会清空当前所选逻辑库的全部数据，操作不可撤销。",
            "SHUTDOWN" => "SHUTDOWN 会关闭 Redis 服务器进程，服务将立即停止。",
            "KEYS" => "KEYS 会全量扫描键空间并阻塞 Redis 主线程，大库建议使用 Key 浏览页分批扫描。",
            _ => ""
        };
        return reason.Length > 0;
    }

    private static string DisplayToken(byte[] token)
    {
        var text = Encoding.UTF8.GetString(token);
        if (token.Length > 0 && text.All(c => c > 0x20 && c != '"' && c != '\\' && c != '\'')) return text;
        if (token.Length == 0) return "\"\"";
        return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    public static string MaskSecrets(IReadOnlyList<byte[]> args)
    {
        if (args is null || args.Count == 0) return "";
        string command = Encoding.ASCII.GetString(args[0]).ToUpperInvariant();
        if (command == "AUTH")
        {
            var masked = new List<string> { DisplayToken(args[0]) };
            for (int i = 1; i < args.Count; i++) masked.Add("****");
            return string.Join(" ", masked);
        }
        var parts = new List<string> { DisplayToken(args[0]) };
        for (int i = 1; i < args.Count; i++)
        {
            string plain = Encoding.ASCII.GetString(args[i]);
            if (plain.Equals("AUTH", StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(DisplayToken(args[i]));
                int maskCount = command == "HELLO" ? 2 : 1;
                for (int m = 0; m < maskCount && i + 1 < args.Count; m++) { i++; parts.Add("****"); }
            }
            else parts.Add(DisplayToken(args[i]));
        }
        return string.Join(" ", parts);
    }

    public static bool HasMaskedSecret(IReadOnlyList<byte[]> args)
    {
        if (args is null || args.Count < 2) return false;
        string command = Encoding.ASCII.GetString(args[0]).ToUpperInvariant();
        bool hasPlaceholder = false;
        for (int i = 1; i < args.Count; i++)
            if (Encoding.ASCII.GetString(args[i]) == "****") { hasPlaceholder = true; break; }
        if (!hasPlaceholder) return false;
        if (command == "AUTH") return true;
        for (int i = 1; i < args.Count - 1; i++)
            if (Encoding.ASCII.GetString(args[i]).Equals("AUTH", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static string FormatMaskedCommand(IReadOnlyList<byte[]> args) => MaskSecrets(args);
}