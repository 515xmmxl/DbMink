using System.Xml;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using DbMink.Models;

namespace DbMink.Services;
public static class SqlHighlighting
{
    public static void Apply(TextEditor editor,DatabaseKind kind,bool dark,bool currentLine)
    {
        editor.Foreground=Brush.Parse(dark?"#DEE6F3":"#202D41");
        editor.LineNumbersForeground=Brush.Parse(dark?"#8898B4":"#76859B");
        editor.Options.HighlightCurrentLine=currentLine;
        editor.TextArea.TextView.CurrentLineBackground=Brush.Parse(dark?"#223C83C0":"#0E2475EF");
        editor.TextArea.TextView.CurrentLineBorder=new Pen(Brushes.Transparent);
        if(editor.TextArea.LeftMargins.Count>=2)editor.TextArea.LeftMargins[1].Margin=new Avalonia.Thickness(8,0,10,0);
        editor.TextArea.SelectionBrush=Brush.Parse(dark?"#784377BF":"#493883F6");
        editor.TextArea.SelectionBorder=null;
        editor.TextArea.SelectionCornerRadius=2;
        editor.SyntaxHighlighting=Create(kind,dark);
    }

    public static IHighlightingDefinition Create(DatabaseKind kind,bool dark)
    {
        var vocabulary=SqlVocabulary.For(kind);
        static string Words(IEnumerable<string> words)=>string.Concat(words.Select(w=>"<Word>"+w+"</Word>"));
        var keyword=dark?"#85B9FF":"#1559B6";var literal=dark?"#B2DF96":"#137046";
        var comment=dark?"#94A3B8":"#63748A";var number=dark?"#FFBD83":"#B3500D";
        var function=dark?"#CEACFF":"#7942B0";var type=dark?"#69D6DA":"#08747E";
        var extraComment=kind is DatabaseKind.MySQL or DatabaseKind.TDengine?"""<Span color="Comment" begin="#" />""":"";
        var definition=$$"""
        <SyntaxDefinition name="SQL" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Keyword" foreground="{{keyword}}" fontWeight="bold" />
          <Color name="Function" foreground="{{function}}" />
          <Color name="Type" foreground="{{type}}" />
          <Color name="String" foreground="{{literal}}" />
          <Color name="Comment" foreground="{{comment}}" />
          <Color name="Number" foreground="{{number}}" />
          <RuleSet ignoreCase="true">
            <Span color="Comment" begin="--" />
            {{extraComment}}
            <Span color="Comment" multiline="true" begin="/\*" end="\*/" />
            <Span color="String" multiline="true" begin="'" end="'" />
            <Span color="String" begin="&quot;" end="&quot;" />
            <Span color="Type" begin="`" end="`" />
            <Rule color="Number">\b\d+(\.\d+)?\b</Rule>
            <Rule color="Function">\b(?:{{string.Join("|",vocabulary.Functions.Keys)}})\b(?=\s*\()</Rule>
            <Rule color="Type">@@?[\w$]+</Rule>
            <Keywords color="Type">{{Words(vocabulary.Types)}}</Keywords>
            <Keywords color="Keyword">{{Words(vocabulary.Keywords)}}</Keywords>
          </RuleSet>
        </SyntaxDefinition>
        """;
        using var reader=XmlReader.Create(new StringReader(definition));return HighlightingLoader.Load(reader,HighlightingManager.Instance);
    }
}
