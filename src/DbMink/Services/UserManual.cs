using System.Text.RegularExpressions;

namespace DbMink.Services;

public enum ManualBlockKind { Subheading, Paragraph, Bullet, Numbered, Code, Note }

public sealed record ManualBlock(ManualBlockKind Kind, string Text, string? Marker = null);

public sealed record ManualChapter(string Title, IReadOnlyList<ManualBlock> Blocks)
{
    public override string ToString() => Title;
}

// 内置手册以 docs/用户手册.md 为唯一来源，这里只解析手册用到的 Markdown 子集。
public static class UserManual
{
    private const string ResourceName = "DbMink.Manual.md";
    private static readonly Regex NumberedPattern = new(@"^(\d+\.)\s+(.*)$", RegexOptions.Compiled);

    public static IReadOnlyList<ManualChapter> Load()
    {
        using var stream = typeof(UserManual).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("未找到内置用户手册资源，请检查项目构建配置。");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    public static IReadOnlyList<ManualChapter> Parse(string markdown)
    {
        var chapters = new List<ManualChapter>();
        var blocks = new List<ManualBlock>();
        var paragraph = new List<string>();
        var code = new List<string>();
        string? title = null;
        bool inCode = false;

        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            blocks.Add(new ManualBlock(ManualBlockKind.Paragraph, string.Join(" ", paragraph)));
            paragraph.Clear();
        }
        void FlushChapter()
        {
            FlushParagraph();
            if (title is null) { blocks.Clear(); return; }
            chapters.Add(new ManualChapter(title, blocks.ToArray()));
            blocks = new List<ManualBlock>();
        }

        foreach (var raw in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (inCode)
            {
                if (raw.Trim() == "```") { inCode = false; blocks.Add(new ManualBlock(ManualBlockKind.Code, string.Join("\n", code))); code.Clear(); }
                else code.Add(raw);
                continue;
            }
            var line = raw.Trim();
            if (line.Length == 0) { FlushParagraph(); continue; }
            if (line.StartsWith("```", StringComparison.Ordinal)) { FlushParagraph(); inCode = true; code.Clear(); continue; }
            if (line.StartsWith("## ", StringComparison.Ordinal)) { FlushChapter(); title = line[3..].Trim(); continue; }
            if (line.StartsWith("# ", StringComparison.Ordinal)) { FlushParagraph(); continue; }
            if (line.StartsWith("### ", StringComparison.Ordinal)) { FlushParagraph(); blocks.Add(new ManualBlock(ManualBlockKind.Subheading, line[4..].Trim())); continue; }
            if (line.StartsWith("- ", StringComparison.Ordinal)) { FlushParagraph(); blocks.Add(new ManualBlock(ManualBlockKind.Bullet, line[2..].Trim())); continue; }
            if (line.StartsWith("> ", StringComparison.Ordinal)) { FlushParagraph(); blocks.Add(new ManualBlock(ManualBlockKind.Note, line[2..].Trim())); continue; }
            var numbered = NumberedPattern.Match(line);
            if (numbered.Success) { FlushParagraph(); blocks.Add(new ManualBlock(ManualBlockKind.Numbered, numbered.Groups[2].Value.Trim(), numbered.Groups[1].Value)); continue; }
            paragraph.Add(line);
        }
        if (inCode && code.Count > 0) blocks.Add(new ManualBlock(ManualBlockKind.Code, string.Join("\n", code)));
        FlushChapter();
        return chapters;
    }
}
