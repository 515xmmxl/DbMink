using System.Text.RegularExpressions;
using DbMink.Models;
using DbMink.Providers;

namespace DbMink.Services;

public static class TableDesign
{
    public static string Build(IDbProvider db,DatabaseKind kind,DbObject table,IReadOnlyList<FieldDefinition> rows,IReadOnlyList<ColumnInfo>? original)
    {
        if(kind==DatabaseKind.SQLite)
        {
            if(original is not null)throw new InvalidOperationException("SQLite 表设计需要异步构建 SQL。");
            return BuildSqliteCreate(db,table,rows,rows.Any(f=>f.Identity));
        }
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
    public static async Task<string> BuildAsync(IDbProvider db,DatabaseKind kind,DbObject table,IReadOnlyList<FieldDefinition> rows,IReadOnlyList<ColumnInfo>? original,CancellationToken ct=default)
    {
        if(kind==DatabaseKind.SQLite)return await BuildSqliteAsync(db,table,rows,original,ct);
        return Build(db,kind,table,rows,original);
    }

    private static string BuildSqliteCreate(IDbProvider db,DbObject table,IReadOnlyList<FieldDefinition> rows,bool autoIncrement)
    {
        if(rows.Count==0)throw new ArgumentException("表中至少需要一个字段。");
        if(rows.Any(f=>string.IsNullOrWhiteSpace(f.Name)))throw new ArgumentException("请填写字段名称。");
        if(rows.Select(f=>f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rows.Count)throw new ArgumentException("存在重复的字段名称。");
        if(rows.Any(f=>f.Tag))throw new ArgumentException("SQLite 不支持标签字段。");
        if(rows.Count(f=>f.Identity)>1)throw new ArgumentException("请只设置一个自增字段。");
        foreach(var f in rows)
        {
            SchemaTools.ValidType(f.Type);
            ValidateDefault(f);
            ValidateSqliteGeneration(f);
            if(f.Identity&&(!f.PrimaryKey||!f.Type.Trim().Equals("INTEGER",StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"自增字段 {f.Name} 需要为 INTEGER 主键。");
        }
        if(rows.Count(f=>f.PrimaryKey)>1&&rows.Any(f=>f.Identity))throw new ArgumentException("复合主键不支持自增字段。");
        bool inline=autoIncrement && rows.Count(f=>f.PrimaryKey)==1 && rows.Any(f=>f.PrimaryKey&&f.Identity);
        var parts=new List<string>();
        foreach(var f in rows)
        {
            string dt=(f.Default??"").Trim();
            var info=new ColumnInfo(f.Name,f.Type.Trim(),!f.PrimaryKey&&f.Nullable,f.PrimaryKey,dt,f.Comment,false,IsGenerated:f.GenerationExpression.Length>0,HasDefault:dt.Length>0,IsIdentity:f.Identity,
                GenerationExpression:(f.GenerationExpression??"").Trim(),Stored:f.Stored);
            parts.Add(inline&&f.PrimaryKey?db.Quote(f.Name)+" INTEGER PRIMARY KEY AUTOINCREMENT":SchemaTools.ColumnSql(db,DatabaseKind.SQLite,info with{IsIdentity=false}));
        }
        if(!inline && rows.Any(f=>f.PrimaryKey))
            parts.Add("PRIMARY KEY ("+string.Join(", ",rows.Where(f=>f.PrimaryKey).Select(f=>db.Quote(f.Name)))+")");
        return $"CREATE TABLE {db.Qualified(table)} (\n  {string.Join(",\n  ",parts)}\n);";
    }

    private static void ValidateSqliteGeneration(FieldDefinition f)
    {
        var expr=(f.GenerationExpression??"").Trim();
        if(expr.Length==0)return;
        if(expr.IndexOfAny([';','\0'])>=0 || expr.Contains("--") || expr.Contains("/*"))
            throw new ArgumentException($"请检查 {f.Name} 的生成表达式。");
        if(f.PrimaryKey || f.Identity)throw new ArgumentException($"生成列 {f.Name} 不能同时设置为主键或自增。");
        if(!string.IsNullOrWhiteSpace(f.Default))throw new ArgumentException($"生成列 {f.Name} 不能设置默认值。");
    }

    private static void ValidateDefault(FieldDefinition f)
    {
        var value=(f.Default??"").Trim();
        if(value.IndexOfAny([';','\0'])>=0 || value.Contains("--") || value.Contains("/*"))
            throw new ArgumentException($"请检查 {f.Name} 的默认表达式。");
        if(f.Identity && value.Length>0 && value!=f.Original?.Default)
            throw new ArgumentException($"自增字段 {f.Name} 不可再指定默认值。");
    }

    private static async Task<string> BuildSqliteAsync(IDbProvider db,DbObject table,IReadOnlyList<FieldDefinition> rows,IReadOnlyList<ColumnInfo>? original,CancellationToken ct)
    {
        if(rows.Count==0)throw new ArgumentException("表中至少需要一个字段。");
        if(rows.Any(f=>string.IsNullOrWhiteSpace(f.Name)))throw new ArgumentException("请填写字段名称。");
        if(rows.Select(f=>f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rows.Count)throw new ArgumentException("存在重复的字段名称。");
        if(rows.Any(f=>f.Tag))throw new ArgumentException("SQLite 不支持标签字段。");
        if(rows.Count(f=>f.Identity)>1)throw new ArgumentException("请只设置一个自增字段。");
        foreach(var f in rows){SchemaTools.ValidType(f.Type);ValidateDefault(f);ValidateSqliteGeneration(f);}
        if(original is null)return BuildSqliteCreate(db,table,rows,rows.Any(f=>f.Identity));
        if(db is DbMink.Providers.SqliteProvider attachedCheck && !attachedCheck.IsMainDatabase(table.Database))
            throw new NotSupportedException("附加数据库中的表暂不支持在表设计器中修改，请在 SQL 编辑器中操作。");

        string nameLit=DataValues.String(table.Name,DatabaseKind.SQLite);
        var tableSqlResult=await db.QueryAsync($"SELECT sql FROM sqlite_master WHERE type='table' AND name={nameLit}",1,ct);
        if(tableSqlResult.Rows.Count==0)throw new InvalidOperationException("未找到表定义，请刷新对象树后重试。");
        string tableSql=Convert.ToString(tableSqlResult.Rows[0][0])??"";
        if(tableSql.Contains("VIRTUAL TABLE",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("虚拟表不支持在表设计器中修改。");
        var ddlResult=await db.QueryAsync($"SELECT type, name, sql FROM sqlite_master WHERE tbl_name={nameLit} AND type IN ('index','trigger') AND sql IS NOT NULL ORDER BY CASE type WHEN 'index' THEN 0 ELSE 1 END, name",1000,ct);
        var ddls=ddlResult.Rows.Select(r=>(Type:Convert.ToString(r[0])??"",Name:Convert.ToString(r[1])??"",Sql:Convert.ToString(r[2])??"")).ToArray();

        var added=rows.Where(f=>f.Original is null).ToList();
        var removed=original.Where(o=>!rows.Any(r=>ReferenceEquals(r.Original,o))).ToList();
        var changed=rows.Where(f=>f.Original is {} o && DiffersSqlite(f,o)).ToList();
        int existingCount=rows.Count(f=>f.Original is not null);
        bool sameOrder=rows.Where(f=>f.Original is not null).Select(f=>f.Original!.Name)
                .SequenceEqual(original.Where(o=>rows.Any(r=>ReferenceEquals(r.Original,o))).Select(o=>o.Name),StringComparer.Ordinal)
            && rows.Skip(existingCount).All(f=>f.Original is null);

        if(changed.Count==0 && removed.Count==0 && added.Count>0 && sameOrder)
        {
            bool native=true;var statements=new List<string>();
            foreach(var f in added)
            {
                if(f.PrimaryKey||f.Identity)throw new ArgumentException($"SQLite 新增字段 {f.Name} 不能同时设置为主键或自增，请通过 SQL 编辑器重建表。");
                string dt=(f.Default??"").Trim();
                if(f.GenerationExpression.Length>0){native=false;break;}
                if(!f.Nullable && dt.Length==0)throw new ArgumentException($"新增非空字段 {f.Name} 需要填写默认值。");
                if(!f.Nullable && IsNonConstantDefault(dt)){native=false;break;}
                if(IsNonConstantDefault(dt) && dt.Length>=0) { }
                var info=new ColumnInfo(f.Name,f.Type.Trim(),f.Nullable,false,dt,"",false,IsGenerated:false,HasDefault:dt.Length>0,IsIdentity:false);
                if(!SqliteAddColumnSupportsDefault(dt)){native=false;break;}
                statements.Add($"ALTER TABLE {db.Qualified(table)} ADD COLUMN {SchemaTools.ColumnSql(db,DatabaseKind.SQLite,info)};");
            }
            if(native)return string.Join("\n",statements);
        }
        if(changed.Count==0 && added.Count==0 && removed.Count==1 && sameOrder)
        {
            var old=removed[0];
            bool safe=!old.PrimaryKey && !old.IsGenerated;
            if(safe)
            {
                var indexes=await db.IndexesAsync(table,ct);
                safe=!indexes.Any(i=>i.Columns.Equals(old.Name,StringComparison.OrdinalIgnoreCase));
            }
            if(safe)
            {
                var fks=await db.ForeignKeysAsync(table.Database,ct);
                safe=!fks.Any(k=>(k.Table.Equals(table.Name,StringComparison.OrdinalIgnoreCase)&&k.Column.Equals(old.Name,StringComparison.OrdinalIgnoreCase))
                    ||(k.ReferencedTable.Equals(table.Name,StringComparison.OrdinalIgnoreCase)&&k.ReferencedColumn.Equals(old.Name,StringComparison.OrdinalIgnoreCase)));
            }
            if(safe)
            {
                var pattern=new Regex("(?i)(?<![\\w$])"+Regex.Escape(old.Name)+"(?![\\w$])");
                safe=!ddls.Any(d=>d.Type=="trigger"&&pattern.IsMatch(d.Sql));
            }
            if(safe)return $"ALTER TABLE {db.Qualified(table)} DROP COLUMN {db.Quote(old.Name)};";
        }
        if(changed.Count==1 && added.Count==0 && removed.Count==0 && sameOrder)
        {
            var f=changed[0];var o=f.Original!;
            if(f.Name!=o.Name && f.Type.Trim().Equals(o.Type.Trim(),StringComparison.OrdinalIgnoreCase)
                && (f.Default??"").Trim()==(o.Default??"").Trim() && f.Nullable==o.Nullable && f.Identity==o.IsIdentity && f.PrimaryKey==o.PrimaryKey
                && f.GenerationExpression==o.GenerationExpression && f.Stored==o.Stored)
                return $"ALTER TABLE {db.Qualified(table)} RENAME COLUMN {db.Quote(o.Name)} TO {db.Quote(f.Name)};";
        }
        if(changed.Count==0 && added.Count==0 && removed.Count==0 && sameOrder)
            throw new ArgumentException("没有待保存的字段变更。");
        return await BuildSqliteRebuildAsync(db,table,rows,original,ddls,tableSql,ct);
    }

    private static bool IsNonConstantDefault(string expression)
        => expression.StartsWith("CURRENT_",StringComparison.OrdinalIgnoreCase) || expression.Contains('(');

    private static bool SqliteAddColumnSupportsDefault(string expression)
        => expression.Length==0 || !IsNonConstantDefault(expression);

    private static bool DiffersSqlite(FieldDefinition f,ColumnInfo o)
        => f.Name!=o.Name
        || !f.Type.Trim().Equals(o.Type.Trim(),StringComparison.OrdinalIgnoreCase)
        || (f.Default??"").Trim()!=(o.Default??"").Trim()
        || f.Nullable!=o.Nullable
        || f.Identity!=o.IsIdentity
        || f.PrimaryKey!=o.PrimaryKey
        || f.GenerationExpression!=o.GenerationExpression
        || f.Stored!=o.Stored
        || f.Tag!=o.IsTag;

    private static async Task<string> BuildSqliteRebuildAsync(IDbProvider db,DbObject table,IReadOnlyList<FieldDefinition> rows,IReadOnlyList<ColumnInfo> original,
        (string Type,string Name,string Sql)[] ddls,string tableSql,CancellationToken ct)
    {
        var added=rows.Where(f=>f.Original is null).ToList();
        foreach(var f in added)
        {
            if(f.PrimaryKey||f.Identity)throw new ArgumentException($"SQLite 不能直接新增主键或自增字段 {f.Name}，请先在 SQL 编辑器中重建表。");
            if(!f.Nullable && string.IsNullOrWhiteSpace(f.Default) && string.IsNullOrWhiteSpace(f.GenerationExpression))throw new ArgumentException($"新增非空字段 {f.Name} 需要填写默认值，否则无法为已有行生成数据。");
        }
        foreach(var f in rows.Where(f=>f.Identity))
            if(!f.PrimaryKey||!f.Type.Trim().Equals("INTEGER",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"SQLite 自增字段 {f.Name} 需要为 INTEGER 主键。");
        bool pkIdentity=rows.Count(f=>f.PrimaryKey)==1 && rows.Any(f=>f.PrimaryKey&&f.Identity);
        bool withoutRowId=tableSql.Contains("WITHOUT ROWID",StringComparison.OrdinalIgnoreCase);
        bool strict=Regex.IsMatch(tableSql,@"(?<![\w$])STRICT(?![\w$])",RegexOptions.IgnoreCase);
        bool hadAutoIncrement=Regex.IsMatch(tableSql,@"(?<![\w$])AUTOINCREMENT(?![\w$])",RegexOptions.IgnoreCase);
        bool inline=pkIdentity && hadAutoIncrement && rows.Any(f=>f.PrimaryKey&&f.Identity&&f.Type.Trim().Equals("INTEGER",StringComparison.OrdinalIgnoreCase));

        var renames=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in rows)
            if(f.Original is {} o && f.Name!=o.Name)renames[o.Name]=f.Name;

        string tempName="__dbmink_new_"+table.Name;
        var lines=new List<string>{"-- DbMink SQLite 重建表", "PRAGMA foreign_keys = OFF;", "PRAGMA legacy_alter_table = ON;", "BEGIN TRANSACTION;"};
        foreach(var f in rows)
            if(f.Original is {} o && f.Name!=o.Name)
                lines.Add($"ALTER TABLE {db.Qualified(table)} RENAME COLUMN {db.Quote(o.Name)} TO {db.Quote(f.Name)};");

        var parts=new List<string>();
        foreach(var f in rows)
        {
            string dt=(f.Default??"").Trim();
            var info=new ColumnInfo(f.Name,f.Type.Trim(),!f.PrimaryKey&&f.Nullable,f.PrimaryKey,dt,f.Comment,false,IsGenerated:f.GenerationExpression.Length>0,HasDefault:dt.Length>0,IsIdentity:f.Identity,
                GenerationExpression:(f.GenerationExpression??"").Trim(),Stored:f.Stored);
            parts.Add(inline&&f.PrimaryKey
                ? db.Quote(f.Name)+" INTEGER PRIMARY KEY AUTOINCREMENT"
                : SchemaTools.ColumnSql(db,DatabaseKind.SQLite,info with{IsIdentity=false}));
        }
        if(!inline && rows.Any(f=>f.PrimaryKey))
            parts.Add("PRIMARY KEY ("+string.Join(", ",rows.Where(f=>f.PrimaryKey).Select(f=>db.Quote(f.Name)))+")");
        // 保留原表的唯一约束、外键与 CHECK 约束（设计器字段模型不单独表达这些结构）
        var targetNames=rows.Select(f=>f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string Mapped(string name)=>renames.TryGetValue(name,out var n)?n:name;
        var indexList=await db.QueryAsync($"PRAGMA index_list({db.Quote(table.Name)})",100,ct);
        foreach(var r in indexList.Rows)
        {
            if((Convert.ToString(r[3])??"")!="u")continue;
            var indexName=Convert.ToString(r[1])??"";
            if(indexName.Length==0)continue;
            var cols=await db.QueryAsync($"PRAGMA index_info({db.Quote(indexName)})",100,ct);
            var names=cols.Rows.Select(c=>Mapped(Convert.ToString(c[2])??"")).ToArray();
            if(names.Length==0 || names.Any(n=>n.Length==0) || !names.All(targetNames.Contains))continue;
            parts.Add("UNIQUE ("+string.Join(", ",names.Select(db.Quote))+")");
        }
        var fkRows=await db.ForeignKeysAsync(table.Database,ct);
        foreach(var group in fkRows.Where(k=>k.Table.Equals(table.Name,StringComparison.OrdinalIgnoreCase)).GroupBy(k=>k.Name))
        {
            var first=group.First();
            var cols=group.OrderBy(k=>k.Column).Select(k=>Mapped(k.Column)).ToArray();
            if(!cols.All(targetNames.Contains))continue;
            var refCols=group.OrderBy(k=>k.Column).Select(k=>k.ReferencedColumn).ToArray();
            if(refCols.Any(c=>c.Length==0))continue;
            var fkSql=$"FOREIGN KEY ({string.Join(", ",cols.Select(db.Quote))}) REFERENCES {db.Quote(first.ReferencedTable)} ({string.Join(", ",refCols.Select(db.Quote))})";
            if(first.OnUpdate.Length>0 && !first.OnUpdate.Equals("NO ACTION",StringComparison.OrdinalIgnoreCase))fkSql+=" ON UPDATE "+first.OnUpdate;
            if(first.OnDelete.Length>0 && !first.OnDelete.Equals("NO ACTION",StringComparison.OrdinalIgnoreCase))fkSql+=" ON DELETE "+first.OnDelete;
            parts.Add(fkSql);
        }
        foreach(var check in ExtractSqliteChecks(tableSql))
        {
            var text=renames.Count>0?RewriteIdentifiers(check,renames):check;
            parts.Add(text);
        }
        string suffix=(withoutRowId?" WITHOUT ROWID":"")+(strict?(withoutRowId?", STRICT":" STRICT"):"");
        string temp=db.Quote(tempName);
        lines.Add($"CREATE TABLE {temp} (\n  {string.Join(",\n  ",parts)}\n){suffix};");

        var copy=rows.Where(f=>f.Original is not null && string.IsNullOrWhiteSpace(f.GenerationExpression)).Select(f=>f.Name).ToArray();
        if(copy.Length>0)
        {
            var cols=string.Join(", ",copy.Select(db.Quote));
            lines.Add($"INSERT INTO {temp} ({cols}) SELECT {cols} FROM {db.Qualified(table)};");
        }
        lines.Add($"DROP TABLE {db.Qualified(table)};");
        lines.Add($"ALTER TABLE {temp} RENAME TO {db.Quote(table.Name)};");
        foreach(var d in ddls)
        {
            var sql=renames.Count>0?RewriteIdentifiers(d.Sql,renames):d.Sql;
            sql=sql.Trim();
            if(sql.Length==0)continue;
            lines.Add(sql.EndsWith(';')?sql:sql+";");
        }
        lines.Add("COMMIT;");
        lines.Add("PRAGMA legacy_alter_table = OFF;");
        lines.Add("PRAGMA foreign_keys = ON;");
        return string.Join("\n",lines);
    }

    private static List<string> ExtractSqliteChecks(string createSql)
    {
        var result=new List<string>();int i=0;
        while(i<createSql.Length)
        {
            char c=createSql[i],next=i+1<createSql.Length?createSql[i+1]:'\0';
            if(c=='\''){i++;while(i<createSql.Length){if(createSql[i]=='\''){if(i+1<createSql.Length&&createSql[i+1]=='\''){i+=2;continue;}i++;break;}i++;}continue;}
            if(c=='"'||c=='`'||c=='['){char close=c=='['?']':c;i++;while(i<createSql.Length){if(createSql[i]==close){if(close!=']'&&i+1<createSql.Length&&createSql[i+1]==close){i+=2;continue;}i++;break;}i++;}continue;}
            if(c=='-'&&next=='-'){while(i<createSql.Length&&createSql[i] is not ('\r' or '\n'))i++;continue;}
            if(c=='/'&&next=='*'){i+=2;while(i+1<createSql.Length&&!(createSql[i]=='*'&&createSql[i+1]=='/'))i++;i=Math.Min(createSql.Length,i+2);continue;}
            if(char.IsLetter(c)||c=='_')
            {
                int start=i;i++;while(i<createSql.Length&&(char.IsLetterOrDigit(createSql[i])||createSql[i] is '_' or '$'))i++;
                if(createSql[start..i].Equals("CHECK",StringComparison.OrdinalIgnoreCase))
                {
                    int j=i;while(j<createSql.Length&&char.IsWhiteSpace(createSql[j]))j++;
                    if(j<createSql.Length&&createSql[j]=='(')
                    {
                        int depth=0;int end=j;bool ok=false;
                        while(end<createSql.Length)
                        {
                            char ch=createSql[end];
                            if(ch=='\''||ch=='"'||ch=='`'||ch=='[')
                            {
                                char close=ch=='['?']':ch;end++;
                                while(end<createSql.Length){if(createSql[end]==close){if(close!=']'&&end+1<createSql.Length&&createSql[end+1]==close){end+=2;continue;}end++;break;}end++;}
                                continue;
                            }
                            if(ch=='(')depth++;
                            else if(ch==')'){depth--;if(depth==0){end++;ok=true;break;}}
                            end++;
                        }
                        if(ok){result.Add("CHECK "+createSql[j..end]);i=end;continue;}
                    }
                }
                continue;
            }
            i++;
        }
        return result;
    }

    private static string RewriteIdentifiers(string sql,IReadOnlyDictionary<string,string> map)
    {
        var output=new System.Text.StringBuilder(sql.Length+32);
        int i=0;
        while(i<sql.Length)
        {
            char c=sql[i],next=i+1<sql.Length?sql[i+1]:'\0';
            if(c=='\''){int start=i;i++;while(i<sql.Length){if(sql[i]=='\''){if(i+1<sql.Length&&sql[i+1]=='\''){i+=2;continue;}i++;break;}i++;}output.Append(sql,start,i-start);continue;}
            if(c=='-'&&next=='-'){int start=i;while(i<sql.Length&&sql[i] is not ('\r' or '\n'))i++;output.Append(sql,start,i-start);continue;}
            if(c=='/'&&next=='*'){int start=i;i+=2;while(i+1<sql.Length&&!(sql[i]=='*'&&sql[i+1]=='/'))i++;if(i+1<sql.Length)i+=2;output.Append(sql,start,i-start);continue;}
            if(c is '"' or '`' or '[')
            {
                char close=c=='['?']':c;int start=i;i++;var ident=new System.Text.StringBuilder();
                while(i<sql.Length)
                {
                    if(sql[i]==close)
                    {
                        if(close!=']'&&i+1<sql.Length&&sql[i+1]==close){ident.Append(close);i+=2;continue;}
                        i++;break;
                    }
                    ident.Append(sql[i]);i++;
                }
                var text=ident.ToString();
                if(map.TryGetValue(text,out var mapped))
                {
                    var escaped=close=='['?mapped.Replace("]","]]"):close=='"'?mapped.Replace("\"","\"\""):mapped.Replace("`","``");
                    output.Append(c).Append(escaped).Append(close);
                }
                else output.Append(sql,start,i-start);
                continue;
            }
            if(char.IsLetter(c)||c=='_'||c=='$')
            {
                int start=i;i++;while(i<sql.Length&&(char.IsLetterOrDigit(sql[i])||sql[i] is '_' or '$'))i++;
                var word=sql[start..i];
                output.Append(map.TryGetValue(word,out var mapped)?mapped:word);
                continue;
            }
            output.Append(c);i++;
        }
        return output.ToString();
    }
}