using DbMink.Models;
using DbMink.Providers;

namespace DbMink.Services;

public enum FilterOp
{
    Equal, NotEqual, Greater, AtLeast, Less, AtMost, Between, NotBetween,
    Contains, NotContains, StartsWith, EndsWith, Like, NotLike,
    In, NotIn, IsNull, IsNotNull, Empty, NotEmpty
}

public sealed record FilterClause(string Column,FilterOp Operation,string Value="",string End="");

public sealed record TableFilter(bool MatchAny,IReadOnlyList<FilterClause> Clauses)
{
    public static bool NeedsValue(FilterOp op)=>op is not (FilterOp.IsNull or FilterOp.IsNotNull or FilterOp.Empty or FilterOp.NotEmpty);
    public static bool IsRange(FilterOp op)=>op is FilterOp.Between or FilterOp.NotBetween;
    public static bool IsText(ColumnInfo column,DatabaseKind kind)
    {
        var type=column.Type.ToLowerInvariant();
        return type.Contains("char") || type.Contains("text") || type.StartsWith("enum") || type.StartsWith("string")
            || (kind==DatabaseKind.TDengine && type.StartsWith("binary"));
    }

    public string Build(IDbProvider provider,DatabaseKind kind,IReadOnlyList<ColumnInfo> columns)
    {
        if(Clauses.Count==0)throw new ArgumentException("请添加筛选条件。");
        var parts=new List<string>();
        foreach(var clause in Clauses){
            var column=columns.FirstOrDefault(c=>c.Name==clause.Column)
                ??throw new ArgumentException($"第 {parts.Count+1} 条条件需要选择有效字段。");
            string name=provider.Quote(column.Name);
            string Literal(string text)
            {
                if(text.Length==0)throw new ArgumentException($"请填写 {column.Name} 的筛选值。");
                if(text.Contains('\0'))throw new ArgumentException("筛选值不能含有空字符。");
                // Preserve timestamp precision and timezone as entered, especially for TDengine.
                var type=column.Type.ToLowerInvariant();
                if(type.Contains("time") || type=="date"){
                    if(kind==DatabaseKind.TDengine && type=="timestamp" && long.TryParse(text,out var epoch))
                        return DataValues.Literal(epoch,kind);
                    return DataValues.String(text,kind);
                }
                return DataValues.Literal(DataValues.ForColumn(text,column,kind),kind);
            }
            string Pattern()
            {
                var text=clause.Value;
                if(text.Length==0 || text.Contains('\0'))throw new ArgumentException($"请填写 {column.Name} 的匹配内容。");
                if(clause.Operation is FilterOp.Like or FilterOp.NotLike)return DataValues.String(text,kind);
                // Treat wildcard characters literally for the plain-language match operators.
                string escape=kind==DatabaseKind.TDengine?"\\":"!";
                text=text.Replace(escape,escape+escape).Replace("%",escape+"%").Replace("_",escape+"_");
                if(kind==DatabaseKind.SqlServer)text=text.Replace("[","![");
                if(clause.Operation!=FilterOp.StartsWith)text="%"+text;
                if(clause.Operation!=FilterOp.EndsWith)text+="%";
                return DataValues.String(text,kind)+(kind==DatabaseKind.TDengine?"":" ESCAPE '!'");
            }
            var op=clause.Operation;
            string value=clause.Value;
            string expression=op switch{
                FilterOp.Equal=>"= "+Literal(value),
                FilterOp.NotEqual=>"<> "+Literal(value),
                FilterOp.Greater=>"> "+Literal(value),
                FilterOp.AtLeast=>">= "+Literal(value),
                FilterOp.Less=>"< "+Literal(value),
                FilterOp.AtMost=>"<= "+Literal(value),
                FilterOp.Between or FilterOp.NotBetween=>(op==FilterOp.Between?"BETWEEN ":"NOT BETWEEN ")+Literal(value)+" AND "+Literal(clause.End),
                FilterOp.In or FilterOp.NotIn=>(op==FilterOp.In?"IN (":"NOT IN (")+string.Join(", ",value.Split([',','，'],StringSplitOptions.TrimEntries).Select(Literal))+")",
                FilterOp.Contains or FilterOp.StartsWith or FilterOp.EndsWith or FilterOp.Like=>"LIKE "+Pattern(),
                FilterOp.NotContains or FilterOp.NotLike=>"NOT LIKE "+Pattern(),
                FilterOp.IsNull=>"IS NULL",
                FilterOp.IsNotNull=>"IS NOT NULL",
                FilterOp.Empty=>"= ''",
                FilterOp.NotEmpty=>"<> ''",
                _=>throw new ArgumentException("请选择有效的表达式。")
            };
            parts.Add(name+" "+expression);
        }
        return string.Join(MatchAny?" OR ":" AND ",parts);
    }
}
