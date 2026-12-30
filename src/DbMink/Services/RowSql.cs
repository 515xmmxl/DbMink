using DbMink.Models;
using DbMink.Providers;

namespace DbMink.Services;

public static class RowSql
{
    public static string Create(IDbProvider provider,QueryTab tab,IReadOnlyList<object?> values,
        IReadOnlyList<object?>? original,bool update)
    {
        var names=tab.Result?.Columns??throw new InvalidOperationException("没有可复制的结果。");
        if(names.Count==0 || names.Count!=values.Count || names.Distinct(StringComparer.Ordinal).Count()!=names.Count)
            throw new InvalidOperationException("需要无重复的字段名称，请为重复列设置别名。");
        var kind=tab.Connection?.Kind??DatabaseKind.MySQL;
        var table=tab.Table is {} obj ? provider.Qualified(obj) : provider.Quote("table_name");
        var columns=tab.Edits?.Columns;
        var fields=Enumerable.Range(0,names.Count).Where(i=>columns is null || (!columns[i].IsGenerated && !(columns[i].IsIdentity && kind!=DatabaseKind.SQLite))).ToArray();
        string Name(int i)=>provider.Quote(names[i]);
        string Literal(object? value)=>value is Array and not byte[]
            ? throw new NotSupportedException("数组值无法安全转换为 SQL。")
            : DataValues.Literal(value,kind);
        if(!update){
            if(fields.Length==0)throw new InvalidOperationException("没有可插入的字段。");
            return $"INSERT INTO {table} ({string.Join(", ",fields.Select(Name))}) VALUES ({string.Join(", ",fields.Select(i=>Literal(values[i])))});";
        }
        if(tab.Table is null || columns is null || !columns.Any(c=>c.PrimaryKey) || original?.Count!=names.Count)
            throw new InvalidOperationException("复制 UPDATE 需要有主键的表和已存在的记录。");
        var keys=Enumerable.Range(0,names.Count).Where(i=>columns[i].PrimaryKey).ToArray();
        if(keys.Any(i=>original[i] is null or DBNull))throw new InvalidOperationException("缺少原始主键值。");
        var assignments=fields.Where(i=>!columns[i].PrimaryKey).Select(i=>$"{Name(i)} = {Literal(values[i])}").ToArray();
        if(assignments.Length==0)throw new InvalidOperationException("没有可更新的非主键字段。");
        var where=string.Join(" AND ",keys.Select(i=>$"{Name(i)} = {Literal(original[i])}"));
        return $"UPDATE {table} SET {string.Join(", ",assignments)} WHERE {where};";
    }
}
