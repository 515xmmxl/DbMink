using DbMink.Models;
using DbMink.Providers;

namespace DbMink.Services;

// Build local candidates first so SQL remains editable even if metadata is unavailable.
public sealed class SqlSuggestions
{
    private readonly SqlCompletionContext _context;
    private readonly SqlVocabulary _vocabulary;
    private readonly List<SqlCompletionData> _items=[];
    private readonly IReadOnlyList<SqlTableReference> _references;
    private readonly List<(SqlTableReference Reference,ColumnInfo Column)> _fields=[];

    public SqlSuggestions(SqlCompletionContext context,DatabaseKind kind)
    {
        _context=context;
        _vocabulary=SqlVocabulary.For(kind);
        _references=SqlReferences.Read(context.Statement);
        if(context.VariablePosition){
            foreach(string name in context.Variables)Add(name,"变量","脚本变量");
            return;
        }
        if(context.Qualifier.Length>0 || context.TablePosition)return;
        foreach(var alias in context.ProjectionAliases)Add(SqlReferences.Unquote(alias),"别名","查询结果列",alias,8);
        foreach(var reference in _references)
            if(reference.Alias!=reference.Name)Add(reference.Alias,"别名",reference.Name,reference.AliasSql,3);
        foreach(string word in _vocabulary.Words){
            if(_vocabulary.Functions.TryGetValue(word,out var parameters) && (context.ColumnPosition||!_vocabulary.Keywords.Contains(word)))
                Add(word,"函数",$"{word}({parameters})");
            else if(_vocabulary.Types.Contains(word))Add(word,"类型",kind.ToString());
            else Add(word,"关键字",kind.ToString(),rank:word==context.NextKeyword?10:0);
        }
    }
    private bool Matches(string name)=>name.StartsWith(_context.Prefix,StringComparison.OrdinalIgnoreCase);
    private void Add(string name,string category,string detail,string? insert=null,int rank=0){
        if(Matches(name))_items.Add(new(name,category,detail,insert,rank));
    }
    private string Insert(IDbProvider provider,string name)=>
        name.Length>0 && !char.IsDigit(name[0]) && name.All(SqlCompletionContext.IsIdentifier) &&
        name==name.ToLowerInvariant() && !_vocabulary.Words.Contains(name)?name:provider.Quote(name);

    public bool NeedsCatalog=>!_context.VariablePosition && _context.NextKeyword==null && (_context.Qualifier.Length>0 || _context.TablePosition ||
        _references.Count>0 || !_context.ColumnPosition && _context.Prefix.Length>0 && _context.Statement.TrimStart().Length>_context.Prefix.Length);

    public IEnumerable<(DbObject Table,SqlTableReference Reference)> Tables(IDbProvider provider,IReadOnlyList<DbObject> catalog,DbObject? active,string? defaultSchema=null)
    {
        bool Equal(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        bool InSchema(DbObject o,string name)=>Equal(o.Schema,name)||Equal(o.Database,name);
        var objects=catalog.Where(o=>o.Kind is "表" or "视图" or "普通表" or "子表" or "超级表").ToArray();
        bool scoped=!string.IsNullOrWhiteSpace(defaultSchema);
        var visible=scoped?objects.Where(o=>Equal(o.Schema,defaultSchema!)).ToArray():objects;
        string qualifier=_context.Qualifier;
        bool qualified=qualifier.Length!=0;
        bool alias=qualified && _references.Any(r=>Equal(r.Alias,qualifier));
        if(_context.TablePosition || !alias && (qualified || !_context.ColumnPosition)){
            var candidates=qualified?objects.Where(o=>Matches(o.Name) && InSchema(o,qualifier)):visible.Where(o=>Matches(o.Name));
            foreach(var group in candidates.GroupBy(o=>o.Name,StringComparer.OrdinalIgnoreCase)){
                bool ambiguous=group.Count()>1 && !qualified;
                foreach(var obj in group){
                    string prefix=ambiguous && obj.Schema.Length>0?Insert(provider,obj.Schema)+".":"";
                    Add(obj.Name,obj.Kind,obj.Schema.Length>0?obj.Schema:obj.Database,prefix+Insert(provider,obj.Name),_context.TablePosition?5:1);
                }
            }
        }
        if(_context.TablePosition)yield break;
        foreach(var reference in _references){
            if(qualified && !Equal(reference.Alias,qualifier))continue;
            var pool=scoped && reference.Schema.Length==0?visible:objects;
            var matches=pool.Where(o=>Equal(o.Name,reference.Name)&&(reference.Schema.Length==0||InSchema(o,reference.Schema))).Take(2).ToArray();
            if(matches.Length==1)yield return (matches[0],reference);
        }
        if(_references.Count==0 && active!=null && (!qualified || Equal(active.Name,qualifier)))
            yield return (active,new(active.Name,active.Schema,active.Name){AliasSql=Insert(provider,active.Name)});
    }

    public void AddColumns(SqlTableReference reference,IReadOnlyList<ColumnInfo> columns)
    {
        foreach(var column in columns)
            if(Matches(column.Name))_fields.Add((reference,column));
    }
    public IReadOnlyList<SqlCompletionData> Results(IDbProvider? provider)
    {
        var items=new List<SqlCompletionData>(_items);
        if(provider!=null){
            foreach(var group in _fields.GroupBy(f=>f.Column.Name,StringComparer.OrdinalIgnoreCase)){
                bool ambiguous=group.Count()>1 && _context.Qualifier.Length==0;
                foreach(var (reference,column) in group){
                    string insert=(ambiguous?reference.AliasSql+".":"")+Insert(provider,column.Name);
                    string source=reference.Alias==reference.Name?reference.Name:reference.Alias+" · "+reference.Name;
                    string detail=source+" · "+column.Type+(column.PrimaryKey?" · 主键":"")+(column.IsTag?" · 标签":"");
                    if(!string.IsNullOrWhiteSpace(column.Comment))detail+=" · "+column.Comment.ReplaceLineEndings(" ");
                    items.Add(new(column.Name,"字段",detail,insert,6));
                }
            }
        }
        return items.OrderByDescending(i=>i.Priority).ThenBy(i=>i.Text,StringComparer.OrdinalIgnoreCase).Take(300).ToArray();
    }
}
