using System.Reflection;
using System.Text;
using Avalonia.Controls;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.Views;

namespace DbMink.Checks;

internal static class RedisChecks
{
    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    public static void RunStage1Pure(Action<bool, string> check)
    {
        check((int)DatabaseKind.Redis == 4 && DatabaseKindExtensions.SqlKinds.Length == 5 && !DatabaseKindExtensions.SqlKinds.Contains(DatabaseKind.Redis) && DatabaseKindExtensions.SqlKinds.Contains(DatabaseKind.SQLite),
            "Redis enum appended at 4 without shifting SQL kinds");
        check(DatabaseKind.Redis.DisplayName() == "Redis" && DatabaseKind.Redis.BadgeLetter() == "R" && DatabaseKind.Redis.DefaultColor() == "#DC382D",
            "Redis display name badge letter and default color are distinct");
        var allKinds = Enum.GetValues<DatabaseKind>();
        check(allKinds.Length == 6
            && allKinds.Select(k => k.DisplayName()).Distinct().Count() == 6
            && allKinds.Select(k => k.BadgeLetter()).Distinct().Count() == 6
            && allKinds.Select(k => k.DefaultColor()).Distinct().Count() == 6,
            "all six database kinds have unique display names badge letters and colors");
        check(Throws<NotSupportedException>(() => DbProviderFactory.Create(new ConnectionProfile { Kind = DatabaseKind.Redis })),
            "SQL provider factory rejects Redis instead of creating relational provider");

        var cmd1 = RedisCommandParser.ParseBytes("SET greeting \"hello world\"");
        check(cmd1.Count == 3 && Encoding.UTF8.GetString(cmd1[0]) == "SET" && Encoding.UTF8.GetString(cmd1[2]) == "hello world",
            "double quotes keep spaces inside one argument");
        var cmd2 = RedisCommandParser.ParseBytes("SET empty \"\" 'two words'");
        check(cmd2.Count == 4 && cmd2[2].Length == 0 && Encoding.UTF8.GetString(cmd2[3]) == "two words",
            "empty double quotes become empty byte argument and single quotes group words");
        var esc = RedisCommandParser.ParseBytes("\"a\\nb\\t\\\"c\\\\d\\x41\"");
        check(esc.Count == 1 && Encoding.UTF8.GetString(esc[0]) == "a\nb\t\"c\\dA", "double quote escape sequences are decoded");
        var single = RedisCommandParser.ParseBytes("'a\\'b\\\\c' 'a\\nb'");
        check(single.Count == 2 && Encoding.UTF8.GetString(single[0]) == "a'b\\c" && Encoding.UTF8.GetString(single[1]) == "a\\nb",
            "single quotes only unescape quote and backslash");
        var bin = RedisCommandParser.ParseBytes("\"\\xFF\"");
        check(bin.Count == 1 && bin[0].Length == 1 && bin[0][0] == 0xFF, "hex escape produces raw binary byte");
        check(RedisCommandParser.ParseBytes("   ").Count == 0, "whitespace only command parses to empty arguments");
        check(Throws<ArgumentException>(() => RedisCommandParser.ParseBytes("\"abc"))
            && Throws<ArgumentException>(() => RedisCommandParser.ParseBytes("'abc"))
            && Throws<ArgumentException>(() => RedisCommandParser.ParseBytes("\"abc\"def")),
            "unclosed or glued quotes are rejected with argument error");
        check(RedisCommandParser.ParseBytes("SET emoji \"🚀缓存\"")[2].Length == 10, "surrogate pair characters encode as intact UTF-8 bytes");

        var lines = RedisCommandParser.SplitLines("\n  \nGET a\r\n\nPING \"x y\"");
        check(lines.Count == 2 && lines[0] == "GET a" && lines[1] == "PING \"x y\"", "split lines skips blank lines and CRLF");
        var multiQuote = RedisCommandParser.SplitLines("SET k \"line1\nline2\"\nPING");
        check(multiQuote.Count == 2 && multiQuote[0].Contains('\n') && multiQuote[1] == "PING",
            "newline inside quotes stays inside single command");
        check(Throws<ArgumentException>(() => RedisCommandParser.SplitLines("SET k \"unclosed\nPING")),
            "unclosed quote across lines rejects whole batch");
        var batch = RedisCommandParser.ParseBatch("PING\n\nSET k \"v 1\"\n");
        check(batch.Count == 2 && batch[1].Count == 3, "parse batch returns parsed argument lists");

        check(RedisCommandParser.IsDangerous(RedisCommandParser.ParseBytes("flushall"), out var r1) && !string.IsNullOrWhiteSpace(r1)
            && RedisCommandParser.IsDangerous(RedisCommandParser.ParseBytes("FLUSHDB"), out _)
            && RedisCommandParser.IsDangerous(RedisCommandParser.ParseBytes("SHUTDOWN"), out _)
            && RedisCommandParser.IsDangerous(RedisCommandParser.ParseBytes("keys"), out _)
            && !RedisCommandParser.IsDangerous(RedisCommandParser.ParseBytes("GET k"), out _)
            && !RedisCommandParser.IsDangerous(RedisCommandParser.ParseBytes("DEL k"), out _)
            && !RedisCommandParser.IsDangerous(Array.Empty<byte[]>(), out _),
            "only FLUSHALL FLUSHDB SHUTDOWN KEYS are flagged dangerous");

        check(RedisCommandParser.MaskSecrets(RedisCommandParser.ParseBytes("AUTH secret123")) == "AUTH ****",
            "AUTH single argument masked to AUTH ****");
        check(!RedisCommandParser.MaskSecrets(RedisCommandParser.ParseBytes("AUTH default topsecret")).Contains("topsecret")
            && !RedisCommandParser.MaskSecrets(RedisCommandParser.ParseBytes("HELLO 3 AUTH default topsecret")).Contains("topsecret")
            && RedisCommandParser.FormatMaskedCommand(RedisCommandParser.ParseBytes("SET k \"hello world\"")).Contains("hello world"),
            "masked command hides passwords in AUTH and HELLO AUTH but keeps normal command text");

        var utf = RedisValueCodec.DecodeText(Encoding.UTF8.GetBytes("你好\nworld"));
        check(!utf.IsBinary && utf.Text == "你好\nworld", "valid UTF-8 decodes without binary flag");
        var b1 = RedisValueCodec.DecodeText(new byte[] { 0xFF, 0xFE, 0x41 });
        check(b1.IsBinary && b1.Text.Contains("\\xFF") && b1.Text.Contains("\\xFE") && b1.Text.Contains("A") && !b1.Text.Contains('�'),
            "invalid UTF-8 bytes escape safely without replacement characters");
        var b2 = RedisValueCodec.DecodeText(new byte[] { 65, 0, 66 });
        check(b2.IsBinary && b2.Text.Contains("\\x00"), "NUL byte marks binary and escapes");
        check(RedisValueCodec.ToHex(new byte[] { 0x48, 0x65, 0xFF }) == "4865FF"
            && RedisValueCodec.FromHex("48 65 ff").SequenceEqual(new byte[] { 0x48, 0x65, 0xFF })
            && RedisValueCodec.ToHex(RedisValueCodec.FromHex("00FF10")) == "00FF10",
            "hex encode decode roundtrip is case-insensitive and ignores spaces");
        check(Throws<ArgumentException>(() => RedisValueCodec.FromHex("abc")) && Throws<ArgumentException>(() => RedisValueCodec.FromHex("GG")),
            "invalid hex strings are rejected");

        check(RedisValueCodec.TryFormatJson("{\"a\":1,\"b\":[true,null]}", out var pretty, out var jsonErr) && jsonErr is null && pretty.Contains('\n') && pretty.Contains("true"),
            "valid JSON formats with indentation without mutating input semantics");
        check(!RedisValueCodec.TryFormatJson("{broken", out var badFmt, out var badJsonErr) && badFmt.Length == 0 && (badJsonErr?.Contains("JSON") == true),
            "invalid JSON returns failure message and empty formatted output");

        check(RedisCommandCatalog.CommandNames.Contains("GET") && RedisCommandCatalog.CommandNames.Contains("HGETALL") && RedisCommandCatalog.CommandNames.Contains("ZRANGE"),
            "command catalog contains common Redis commands");
        var s1 = RedisCommandCatalog.Suggest("hge");
        check(s1.Count > 0 && s1.All(s => s.Command.StartsWith("HGE", StringComparison.OrdinalIgnoreCase)) && s1[0].Usage.Length > 0,
            "suggestions filter by command prefix case-insensitively and include usage");
        check(RedisCommandCatalog.Suggest("GET user:1").Count == 0 && RedisCommandCatalog.Suggest("").Count > 0,
            "suggestions close once typing arguments and offer list for empty input");

        check(RedisCommandCatalog.FormatReply(RedisCommandReply.Simple("OK")) == "OK"
            && RedisCommandCatalog.FormatReply(RedisCommandReply.Num(42)) == "42", "simple string and integer replies format plainly");
        var nilText = RedisCommandCatalog.FormatReply(RedisCommandReply.Null());
        check(nilText.Contains("空") && nilText.ToLowerInvariant().Contains("nil"), "nil reply shows both nil and Chinese hint");
        var arrText = RedisCommandCatalog.FormatReply(RedisCommandReply.Arr(new[] { RedisCommandReply.Simple("a"), RedisCommandReply.Num(2) }));
        check(arrText.Contains("1)") && arrText.Contains("2)") && arrText.Contains("a"), "array reply numbers elements");
        var nestedText = RedisCommandCatalog.FormatReply(RedisCommandReply.Arr(new[] { RedisCommandReply.Arr(new[] { RedisCommandReply.Simple("x") }) }));
        check(nestedText.Contains('\n') && nestedText.Contains("x"), "nested array reply indents children on separate lines");
        check(RedisCommandCatalog.FormatReply(RedisCommandReply.Err("WRONGTYPE Operation against a key")).Contains("WRONGTYPE"),
            "error reply preserves original server message");
    }

    public static void RunStage1Ui(MainWindow window, Action<bool, string> check)
    {
        var dialog = new ConnectionDialog();
        try
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            T F<T>(string name) where T : class => (T)typeof(ConnectionDialog).GetField(name, flags)!.GetValue(dialog)!;
            var kindBox = F<ComboBox>("_kind");
            kindBox.SelectedItem = DatabaseKind.Redis;
            check(F<TextBox>("_port").Text == "6379", "selecting Redis defaults port to 6379");
            var usernameGrid = (Grid)F<TextBox>("_username").Parent!;
            var databaseGrid = (Grid)F<TextBox>("_database").Parent!;
            var labelOf = (Grid g) => g.Children.OfType<TextBlock>().First().Text;
            check(labelOf(usernameGrid)!.Contains("ACL") && labelOf(databaseGrid)!.Contains("逻辑库"),
                "Redis form labels username as ACL and database as logical db index");
            check(!((Control)F<CheckBox>("_integrated").Parent!).IsVisible
                && !((Control)F<CheckBox>("_publicKey").Parent!).IsVisible
                && !((Control)F<TextBox>("_poolMin").Parent!).IsVisible
                && !((Control)F<TextBox>("_poolMax").Parent!).IsVisible
                && !((Control)F<TextBox>("_timezone").Parent!).IsVisible,
                "Redis form hides SQL-only and pool/timezone fields");
            var read = typeof(ConnectionDialog).GetMethod("Read", flags)!;
            F<TextBox>("_name").Text = "本地缓存";
            F<TextBox>("_host").Text = "127.0.0.1";
            F<TextBox>("_username").Text = "default";
            F<TextBox>("_password").Text = "s3cret";
            F<TextBox>("_database").Text = "2";
            var profile = (ConnectionProfile)read.Invoke(dialog, null)!;
            check(profile.Kind == DatabaseKind.Redis && profile.Port == 6379 && profile.Database == "2" && profile.Username == "default" && profile.Password == "s3cret",
                "Redis connection dialog reads ACL credentials and logical db");
            foreach (var bad in new[] { "abc", "-1", "256", "" })
            {
                F<TextBox>("_database").Text = bad;
                check(Throws<Exception>(() => read.Invoke(dialog, null)), "Redis default logical db rejects " + (bad.Length == 0 ? "empty" : bad));
            }
            kindBox.SelectedItem = DatabaseKind.MySQL;
            check(F<TextBox>("_port").Text == "3306"
                && ((Control)F<CheckBox>("_integrated").Parent!).IsVisible
                && ((Control)F<TextBox>("_poolMin").Parent!).IsVisible
                && labelOf((Grid)((Control)F<TextBox>("_database").Parent!)) == "默认数据库",
                "switching back to MySQL restores port and field visibility and labels");
        }
        finally { dialog.Close(); }
    }
}
