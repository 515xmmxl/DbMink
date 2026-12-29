using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using DbMink.Models;
using DbMink.Providers;

namespace DbMink.Services;
public sealed partial class SqlScript
{
    private readonly DatabaseKind _kind;
    private readonly StringBuilder _pending=new();
    private char _quote;
    private bool _escape;
    private int _commentDepth;
    private string? _dollar;
    private string _delimiter=";";
    private int _line;
    private int _start=1;
    private bool _hasSql;
    private bool _sqliteTrigger,_sqliteInBody,_sqlitePendingEnd;
    private int _sqliteCaseDepth,_sqliteTriggerStage;
    // The editor and the streaming executor must agree on custom statement boundaries.
    private Action<int,bool>? _boundary;
    private void MarkSql()
    {
        if(!_hasSql)_start=_line;
        _hasSql=true;
    }
    private void Reset(int end,bool emitted)
    {
        _boundary?.Invoke(end,emitted);
        _pending.Clear();
        _hasSql=false;
        _sqliteTrigger=false;_sqliteInBody=false;_sqlitePendingEnd=false;_sqliteCaseDepth=0;_sqliteTriggerStage=0;
    }
    private void SqliteWord(string word)
    {
        if(_sqliteTriggerStage==0){_sqliteTriggerStage=word=="CREATE"?1:-1;return;}
        if(_sqliteTriggerStage==1){
            if(word=="TEMP"||word=="TEMPORARY")_sqliteTriggerStage=2;
            else if(word=="TRIGGER"){_sqliteTrigger=true;_sqliteTriggerStage=3;}
            else _sqliteTriggerStage=-1;
            return;
        }
        if(_sqliteTriggerStage==2){
            if(word=="TRIGGER"){_sqliteTrigger=true;_sqliteTriggerStage=3;}else _sqliteTriggerStage=-1;
            return;
        }
        if(!_sqliteTrigger)return;
        if(!_sqliteInBody){if(word=="BEGIN")_sqliteInBody=true;return;}
        if(word=="CASE")_sqliteCaseDepth++;
        else if(word=="END"){if(_sqliteCaseDepth>0)_sqliteCaseDepth--;else _sqlitePendingEnd=true;}
    }
    public SqlScript(DatabaseKind kind)=>_kind=kind;
    private bool Plain=>_quote=='\0' && _commentDepth==0 && _dollar is null;
    public IReadOnlyList<ScriptBatch> Feed(string line)
    {
        if((long)_pending.Length+line.Length>64*1024*1024)throw new FormatException("单个 SQL 批次超过 64 MB，请拆分脚本中的大语句。");
        _line++;var batches=new List<ScriptBatch>();
        if(Plain){
            var trimmed=line.Trim();
            if(_kind==DatabaseKind.SqlServer && GoPattern().Match(trimmed) is {Success:true} go){
                int repeat=go.Groups[1].Success?int.Parse(go.Groups[1].Value):1;if(repeat is <1 or >1000)throw new FormatException("GO 重复次数必须为 1–1000。");
                if(_hasSql){
                    var batch=new ScriptBatch(_pending.ToString(),_start);
                    for(int n=0;n<repeat;n++)batches.Add(batch);
                }
                Reset(line.Length,_hasSql);
                return batches;
            }
            if(_kind==DatabaseKind.MySQL && trimmed.Length>=9 && trimmed.StartsWith("DELIMITER",StringComparison.OrdinalIgnoreCase) && (trimmed.Length==9 || char.IsWhiteSpace(trimmed[9]))){
                if(_hasSql)throw new FormatException("DELIMITER 必须位于语句之间。");
                _delimiter=trimmed[9..].Trim();if(_delimiter.Length is <1 or >16 || _delimiter.Any(char.IsWhiteSpace))throw new FormatException("DELIMITER 无效。");Reset(line.Length,false);return batches;
            }
        }
        bool lineComment=false;
        for(int i=0;i<line.Length;i++){
            char c=line[i];char next=i+1<line.Length?line[i+1]:'\0';
            if(lineComment){_pending.Append(c);continue;}
            if(_dollar is not null){if(line.AsSpan(i).StartsWith(_dollar)){_pending.Append(_dollar);i+=_dollar.Length-1;_dollar=null;}else _pending.Append(c);continue;}
            if(_commentDepth>0){_pending.Append(c);if(c=='/'&&next=='*' && _kind is DatabaseKind.PostgreSQL or DatabaseKind.SqlServer){_commentDepth++;_pending.Append(next);i++;}else if(c=='*'&&next=='/'){_commentDepth--;_pending.Append(next);i++;}continue;}
            if(_quote!='\0'){
                _pending.Append(c);
                if(_escape&&c=='\\'&&i+1<line.Length){_pending.Append(next);i++;continue;}
                if(c==_quote){if(next==_quote){_pending.Append(next);i++;}else _quote='\0';}continue;
            }
            if(_kind==DatabaseKind.SQLite && (char.IsLetter(c)||c=='_')){
                int end=i;while(end<line.Length&&(char.IsLetterOrDigit(line[end])||line[end] is '_' or '$'))end++;
                var word=line[i..end];MarkSql();_pending.Append(word);SqliteWord(word.ToUpperInvariant());i=end-1;continue;
            }
            if(_kind==DatabaseKind.SQLite && c==';' && _sqliteTrigger && _sqliteInBody && (!_sqlitePendingEnd || _sqliteCaseDepth>0)){
                MarkSql();_pending.Append(c);continue;
            }
            if(_kind!=DatabaseKind.SqlServer && line.AsSpan(i).StartsWith(_delimiter,StringComparison.Ordinal)){
                if(_hasSql)batches.Add(new(_pending.ToString(),_start));
                i+=_delimiter.Length-1;
                Reset(i+1,_hasSql);
                continue;
            }
            if(c=='-'&&next=='-'&&(_kind!=DatabaseKind.MySQL||i+2==line.Length||char.IsWhiteSpace(line[i+2])) || c=='#'&&_kind==DatabaseKind.MySQL){lineComment=true;_pending.Append(c);continue;}
            if(c=='/'&&next=='*'){
                if(_kind==DatabaseKind.MySQL && i+2<line.Length && line[i+2]=='!')MarkSql();
                _commentDepth=1;_pending.Append("/*");i++;continue;
            }
            if(!char.IsWhiteSpace(c))MarkSql();
            if(c is '\'' or '"' or '`' || c=='['&&_kind==DatabaseKind.SqlServer){
                _quote=c=='['?']':c;
                _escape=c=='"' && _kind==DatabaseKind.MySQL || c=='\'' && (_kind is DatabaseKind.MySQL or DatabaseKind.TDengine ||
                    _kind==DatabaseKind.PostgreSQL && i>0 && line[i-1] is 'E' or 'e' && (i==1 || !(char.IsLetterOrDigit(line[i-2]) || line[i-2] is '_' or '$')));
                _pending.Append(c);continue;
            }
            if(c=='$'&&_kind==DatabaseKind.PostgreSQL&&(i==0||!char.IsLetterOrDigit(line[i-1])&&line[i-1] is not ('_' or '$'))){
                var match=DollarPattern().Match(line,i);
                if(match.Success){_dollar=match.Value;_pending.Append(_dollar);i+=_dollar.Length-1;continue;}
            }
            _pending.Append(c);
        }
        _pending.Append('\n');
        return batches;
    }
    public ScriptBatch? Finish()
    {
        if(!Plain)throw new FormatException($"第 {_start} 行开始的字符串或注释未闭合。");
        if(_kind==DatabaseKind.SQLite && _sqliteTrigger && _sqliteInBody && !_sqlitePendingEnd)
            throw new FormatException($"第 {_start} 行开始的 SQLite 触发器缺少 END;");
        return _hasSql?new(_pending.ToString(),_start):null;
    }

    private void ScanEditor(string text,int end,Action<int,int,bool>? onBoundary=null)
    {
        int offset=0;
        _boundary=(column,emit)=>onBoundary?.Invoke(offset,offset+column,emit);
        while(offset<end){
            int next=text.IndexOfAny(['\r','\n'],offset,end-offset);
            if(next<0)next=end;
            Feed(text[offset..next]);
            offset=next+1;
            if(offset<end && text[next]=='\r' && text[offset]=='\n')offset++;
        }
    }
    internal static List<(int Start,int End)> MySqlRanges(string text,int caret)
    {
        var parser=new SqlScript(DatabaseKind.MySQL);
        var ranges=new List<(int,int)>();
        int start=0;
        bool onDirective=false;
        parser.ScanEditor(text,text.Length,(lineStart,end,emit)=>{
            if(emit)ranges.Add((start,end));
            else if(caret>=lineStart && caret<=end && text.AsSpan(lineStart,end-lineStart).TrimStart().StartsWith("DELIMITER",StringComparison.OrdinalIgnoreCase))
                onDirective=true;
            start=end;
        });
        if(onDirective)return [];
        if(parser._hasSql)ranges.Add((start,text.Length));
        return ranges;
    }
    public static string SelectionDelimiter(string text,int start)
    {
        if(start==0 || !text.AsSpan(0,start).Contains("DELIMITER",StringComparison.OrdinalIgnoreCase))return ";";
        var parser=new SqlScript(DatabaseKind.MySQL);
        parser.ScanEditor(text,start);
        return parser._delimiter;
    }
    public static async IAsyncEnumerable<ScriptBatch> ReadAsync(TextReader reader,DatabaseKind kind,[EnumeratorCancellation] CancellationToken ct)
    {
        var parser=new SqlScript(kind);string? line;while((line=await reader.ReadLineAsync(ct)) is not null){ct.ThrowIfCancellationRequested();foreach(var batch in parser.Feed(line))yield return batch;}
        if(parser.Finish() is {} last)yield return last;
    }
    [GeneratedRegex(@"^GO(?:\s+(\d+))?(?:\s*--.*)?$",RegexOptions.IgnoreCase)]private static partial Regex GoPattern();
    [GeneratedRegex(@"\G\$(?:[A-Za-z_][A-Za-z_0-9]*)?\$")]private static partial Regex DollarPattern();
}
public static class ScriptRunner
{
    public static async Task<IReadOnlyList<ScriptOutcome>> RunAsync(IDbProvider provider,TextReader reader,DatabaseKind kind,bool continueOnError,int limit,IProgress<TransferProgress>? progress,CancellationToken ct,bool capReadOnlyQueries=false)
    {
        var outcomes=new List<ScriptOutcome>();int number=0;
        await foreach(var batch in SqlScript.ReadAsync(reader,kind,ct)){
            number++;ScriptOutcome outcome;
            try{outcome=new(number,batch.Line,await provider.QueryMultipleAsync(capReadOnlyQueries?SqlRowLimit.Apply(batch.Sql,kind,limit):batch.Sql,limit,ct),null);}
            catch(OperationCanceledException){throw;}
            catch(Exception ex){outcome=new(number,batch.Line,[],ex.Message);}
            // Retain the first failure so later successful batches never hide an earlier error.
            outcomes.Add(outcome);if(outcomes.Count>100)outcomes.RemoveAt(outcomes[0].Error is null?0:1);
            progress?.Report(new(number,outcome.Error is null?"批次完成":$"第 {batch.Line} 行失败：{outcome.Error}"));
            if(outcome.Error is not null && !continueOnError)break;
        }
        return outcomes;
    }
}