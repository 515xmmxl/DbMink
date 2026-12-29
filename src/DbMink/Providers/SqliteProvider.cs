using System.Data;
using System.Data.Common;
using System.Globalization;
using DbMink.Models;
using DbMink.Services;
using Microsoft.Data.Sqlite;

namespace DbMink.Providers;

public sealed class SqliteProvider(ConnectionProfile profile) : IDbProvider, IEditableDbProvider, ILiteObjectProvider
{
    private SqliteConnection? _connection;

    public static string LogicalDatabase(ConnectionProfile p)
        => string.IsNullOrWhiteSpace(p.FilePath) ? "main" : Path.GetFileName(p.FilePath);

    public static void CreateEmptyFile(string path)
    {
        if(string.IsNullOrWhiteSpace(path))throw new InvalidOperationException("请指定 SQLite 数据库文件路径。");
        var full=Path.GetFullPath(path);
        var dir=Path.GetDirectoryName(full);
        if(!string.IsNullOrWhiteSpace(dir))Directory.CreateDirectory(dir);
        if(File.Exists(full) && new FileInfo(full).Length>0)return;
        using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=full,Mode=SqliteOpenMode.ReadWriteCreate,Pooling=false}.ConnectionString);
        connection.Open();
        using var command=connection.CreateCommand();
        command.CommandText="PRAGMA user_version = 0;";
        command.ExecuteNonQuery();
    }

    private string FilePath()
    {
        if(string.IsNullOrWhiteSpace(profile.FilePath))throw new InvalidOperationException("未指定 SQLite 数据库文件。");
        return Path.GetFullPath(profile.FilePath);
    }

    private static string FormatError(SqliteException ex, bool readOnly)
    {
        var message=ex.Message??"";
        if(readOnly && ex.SqliteErrorCode==8)return "当前连接为只读模式，禁止写入。";
        return ex.SqliteErrorCode switch{
            26 or 11 => "所选文件不是有效的 SQLite 数据库，或为不支持的加密数据库。",
            5 or 6 => "数据库文件被其他程序锁定，请稍后重试。",
            8 => "数据库文件为只读，无法写入。",
            14 => "无法打开 SQLite 数据库文件，请检查路径与访问权限。",
            19 => "违反数据库约束："+message,
            _ => "SQLite 执行失败："+message
        };
    }

    private static Exception Translate(Exception ex, bool readOnly)
        => ex switch{
            SqliteException sqlite => new InvalidOperationException(FormatError(sqlite,readOnly),ex),
            _=>ex
        };

    private SqliteConnectionStringBuilder ConnectionString()=>new(){
        DataSource=FilePath(),
        Mode=profile.ReadOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate,
        Pooling=profile.UsePooling,
        DefaultTimeout=Math.Max(1,profile.Timeout)
    };

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        if(_connection is not null)return _connection;
        var path=FilePath();
        if(!File.Exists(path))throw new InvalidOperationException("SQLite 数据库文件不存在："+path);
        try
        {
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            {
                if(stream.Length>0)
                {
                    var header=new byte[16];
                    var read=0;
                    while(read<header.Length){var n=await stream.ReadAsync(header.AsMemory(read,header.Length-read),ct);if(n==0)break;read+=n;}
                    if(read!=16 || header[0]!=(byte)'S' || header[1]!=(byte)'Q' || header[2]!=(byte)'L' || header[3]!=(byte)'i' || header[4]!=(byte)'t' || header[5]!=(byte)'e')
                        throw new InvalidOperationException("所选文件不是有效的 SQLite 数据库，或为不支持的加密数据库。");
                }
            }
        }
        catch(InvalidOperationException){throw;}
        catch(Exception ex){throw new InvalidOperationException("无法读取 SQLite 数据库文件："+ex.Message,ex);}
        var connection=new SqliteConnection(ConnectionString().ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using(var command=connection.CreateCommand())
            {
                command.CommandText="PRAGMA busy_timeout = "+(Math.Max(1,profile.Timeout)*1000)+"; PRAGMA foreign_keys = "+(profile.ForeignKeys?"ON":"OFF")+";";
                await command.ExecuteNonQueryAsync(ct);
            }
            _connection=connection;return connection;
        }
        catch(SqliteException ex){await connection.DisposeAsync();throw Translate(ex,profile.ReadOnly);}
        catch{await connection.DisposeAsync();throw;}
    }

    public async Task TestAsync(CancellationToken ct)
    {
        var conn=await OpenAsync(ct);
        await using var command=conn.CreateCommand();
        command.CommandText="SELECT sqlite_version();";
        await command.ExecuteScalarAsync(ct);
        command.CommandText="SELECT count(*) FROM sqlite_master;";
        await command.ExecuteScalarAsync(ct);
    }

    public string Quote(string name)=>"\""+name.Replace("\"","\"\"")+"\"";
    public string Qualified(DbObject table)=>Quote(table.Name);

    public string PageSql(DbObject table,string filter,int page,int size)
    {
        if(page<0||size is <1 or >500)throw new ArgumentOutOfRangeException(nameof(size));
        var sql=$"SELECT * FROM {Qualified(table)}"+(string.IsNullOrWhiteSpace(filter)?"":" WHERE "+filter);
        return $"{sql} LIMIT {size} OFFSET {(long)page*size};";
    }

    public BrowseQuery BuildBrowse(DbObject table,IReadOnlyList<ColumnInfo> columns,string filter,int page,int size,BrowseSort? sort=null,bool probeNext=false)
    {
        if(page<0||size is <1 or >500)throw new ArgumentOutOfRangeException(nameof(size));
        var order=new List<string>();
        if(sort is not null){
            var column=columns.FirstOrDefault(c=>c.Name==sort.Column)??throw new ArgumentException("排序字段不存在，请重新打开表。");
            order.Add(Quote(column.Name)+(sort.Descending?" DESC":" ASC"));
        }
        order.AddRange(columns.Where(c=>c.PrimaryKey && c.Name!=sort?.Column).Select(c=>Quote(c.Name)));
        var select=columns.Count==0?"rowid":string.Join(", ",columns.Select(c=>Quote(c.Name)));
        var sql=$"SELECT {select} FROM {Qualified(table)}"+(string.IsNullOrWhiteSpace(filter)?"":" WHERE "+filter);
        if(order.Count>0)sql+=" ORDER BY "+string.Join(", ",order);
        int fetch=probeNext?size+1:size;
        return new($"{sql} LIMIT {fetch} OFFSET {(long)page*size};",[]);
    }

    public async Task<IReadOnlyList<ColumnInfo>> BrowseColumnsAsync(DbObject table,CancellationToken ct)
    {
        var columns=await ColumnsAsync(table,ct);
        if(table.Kind!="表" || columns.Any(c=>c.PrimaryKey))return columns;
        if(await IsWithoutRowIdAsync(table,ct))return columns;
        var names=columns.Select(c=>c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var alias=new[]{"rowid","_rowid_","oid"}.FirstOrDefault(a=>!names.Contains(a));
        if(alias is null)return columns;
        var list=new List<ColumnInfo>(columns.Count+1)
        {
            new(alias,"INTEGER",false,true,"","",IsGenerated:true,IsIdentity:true){Extra="sqlite-rowid"}
        };
        list.AddRange(columns);
        return list;
    }

    private async Task<bool> IsWithoutRowIdAsync(DbObject table,CancellationToken ct)
    {
        var result=await Metadata("SELECT sql FROM sqlite_master WHERE type='table' AND name=@name",ct,("@name",table.Name));
        if(result.Rows.Count==0)return false;
        var sql=Text(result.Rows[0][0]);
        return sql.Contains("WITHOUT ROWID",StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> TableSqlContainsAsync(DbObject table,string keyword,CancellationToken ct)
    {
        var result=await Metadata("SELECT sql FROM sqlite_master WHERE type='table' AND name=@name",ct,("@name",table.Name));
        return result.Rows.Count>0 && Text(result.Rows[0][0]).Contains(keyword,StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<string>> DatabasesAsync(CancellationToken ct)
    {
        await OpenAsync(ct);
        return [LogicalDatabase(profile)];
    }

    private static string ObjectKind(string type)=>type switch{"table"=>"表","view"=>"视图","index"=>"索引","trigger"=>"触发器",_=>type};

    public async Task<IReadOnlyList<DbObject>> ObjectsAsync(string database,CancellationToken ct)
    {
        var result=await Metadata("SELECT type,name,tbl_name FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY CASE type WHEN 'table' THEN 0 WHEN 'view' THEN 1 WHEN 'index' THEN 2 ELSE 3 END, name",ct);
        return result.Rows.Select(r=>new DbObject(database,"",Text(r[1]),ObjectKind(Text(r[0])))).ToArray();
    }

    public async Task<IReadOnlyList<DbObject>> ObjectsLiteAsync(string database,CancellationToken ct)
    {
        var result=await Metadata("SELECT type,name FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' AND type IN ('table','view') ORDER BY type DESC, name",ct);
        return result.Rows.Select(r=>new DbObject(database,"",Text(r[1]),ObjectKind(Text(r[0])))).ToArray();
    }

    public async Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(DbObject table,CancellationToken ct)
    {
        var rows=await Metadata($"PRAGMA table_xinfo({Quote(table.Name)})",ct);
        var raw=rows.Rows.Select(r=>(Name:Text(r[1]),Type:Text(r[2]),NotNull:Int(r[3])!=0,Default:r[4] is null or DBNull?"":Text(r[4]),HasDefault:r[4] is not null and not DBNull,Pk:Int(r[5]),Hidden:Int(r[6]))).ToArray();
        var pkCount=raw.Count(c=>c.Pk>0);
        return raw.Select(c=>{
            bool generated=c.Hidden is 1 or 2 or 3;
            bool identity=c.Pk>0 && pkCount==1 && c.Type.Trim().Equals("INTEGER",StringComparison.OrdinalIgnoreCase);
            return new ColumnInfo(c.Name,c.Type,c.NotNull==false && c.Pk==0,c.Pk>0,c.Default,"",
                IsGenerated:generated && c.Hidden!=1,HasDefault:c.HasDefault,IsIdentity:identity){Extra=generated?"generated":""};
        }).ToArray();
    }

    private static int Int(object? value)=>value is null or DBNull?0:Convert.ToInt32(value,CultureInfo.InvariantCulture);
    private static long Long(object? value)=>value is null or DBNull?0:Convert.ToInt64(value,CultureInfo.InvariantCulture);
    private static string Text(object? x)=>x is null or DBNull?"":Convert.ToString(x,CultureInfo.InvariantCulture)??"";

    public async Task<IReadOnlyList<IndexInfo>> IndexesAsync(DbObject table,CancellationToken ct)
    {
        var list=await Metadata($"PRAGMA index_list({Quote(table.Name)})",ct);
        var result=new List<IndexInfo>();
        foreach(var r in list.Rows)
        {
            var name=Text(r[1]);if(name.StartsWith("sqlite_autoindex_",StringComparison.OrdinalIgnoreCase))continue;
            bool unique=Int(r[2])!=0;var origin=Text(r[3]);
            var cols=await Metadata($"PRAGMA index_info({Quote(name)})",ct);
            foreach(var c in cols.Rows)
            {
                var column=Text(c[2]);if(column.Length==0)column="(表达式)";
                string kind=origin=="pk"?"主键":unique?"唯一":"普通";
                result.Add(new IndexInfo(name,column,kind));
            }
        }
        return result;
    }

    public async Task<IReadOnlyList<ForeignKeyInfo>> ForeignKeysAsync(string database,CancellationToken ct)
    {
        var tables=await Metadata("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name",ct);
        var result=new List<ForeignKeyInfo>();
        var pkCache=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
        async Task<List<string>> PkColumnsAsync(string name)
        {
            if(pkCache.TryGetValue(name,out var cached))return cached;
            var cols=await Metadata($"PRAGMA table_info({Quote(name)})",ct);
            var pk=cols.Rows.Select(r=>(Name:Text(r[1]),Pk:Int(r[5]))).Where(c=>c.Pk>0).OrderBy(c=>c.Pk).Select(c=>c.Name).ToList();
            pkCache[name]=pk;return pk;
        }
        foreach(var row in tables.Rows)
        {
            var table=Text(row[0]);
            var fks=await Metadata($"PRAGMA foreign_key_list({Quote(table)})",ct);
            foreach(var group in fks.Rows.GroupBy(r=>Int(r[0])).OrderBy(g=>g.Key))
            {
                var ordered=group.OrderBy(r=>Int(r[1])).ToArray();
                string referenced=Text(ordered[0][2]);
                var pk=ordered.Any(r=>Text(r[4]).Length==0)?await PkColumnsAsync(referenced):[];
                for(int i=0;i<ordered.Length;i++)
                {
                    var r=ordered[i];
                    var to=Text(r[4]);if(to.Length==0 && i<pk.Count)to=pk[i];
                    result.Add(new ForeignKeyInfo($"fk_{table}_{group.Key}","",table,Text(r[3]),"",referenced,to,
                        NormalizeAction(Text(r[6])),NormalizeAction(Text(r[5]))));
                }
            }
        }
        return result;
    }

    private static string NormalizeAction(string action)=>action.ToUpperInvariant() switch{
        "NO ACTION"=>"NO ACTION","RESTRICT"=>"RESTRICT","CASCADE"=>"CASCADE","SET NULL"=>"SET NULL","SET DEFAULT"=>"SET DEFAULT",_=>"NO ACTION"};

    public async Task<string> DefinitionAsync(DbObject obj,CancellationToken ct)
    {
        var result=await Metadata("SELECT sql FROM sqlite_master WHERE type=@type AND name=@name",ct,("@type",obj.Kind switch{"表"=>"table","视图"=>"view","索引"=>"index","触发器"=>"trigger",_=>"table"}),("@name",obj.Name));
        if(result.Rows.Count==0 || result.Rows[0][0] is null or DBNull)return "";
        var sql=Text(result.Rows[0][0]).TrimEnd();
        return sql.EndsWith(';')?sql:sql+";";
    }

    public async Task<TableInfo> TableInfoAsync(DbObject table,CancellationToken ct)
    {
        var entries=new List<(string Label,string Value)>();
        var sqlResult=await Metadata("SELECT sql FROM sqlite_master WHERE type='table' AND name=@name",ct,("@name",table.Name));
        if(sqlResult.Rows.Count==0)throw new InvalidOperationException("未找到表信息。");
        var createSql=Text(sqlResult.Rows[0][0]);
        entries.Add(("对象类型",createSql.Contains("VIRTUAL TABLE",StringComparison.OrdinalIgnoreCase)?"虚拟表":"表"));
        var countResult=await QueryAsync($"SELECT COUNT(*) FROM {Quote(table.Name)}",1,ct);
        if(countResult.Rows.Count>0)entries.Add(("行数",TableInfoFormat.Count(countResult.Rows[0][0])));
        var columns=await ColumnsAsync(table,ct);
        entries.Add(("列数",TableInfoFormat.Count(columns.Count)));
        var indexResult=await QueryAsync($"SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND tbl_name={DataValues.String(table.Name,DatabaseKind.SQLite)} AND sql IS NOT NULL",1,ct);
        if(indexResult.Rows.Count>0)entries.Add(("索引数",TableInfoFormat.Count(indexResult.Rows[0][0])));
        var triggerResult=await QueryAsync($"SELECT COUNT(*) FROM sqlite_master WHERE type='trigger' AND tbl_name={DataValues.String(table.Name,DatabaseKind.SQLite)}",1,ct);
        if(triggerResult.Rows.Count>0)entries.Add(("触发器数",TableInfoFormat.Count(triggerResult.Rows[0][0])));
        entries.Add(("WITHOUT ROWID",createSql.Contains("WITHOUT ROWID",StringComparison.OrdinalIgnoreCase)?"是":"否"));
        if(createSql.Contains("STRICT",StringComparison.OrdinalIgnoreCase))entries.Add(("STRICT 表","是"));
        var seq=await Metadata("SELECT seq FROM sqlite_sequence WHERE name=@name",ct,("@name",table.Name));
        if(seq.Rows.Count>0)entries.Add(("自增序列",TableInfoFormat.Count(seq.Rows[0][0])));
        var pageSize=await Metadata("PRAGMA page_size",ct);
        if(pageSize.Rows.Count>0)entries.Add(("页面大小",TableInfoFormat.Bytes(Long(pageSize.Rows[0][0]))));
        var encoding=await Metadata("PRAGMA encoding",ct);
        if(encoding.Rows.Count>0)entries.Add(("编码",Text(encoding.Rows[0][0])));
        try{var info=new FileInfo(FilePath());if(info.Exists)entries.Add(("文件大小",TableInfoFormat.Bytes(info.Length)));}catch{}
        return new(entries.Select(e=>new TableInfoEntry(e.Label,e.Value)).ToArray());
    }

    public async Task<QueryResult> QueryAsync(string sql,int limit,CancellationToken ct)=>await RunQueryAsync(sql,[],limit,ct);

    private async Task<QueryResult> RunQueryAsync(string sql,IReadOnlyList<(string Name,object? Value)> parameters,int limit,CancellationToken ct)
    {
        var conn=await OpenAsync(ct);
        try
        {
            await using var command=conn.CreateCommand();
            command.CommandText=sql;command.CommandTimeout=0;
            foreach(var (name,value) in parameters){var p=command.CreateParameter();p.ParameterName=name;p.Value=value??DBNull.Value;command.Parameters.Add(p);}
            await using var reader=await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess,ct);
            var columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
            var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetFieldType).ToArray();
            var columnTypes=ColumnTypeNames(reader);
            var rows=new List<object?[]>();bool truncated=false;
            while(await reader.ReadAsync(ct))
            {
                if(rows.Count>=limit){truncated=true;break;}
                var row=new object?[reader.FieldCount];
                for(int i=0;i<row.Length;i++)row[i]=await reader.IsDBNullAsync(i,ct)?null:reader.GetValue(i);
                rows.Add(row);
            }
            return new(columns,rows,reader.RecordsAffected,truncated,types,null,columnTypes);
        }
        catch(OperationCanceledException)
        {
            var stale=_connection;_connection=null;
            if(stale is not null){try{await stale.DisposeAsync();}catch{}}
            throw new OperationCanceledException(ct);
        }
        catch(SqliteException ex) when(ct.IsCancellationRequested)
        {
            var stale=_connection;_connection=null;
            if(stale is not null){try{await stale.DisposeAsync();}catch{}}
            throw new OperationCanceledException("操作已取消。",ex,ct);
        }
        catch(Exception ex){throw Translate(ex,profile.ReadOnly);}
    }

    private static string[] ColumnTypeNames(DbDataReader reader)
    {
        var names=new string[reader.FieldCount];
        for(int i=0;i<names.Length;i++){try{names[i]=reader.GetDataTypeName(i)??"";}catch{names[i]="";}}
        return names;
    }

    public async Task<IReadOnlyList<QueryResult>> QueryMultipleAsync(string sql,int limit,CancellationToken ct)
    {
        var results=new List<QueryResult>();
        await foreach(var batch in SqlScript.ReadAsync(new StringReader(sql),DatabaseKind.SQLite,ct))
        {
            results.Add(await RunQueryAsync(batch.Sql,[],limit,ct));
            if(results.Count>100)throw new InvalidOperationException("一次最多保留 100 个结果集，请拆分脚本。");
        }
        if(results.Count==0)results.Add(new QueryResult([],[],0,false));
        return results;
    }

    public async Task<IReadOnlyList<QueryResult>> ExplainAsync(string sql,CancellationToken ct)
    {
        var trimmed=sql.TrimStart();
        var statement=trimmed.StartsWith("EXPLAIN",StringComparison.OrdinalIgnoreCase)?sql:"EXPLAIN QUERY PLAN "+sql;
        return await QueryMultipleAsync(statement,500,ct);
    }

    public async IAsyncEnumerable<QueryResult> StreamAsync(string sql,int batchSize,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if(batchSize is <1 or >10000)throw new ArgumentOutOfRangeException(nameof(batchSize));
        var connection=await OpenAsync(ct);
        await using var cmd=connection.CreateCommand();cmd.CommandText=sql;cmd.CommandTimeout=0;
        SqliteDataReader reader;
        try{reader=(SqliteDataReader)await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess,ct);}
        catch(SqliteException ex){throw Translate(ex,profile.ReadOnly);}
        await using(reader)
        {
            var columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
            var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetFieldType).ToArray();
            var columnTypes=ColumnTypeNames(reader);
            var rows=new List<object?[]>();bool yielded=false;
            while(await reader.ReadAsync(ct))
            {
                var values=new object?[reader.FieldCount];
                for(int i=0;i<values.Length;i++)values[i]=await reader.IsDBNullAsync(i,ct)?null:reader.GetValue(i);
                rows.Add(values);
                if(rows.Count==batchSize){yield return new(columns,rows,0,false,types,null,columnTypes);rows=[];yielded=true;}
            }
            if(rows.Count>0 || !yielded)yield return new(columns,rows,0,false,types,null,columnTypes);
        }
    }

    public async Task<object?[]> ReadValuesAsync(DbObject table,IReadOnlyList<ColumnInfo> columns,IReadOnlyList<ColumnInfo> keyColumns,IReadOnlyList<object?> keyValues,CancellationToken ct)
    {
        if(columns.Count==0)return [];
        if(keyColumns.Count==0)throw new InvalidOperationException("该对象没有主键，无法按行读取完整内容。");
        if(keyValues.Count!=keyColumns.Count)throw new ArgumentException("主键值数量与主键字段不一致。",nameof(keyValues));
        var parameters=keyColumns.Select((column,index)=>("@k"+index,keyValues[index] is null or DBNull?(object?)DBNull.Value:keyValues[index])).ToArray();
        var sql=$"SELECT {string.Join(", ",columns.Select(c=>Quote(c.Name)))} FROM {Qualified(table)} WHERE {string.Join(" AND ",keyColumns.Select((c,i)=>Quote(c.Name)+" = @k"+i))}";
        var result=await RunQueryAsync(sql,parameters,1,ct);
        if(result.Rows.Count==0)throw new InvalidOperationException("该行已不存在或主键已变化，请刷新后重试。");
        return result.Rows[0];
    }

    public async Task<int> ApplyChangesAsync(DbObject table,IReadOnlyList<RowChange> changes,CancellationToken ct)
    {
        if(profile.ReadOnly)throw new InvalidOperationException("当前连接为只读模式，禁止编辑数据。");
        var columns=await BrowseColumnsAsync(table,ct);
        var commands=EditCommandBuilder.Build(this,DatabaseKind.SQLite,table,columns,changes);
        return await RelationalBatchWriter.ApplyAsync(await OpenAsync(ct),commands,ct);
    }

    public async Task<long> InsertRowsAsync(DbObject table,IReadOnlyList<string> columns,IAsyncEnumerable<object?[]> rows,IProgress<TransferProgress>? progress,CancellationToken ct)
    {
        if(profile.ReadOnly)throw new InvalidOperationException("当前连接为只读模式，禁止写入数据。");
        if(table.Kind!="表")throw new InvalidOperationException("批量写入仅支持普通表。");
        var metadata=await ColumnsAsync(table,ct);var known=metadata.ToDictionary(c=>c.Name,StringComparer.Ordinal);
        if(columns.Count==0 || columns.Distinct(StringComparer.Ordinal).Count()!=columns.Count || columns.Any(n=>!known.TryGetValue(n,out var col)||col.IsGenerated))throw new InvalidOperationException("映射字段重复、无效或包含生成字段。");
        var connection=await OpenAsync(ct);
        SqliteTransaction tx=(SqliteTransaction)await connection.BeginTransactionAsync(ct);
        bool committing=false;long count=0;
        try
        {
            await using var command=connection.CreateCommand();command.Transaction=tx;command.CommandTimeout=0;
            command.CommandText=$"INSERT INTO {Qualified(table)} ({string.Join(", ",columns.Select(Quote))}) VALUES ({string.Join(", ",columns.Select((_,i)=>"@v"+i))});";
            for(int i=0;i<columns.Count;i++){var p=command.CreateParameter();p.ParameterName="@v"+i;command.Parameters.Add(p);}
            await foreach(var row in rows.WithCancellation(ct))
            {
                if(row.Length!=columns.Count)throw new InvalidOperationException("导入行与字段映射数量不一致。");
                for(int i=0;i<row.Length;i++)command.Parameters[i].Value=DataValues.ForColumn(row[i],known[columns[i]],DatabaseKind.SQLite)??DBNull.Value;
                await command.ExecuteNonQueryAsync(ct);count++;if(count%200==0)progress?.Report(new(count,"写入中（事务未提交）"));
            }
            ct.ThrowIfCancellationRequested();committing=true;await tx.CommitAsync(CancellationToken.None);progress?.Report(new(count,"写入已提交"));return count;
        }
        catch(Exception ex)
        {
            bool failed=false;try{await tx.RollbackAsync(CancellationToken.None);}catch{failed=true;}
            if(committing||failed)throw new EditCommitUncertainException("批量写入结果未知，请核对目标表，禁止直接重复导入。",ex);
            throw Translate(ex,false);
        }
        finally{try{await tx.DisposeAsync();}catch{}}
    }

    private async Task<QueryResult> Metadata(string sql,CancellationToken ct,params (string Name,string Value)[] values)
    {
        var conn=await OpenAsync(ct);
        await using var command=conn.CreateCommand();command.CommandText=sql;
        foreach(var (name,value) in values){var p=command.CreateParameter();p.ParameterName=name;p.Value=value;command.Parameters.Add(p);}
        await using var reader=await command.ExecuteReaderAsync(ct);
        var rows=new List<object?[]>();
        while(await reader.ReadAsync(ct)){var row=new object[reader.FieldCount];reader.GetValues(row);rows.Add(row);}
        return new([],rows,0,false);
    }

    public async Task ExecuteScriptAsync(string sql,CancellationToken ct)
    {
        if(profile.ReadOnly)throw new InvalidOperationException("当前连接为只读模式，禁止执行结构变更。");
        var statements=SplitSqliteStatements(sql);
        var beginIndex=statements.FindIndex(s=>FirstKeyword(s).Equals("BEGIN",StringComparison.OrdinalIgnoreCase));
        if(beginIndex<0)
        {
            foreach(var statement in statements)
            {
                if(FirstKeyword(statement).Length==0)continue;
                await ExecuteNonQueryAsync(statement,ct);
            }
            return;
        }
        var commitIndex=statements.FindIndex(beginIndex+1,s=>FirstKeyword(s) is "COMMIT" or "END");
        if(commitIndex<0)throw new InvalidOperationException("SQLite 事务脚本缺少 COMMIT。");
        bool previousForeignKeys=profile.ForeignKeys;
        foreach(var statement in statements.Take(beginIndex))
            if(FirstKeyword(statement).Length>0)await ExecuteNonQueryAsync(statement,ct);
        var conn=await OpenAsync(ct);
        SqliteTransaction tx=(SqliteTransaction)await conn.BeginTransactionAsync(ct);
        bool commitStarted=false;
        try
        {
            for(int i=beginIndex+1;i<commitIndex;i++)
            {
                var statement=statements[i];
                if(FirstKeyword(statement).Length==0)continue;
                await using var command=conn.CreateCommand();
                command.Transaction=tx;command.CommandText=statement;command.CommandTimeout=0;
                await command.ExecuteNonQueryAsync(ct);
            }
            await using(var check=conn.CreateCommand())
            {
                check.Transaction=tx;check.CommandText="PRAGMA foreign_key_check;";
                await using var reader=await check.ExecuteReaderAsync(ct);
                if(await reader.ReadAsync(ct))throw new InvalidOperationException("重建后的数据未通过外键检查，已回滚。");
            }
            ct.ThrowIfCancellationRequested();
            commitStarted=true;
            await tx.CommitAsync(CancellationToken.None);
        }
        catch(Exception ex)
        {
            bool rollbackFailed=false;try{await tx.RollbackAsync(CancellationToken.None);}catch{rollbackFailed=true;}
            if(commitStarted||rollbackFailed)throw new EditCommitUncertainException("SQLite 结构变更提交结果无法确认，请核对表结构。",ex);
            throw Translate(ex,false);
        }
        finally
        {
            try{await tx.DisposeAsync();}catch{}
            try
            {
                await using var restore=conn.CreateCommand();
                restore.CommandText="PRAGMA legacy_alter_table = OFF; PRAGMA foreign_keys = "+(previousForeignKeys?"ON":"OFF")+";";
                await restore.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch{}
        }
        foreach(var statement in statements.Skip(commitIndex+1))
            if(FirstKeyword(statement).Length>0)await ExecuteNonQueryAsync(statement,ct);
    }

    private static readonly System.Text.RegularExpressions.Regex TriggerStartPattern=new(@"^\s*(?:(?:--[^\r\n]*(?:\r?\n|$))|(?:/\*.*?\*/)|\s)*CREATE\s+(?:(?:TEMP|TEMPORARY)\s+)?TRIGGER\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Singleline|System.Text.RegularExpressions.RegexOptions.Compiled);

    private static List<string> SplitSqliteStatements(string sql)
    {
        var result=new List<string>();var current=new System.Text.StringBuilder();
        int i=0;bool trigger=false,inBody=false,pendingEnd=false;int caseDepth=0;
        void Emit(){var text=current.ToString().Trim();current.Clear();if(text.Length>0)result.Add(text);trigger=false;inBody=false;pendingEnd=false;caseDepth=0;}
        while(i<sql.Length)
        {
            char c=sql[i];char next=i+1<sql.Length?sql[i+1]:'\0';
            if(c=='\''||c=='"'||c=='`'||c=='[')
            {
                char close=c=='['?']':c;
                current.Append(c);i++;
                while(i<sql.Length)
                {
                    current.Append(sql[i]);
                    if(sql[i]==close)
                    {
                        if(close!=']'&&i+1<sql.Length&&sql[i+1]==close){current.Append(sql[i+1]);i+=2;continue;}
                        i++;break;
                    }
                    i++;
                }
                continue;
            }
            if(c=='-'&&next=='-')
            {
                while(i<sql.Length){current.Append(sql[i]);if(sql[i]=='\n'){i++;break;}i++;}
                continue;
            }
            if(c=='/'&&next=='*')
            {
                current.Append("/*");i+=2;
                while(i+1<sql.Length&&!(sql[i]=='*'&&sql[i+1]=='/')){current.Append(sql[i]);i++;}
                if(i+1<sql.Length){current.Append("*/");i+=2;}
                else if(i<sql.Length){current.Append(sql[i]);i++;}
                continue;
            }
            if(char.IsLetter(c)||c=='_')
            {
                if(current.Length==0||current.ToString().Trim().Length==0)
                {
                    if(TriggerStartPattern.IsMatch(sql[i..]))trigger=true;
                }
                int start=i;i++;while(i<sql.Length&&(char.IsLetterOrDigit(sql[i])||sql[i] is '_' or '$'))i++;
                var word=sql[start..i];current.Append(word);
                if(trigger)
                {
                    var upper=word.ToUpperInvariant();
                    if(!inBody){if(upper=="BEGIN")inBody=true;}
                    else if(upper=="CASE")caseDepth++;
                    else if(upper=="END"){if(caseDepth>0)caseDepth--;else pendingEnd=true;}
                }
                continue;
            }
            if(c==';')
            {
                if(trigger && inBody && (!pendingEnd||caseDepth>0)){current.Append(c);i++;continue;}
                i++;Emit();continue;
            }
            current.Append(c);i++;
        }
        Emit();
        return result;
    }

    private async Task ExecuteNonQueryAsync(string sql,CancellationToken ct)
    {
        var conn=await OpenAsync(ct);
        try
        {
            await using var command=conn.CreateCommand();command.CommandText=sql;command.CommandTimeout=0;
            await command.ExecuteNonQueryAsync(ct);
        }
        catch(SqliteException ex){throw Translate(ex,profile.ReadOnly);}
    }

    private static string FirstKeyword(string sql)
    {
        int i=0;
        while(i<sql.Length)
        {
            if(char.IsWhiteSpace(sql[i])){i++;continue;}
            if(i+1<sql.Length && sql[i]=='-' && sql[i+1]=='-'){while(i<sql.Length && sql[i] is not ('\r' or '\n'))i++;continue;}
            if(i+1<sql.Length && sql[i]=='/' && sql[i+1]=='*'){var end=sql.IndexOf("*/",i+2,StringComparison.Ordinal);if(end<0)return "";i=end+2;continue;}
            break;
        }
        int start=i;
        while(i<sql.Length && (char.IsLetter(sql[i])||sql[i]=='_'))i++;
        return sql[start..i];
    }

    public async ValueTask DisposeAsync()
    {
        if(_connection is not null){await _connection.DisposeAsync();_connection=null;}
    }
}
