using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using DbMink.Services;

namespace DbMink.Views;

public sealed class ManualWindow : Window
{
    private static readonly FontFamily MonoFont = new("Cascadia Code,Consolas,monospace");
    private static readonly Regex InlinePattern = new(@"(\*\*[^*]+\*\*|`[^`]+`)", RegexOptions.Compiled);
    private readonly IReadOnlyList<ManualChapter> _chapters = UserManual.Load();
    private readonly Control?[] _pages;
    private readonly ScrollViewer _content = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    public ManualWindow()
    {
        Title = $"使用手册 · {AppInfo.DisplayName}";
        Width = 1040; Height = 760; MinWidth = 840; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Classes.Add("dialog");
        DialogUi.EnableEscapeToClose(this);
        _pages = new Control?[_chapters.Count];

        var toc = new ListBox
        {
            Classes = { "flat" },
            Margin = new Thickness(20, 16, 12, 16),
            ItemsSource = _chapters.Select(chapter => new TextBlock { Text = chapter.Title, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 }).ToArray()
        };
        toc.SelectionChanged += (_, _) => ShowChapter(toc.SelectedIndex);
        _content.Margin = new Thickness(12, 16, 24, 16);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*") };
        body.Children.Add(toc);
        Grid.SetColumn(_content, 1);
        body.Children.Add(_content);

        var hint = new TextBlock { Text = "可在“设置 → 快捷键”中为“使用手册”指定快捷键。", Classes = { "hint" }, VerticalAlignment = VerticalAlignment.Center };
        var close = DialogUi.Secondary("关闭", Close, 88);
        Content = DialogUi.Shell("使用手册", $"{AppInfo.DisplayName} {AppInfo.Version} 终端用户使用手册", body, DialogUi.Footer(hint, close));

        if (_chapters.Count > 0) toc.SelectedIndex = 0;
        else _content.Content = new TextBlock { Text = "手册内容为空。", Margin = new Thickness(8) };
    }

    private void ShowChapter(int index)
    {
        if (index < 0 || index >= _chapters.Count) return;
        _content.Content = _pages[index] ??= BuildChapter(_chapters[index]);
        _content.Offset = new Vector(0, 0);
    }

    private static Control BuildChapter(ManualChapter chapter)
    {
        var panel = new StackPanel { Margin = new Thickness(8, 0, 0, 24), MaxWidth = 780, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock { Text = chapter.Title, FontSize = 19, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        foreach (var block in chapter.Blocks) panel.Children.Add(BuildBlock(block));
        return panel;
    }

    private static Control BuildBlock(ManualBlock block) => block.Kind switch
    {
        ManualBlockKind.Subheading => new TextBlock { Text = block.Text, FontSize = 14.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 6) },
        ManualBlockKind.Paragraph => RichText(block.Text, new Thickness(0, 0, 0, 10)),
        ManualBlockKind.Bullet => ListRow("•", block.Text, 18),
        ManualBlockKind.Numbered => ListRow(block.Marker ?? "•", block.Text, 26),
        ManualBlockKind.Code => new Border
        {
            Classes = { "flatPanel" },
            Padding = new Thickness(12, 10),
            Margin = new Thickness(0, 2, 0, 12),
            Child = new SelectableTextBlock { Text = block.Text, FontFamily = MonoFont, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19 }
        },
        ManualBlockKind.Note => new Border { Classes = { "flatPanel" }, Padding = new Thickness(12, 10), Margin = new Thickness(0, 2, 0, 12), Child = RichText(block.Text, default) },
        _ => new TextBlock { Text = block.Text }
    };

    private static Control ListRow(string marker, string text, double markerWidth)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions($"{markerWidth:0},*"), Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(new TextBlock { Text = marker });
        var body = RichText(text, default);
        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return row;
    }

    // SelectableTextBlock 不保证渲染 Inlines，正文使用 TextBlock，代码块单独使用纯文本可选控件。
    private static TextBlock RichText(string text, Thickness margin)
    {
        var target = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = margin };
        var inlines = new InlineCollection();
        int position = 0;
        foreach (Match match in InlinePattern.Matches(text))
        {
            if (match.Index > position) inlines.Add(new Run(text[position..match.Index]));
            var token = match.Value;
            if (token.StartsWith("**", StringComparison.Ordinal)) inlines.Add(new Run(token[2..^2]) { FontWeight = FontWeight.SemiBold });
            else inlines.Add(new Run(token[1..^1]) { FontFamily = MonoFont });
            position = match.Index + match.Length;
        }
        if (position < text.Length) inlines.Add(new Run(text[position..]));
        target.Inlines = inlines;
        return target;
    }
}
