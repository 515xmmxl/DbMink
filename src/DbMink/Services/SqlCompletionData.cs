using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;

namespace DbMink.Services;

public sealed class SqlCompletionData(string text,string category,string detail,string? insertion=null,int rank=0) : ICompletionData
{
    public IImage? Image=>null;
    public string Text=>text;
    public string Category=>category;
    public string Detail=>detail;
    public string DisplayName=>category=="函数"?text+"()":text;
    public object Content=>DisplayName;
    // The template shows details inline, with a hover tooltip for long comments.
    public object? Description=>null;
    public double Priority=>rank;
    public void Complete(TextArea textArea,ISegment completionSegment,EventArgs insertionRequestEventArgs)
    {
        var document=textArea.Document;
        int end=completionSegment.EndOffset;
        // Replace the entire token when completing in its middle.
        while(end<document.TextLength && SqlCompletionContext.IsIdentifier(document.GetCharAt(end)))end++;
        string replacement=insertion??text;
        int next=end;
        while(next<document.TextLength && document.GetCharAt(next) is ' ' or '\t')next++;
        bool addParens=category=="函数" && (next==document.TextLength || document.GetCharAt(next)!='(');
        if(addParens)replacement+="()";
        int start=completionSegment.Offset;
        document.Replace(start,end-start,replacement);
        textArea.Caret.Offset=start+replacement.Length-(addParens && !detail.EndsWith("()")?1:0);
    }
}
