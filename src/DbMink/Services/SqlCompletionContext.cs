using System.Text.RegularExpressions;
using DbMink.Models;

namespace DbMink.Services;
public sealed record SqlCompletionContext(int Start,string Prefix,string Qualifier,string Statement,bool TablePosition,bool ColumnPosition=false)
{
    public IReadOnlyList<string> Variables { get; init; }=[];
    public string? NextKeyword { get; init; }
    public IReadOnlyList<string> ProjectionAliases { get; init; }=[];
    public bool VariablePosition=>Prefix.StartsWith('@');
    public static bool IsIdentifier(char c)=>char.IsLetterOrDigit(c)||c is '_' or '$';
    public static IEnumerable<string> Keywords(DatabaseKind kind)=>SqlVocabulary.For(kind).Words;

    // Keep offsets stable while ignoring strings and comments, including text after the caret.
    public static SqlCompletionContext? Read(string sql,int caret,DatabaseKind kind=DatabaseKind.PostgreSQL)
    {
        caret=Math.Clamp(caret,0,sql.Length);
        int word=caret;
        while(word>0&&IsIdentifier(sql[word-1]))word--;
        if(word>0 && sql[word-1]=='@' && kind is DatabaseKind.MySQL or DatabaseKind.SqlServer)word--;
        var masked=sql.ToCharArray();
        int statementStart=0,statementEnd=sql.Length;
        for(int i=0;i<sql.Length;){
            int start=i;
            bool lineComment=SqlRowLimit.IsLineComment(sql,kind,i);
            bool closed=true,identifier=false;
            if(lineComment){
                int end=sql.IndexOfAny(['\r','\n'],i);
                i=end<0?sql.Length:end;
            }else if(sql.AsSpan(i).StartsWith("/*")){
                i=SqlRowLimit.SkipBlockComment(sql,i,kind is DatabaseKind.PostgreSQL or DatabaseKind.SqlServer);
                if(i<0){closed=false;i=sql.Length;}
            }else if(SqlRowLimit.IsQuoted(sql,kind,ref i,out closed)){
                i=Math.Min(i,sql.Length);
                identifier=sql[start] is '"' or '`' or '[';
            }else{
                if(sql[i]==';'){
                    if(i>=caret){statementEnd=i;break;}
                    statementStart=i+1;
                }
                i++;continue;
            }
            if(caret>start && (caret<i || caret==i && (!closed||lineComment)))return null;
            if(!identifier)Array.Fill(masked,' ',start,i-start);
        }
        string before=new(masked,statementStart,word-statementStart);
        string statement=new(masked,statementStart,statementEnd-statementStart);
        var qualifier=Regex.Match(before,@"("+SqlReferences.IdentifierPattern+@")\s*\.\s*$",RegexOptions.RightToLeft);
        string preceding=qualifier.Success?before[..qualifier.Index]:before;
        bool table=Regex.IsMatch(preceding,@"\b(FROM|JOIN|UPDATE|INTO|TABLE)\s+$",RegexOptions.IgnoreCase);
        var clause=Regex.Match(preceding,@"\b(SELECT|FROM|JOIN|UPDATE|INTO|TABLE|VALUES|WHERE|ON|SET|HAVING|RETURNING|ORDER\s+BY|GROUP\s+BY)\b",RegexOptions.IgnoreCase|RegexOptions.RightToLeft).Value;
        clause=Regex.Replace(clause,@"\s+"," ").ToUpperInvariant();
        if(clause is "FROM" or "JOIN"&&preceding.TrimEnd().EndsWith(','))table=true;
        bool column=!table&&clause is "SELECT" or "WHERE" or "ON" or "SET" or "HAVING" or "RETURNING" or "ORDER BY" or "GROUP BY";
        if(clause=="INTO"&&Regex.IsMatch(before,@"\bINTO\s+[^()]+\([^)]*$",RegexOptions.IgnoreCase))column=true;
        var result=new SqlCompletionContext(word,sql[word..caret],qualifier.Success?SqlReferences.Unquote(qualifier.Groups[1].Value):"",statement,table,column);
        if(result.VariablePosition){
            var variables=Regex.Matches(new string(masked,0,word),@"(?<!@)@[\p{L}_][\p{L}\p{N}_$]*")
                .Select(m=>m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return result with {Variables=variables};
        }
        if(qualifier.Success)return result;
        string previous=Regex.Match(before,@"\b[A-Za-z]+(?=\s+$)",RegexOptions.RightToLeft).Value.ToUpperInvariant();
        string? next=previous switch{
            "GROUP" or "ORDER" or "PARTITION"=>"BY",
            "LEFT" or "RIGHT" or "INNER" or "OUTER" or "CROSS" or "FULL"=>"JOIN",
            "INSERT"=>"INTO","DELETE"=>"FROM","UNION"=>"ALL","IS"=>"NULL",
            _=>null};
        if(clause=="ORDER BY"){
            var select=Regex.Match(before,@"^\s*SELECT\s+(.*?)(?:\bFROM\b|\bORDER\s+BY\b)",RegexOptions.IgnoreCase|RegexOptions.Singleline);
            if(select.Success){
                var aliases=Regex.Matches(select.Groups[1].Value,@"\bAS\s+("+SqlReferences.IdentifierPattern+@")\s*(?=,|$)",RegexOptions.IgnoreCase)
                    .Select(m=>m.Groups[1].Value).Distinct().ToArray();
                result=result with {ProjectionAliases=aliases};
            }
        }
        return result with {NextKeyword=next};
    }
}
