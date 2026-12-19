using System.Text.RegularExpressions;
using DbMink.Models;
using DbMink.Providers;

namespace DbMink.Services;

public static class TableDesign
{
    public static string Build(IDbProvider db,DatabaseKind kind,DbObject table,IReadOnlyList<FieldDefinition> rows,IReadOnlyList<ColumnInfo>? original)
    {
        if(rows.Count==0)throw new ArgumentException("表中至少需要一个字段。");
        if(rows.Any(f=>string.IsNullOrWhiteSpace(f.Name)))throw new ArgumentException("请填写字段名称。");
        if(rows.Select(f=>f.Name).Distinct(kind==DatabaseKind.PostgreSQL?StringComparer.Ordinal:StringComparer.OrdinalIgnoreCase).Count()!=rows.Count)
            throw new ArgumentException("存在重复的字段名称。");
        if(rows.Count(f=>f.Identity)>1)throw new ArgumentException("请只设置一个自增字段。");
        if(table.Kind!="超级表" && rows.Any(f=>f.Tag && f.Original is null))throw new ArgumentException("只有超级表可以新增标签。");
        string target=db.Qualified(table);
        string Column(FieldDefinition f){
            var old=f.Original;
            if(f.Identity && !string.IsNullOrWhiteSpace(f.Default) && f.Default!=old?.Default)
                throw new ArgumentException($"自增字段 {f.Name} 不可再指定默认值。");
            if(kind==DatabaseKind.MySQL && f.Identity && !f.PrimaryKey && old?.IsIdentity!=true)
                throw new ArgumentException("新增的 MySQL 自增字段需要设为主键。");
            if(f.Default.IndexOfAny([';','\0'])>=0 || f.Default.Contains("--") || f.Default.Contains("/*"))
                throw new ArgumentException($"请检查 {f.Name} 的默认表达式。");
            string value=f.Default.Trim();
            if(kind==DatabaseKind.MySQL && old is not null){
                if(!Regex.IsMatch(old.Extra,@"^(?:auto_increment|DEFAULT_GENERATED)?$",RegexOptions.IgnoreCase))
                    throw new ArgumentException($"字段 {f.Name} 带有特殊属性 {old.Extra}，请在 SQL 编辑器中修改。");
            }
            var column=new ColumnInfo(f.Name,f.Type,!f.PrimaryKey&&f.Nullable,f.PrimaryKey,value,f.Comment,f.Tag,HasDefault:value.Length>0,IsIdentity:f.Identity);
            string sql=SchemaTools.ColumnSql(db,kind,column with {Collation=old?.Collation??""});
            if(kind==DatabaseKind.MySQL){
                if(!string.IsNullOrEmpty(f.Comment)){
                    if(f.Comment.Contains('\\') || f.Comment.Contains('\0'))throw new ArgumentException("请在 SQL 编辑器中设置包含反斜杠或空字符的注释。");
                    sql+=" COMMENT '"+f.Comment.Replace("'","''")+"'";
                }
            }
            return sql;
        }
        if(original is null){
            if(kind==DatabaseKind.TDengine && (rows[0].Tag || !rows[0].Type.Equals("timestamp",StringComparison.OrdinalIgnoreCase)))throw new ArgumentException("TDengine 首字段需要为 TIMESTAMP。");
            if(table.Kind=="超级表" && !rows.Any(f=>f.Tag))throw new ArgumentException("超级表需要至少一个标签。");
            var parts=rows.Where(f=>!f.Tag).Select(Column).ToList();
            var keys=rows.Where(f=>f.PrimaryKey).Select(f=>db.Quote(f.Name)).ToArray();
            if(keys.Length>0 && kind!=DatabaseKind.TDengine)parts.Add("PRIMARY KEY ("+string.Join(", ",keys)+")");
            var tags=rows.Where(f=>f.Tag).Select(Column).ToArray();
            return $"CREATE {(table.Kind=="超级表"?"STABLE":"TABLE")} {target} (\n  {string.Join(",\n  ",parts)}\n)"+
                (tags.Length>0?" TAGS ("+string.Join(", ",tags)+")":"")+";";
        }

        var changes=new List<string>();
        var defaults=new List<string>();
        foreach(var f in rows){
            if(f.Original is not {} old){
                if(f.PrimaryKey)throw new ArgumentException("请通过 SQL 编辑器确认现有表的主键调整。");
                changes.Add("ADD "+(kind==DatabaseKind.SqlServer?"":f.Tag?"TAG ":"COLUMN ")+Column(f));
                continue;
            }
            if(f.Name==old.Name && f.Type==old.Type && f.Default==old.Default && f.Nullable==old.Nullable && f.Identity==old.IsIdentity
                && f.PrimaryKey==old.PrimaryKey && f.Tag==old.IsTag && f.Comment==old.Comment)continue;
            if(old.IsGenerated && !old.IsIdentity)throw new ArgumentException($"计算列 {old.Name} 需要通过原始定义修改。");
            if(f.PrimaryKey!=old.PrimaryKey || f.Tag!=old.IsTag || (kind!=DatabaseKind.MySQL && (f.Identity!=old.IsIdentity || f.Name!=old.Name)))
                throw new ArgumentException($"请在 SQL 编辑器中修改 {old.Name} 的名称、主键、自增或标签属性。");
            string name=db.Quote(old.Name);
            if(kind==DatabaseKind.MySQL){
                changes.Add((f.Name==old.Name?"MODIFY COLUMN ":$"CHANGE COLUMN {name} ")+Column(f));
            }else{
                var type=SchemaTools.ValidType(f.Type);
                if(kind==DatabaseKind.TDengine){
                    if(f.Type!=old.Type)changes.Add($"MODIFY {(f.Tag?"TAG":"COLUMN")} {name} {type}");
                    continue;
                }
                if(kind==DatabaseKind.SqlServer){
                    if(f.Type!=old.Type || f.Nullable!=old.Nullable)changes.Add($"ALTER COLUMN {name} {type} {(f.Nullable?"NULL":"NOT NULL")}");
                }else{
                    if(f.Type!=old.Type)changes.Add($"ALTER COLUMN {name} TYPE {type}");
                    if(f.Nullable!=old.Nullable)changes.Add($"ALTER COLUMN {name} {(f.Nullable?"DROP":"SET")} NOT NULL");
                }
                if(f.Default!=old.Default){
                    _=Column(f);
                    if(kind==DatabaseKind.SqlServer)
                        defaults.Add(SchemaTools.SqlServerDefault(db,table,old with{Default=f.Default,HasDefault=!string.IsNullOrWhiteSpace(f.Default)}));
                    else changes.Add($"ALTER COLUMN {name} "+(string.IsNullOrWhiteSpace(f.Default)?"DROP DEFAULT":"SET DEFAULT "+f.Default));
                }
            }
        }
        foreach(var old in original.Where(c=>!rows.Any(r=>ReferenceEquals(r.Original,c)))){
            if(old.PrimaryKey)throw new ArgumentException("请在 SQL 编辑器中确认主键字段的删除操作。");
            changes.Add($"DROP {(old.IsTag?"TAG":"COLUMN")} {db.Quote(old.Name)}");
        }
        if(changes.Count==0 && defaults.Count==0)throw new ArgumentException("没有待保存的字段变更。");
        return kind==DatabaseKind.MySQL?$"ALTER TABLE {target}\n  "+string.Join(",\n  ",changes)+";":
            string.Join("\n",changes.Select(c=>$"ALTER TABLE {target} {c};").Concat(defaults));
    }
}
