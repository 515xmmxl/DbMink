using System.Data.Common;
using System.Globalization;
using DbMink.Models;
using MySqlConnector;
using Npgsql;
using Microsoft.Data.SqlClient;
using DbMink.Services;

namespace DbMink.Providers;
public sealed partial class RelationalProvider(ConnectionProfile profile) : IDbProvider, IEditableDbProvider, ISchemaProvider, ILiteObjectProvider
{
    private DbConnection? _connection;
    public static void ClearPool(ConnectionProfile profile)
    {
        if(profile.Ssh.Enabled)return;
        if(profile.Kind==DatabaseKind.SQLite){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();return;}
        using var connection=new RelationalProvider(profile).CreateConnection();
        switch(connection){case MySqlConnection mysql:MySqlConnection.ClearPool(mysql);break;case NpgsqlConnection pg:NpgsqlConnection.ClearPool(pg);break;case SqlConnection sql:SqlConnection.ClearPool(sql);break;}
    }
    private DbConnection CreateConnection() => profile.Kind switch
        {
            DatabaseKind.MySQL => new MySqlConnection(new MySqlConnectionStringBuilder {
                Server = profile.Host, Port = (uint)profile.Port, Database = profile.Database,
                UserID = profile.Username, Password = profile.Password, ConnectionTimeout = (uint)profile.Timeout,
                MinimumPoolSize=(uint)profile.MinimumPoolSize,MaximumPoolSize=(uint)profile.MaximumPoolSize,Pooling=profile.UsePooling,
                AllowPublicKeyRetrieval = profile.AllowPublicKeyRetrieval, AllowUserVariables = true,
                SslMode = profile.Ssl ? MySqlSslMode.VerifyFull : MySqlSslMode.Disabled }.ConnectionString),
            DatabaseKind.PostgreSQL => new NpgsqlConnection(new NpgsqlConnectionStringBuilder {
                Host = profile.Host, Port = profile.Port, Database = string.IsNullOrWhiteSpace(profile.Database) ? "postgres" : profile.Database,
                Username = profile.Username, Password = profile.Password, Timeout = profile.Timeout,
                MinPoolSize=profile.MinimumPoolSize,MaxPoolSize=profile.MaximumPoolSize,Pooling=profile.UsePooling,
                SslMode = profile.Ssl ? Npgsql.SslMode.VerifyFull : Npgsql.SslMode.Disable }.ConnectionString),
            _ => new SqlConnection(new SqlConnectionStringBuilder {
                DataSource = $"{profile.Host},{profile.Port}", InitialCatalog = profile.Database,
                UserID = profile.IntegratedSecurity ? "" : profile.Username, Password = profile.IntegratedSecurity ? "" : profile.Password,
                IntegratedSecurity = profile.IntegratedSecurity, ConnectTimeout = profile.Timeout,
                MinPoolSize=profile.MinimumPoolSize,MaxPoolSize=profile.MaximumPoolSize,Pooling=profile.UsePooling,
                Encrypt = profile.Ssl, TrustServerCertificate = false }.ConnectionString)
        };
    private async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        if (_connection is not null) return _connection;
        var connection=CreateConnection();
        try
        {
            await connection.OpenAsync(ct);
            if(profile.Kind==DatabaseKind.PostgreSQL)
            {
                // 每次打开会话都显式设置 search_path，避免连接池复用导致旧命名空间残留
                await using var command=connection.CreateCommand();
                command.CommandText=string.IsNullOrWhiteSpace(profile.Schema)?"RESET search_path":"SET search_path TO "+Quote(profile.Schema);
                await command.ExecuteNonQueryAsync(ct);
            }
            _connection = connection; return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }
    public async Task<IReadOnlyList<string>> SchemasAsync(string database, CancellationToken ct)
    {
        if(profile.Kind!=DatabaseKind.PostgreSQL)return [];
        var rows=(await Metadata("SELECT nspname FROM pg_namespace WHERE nspname NOT LIKE 'pg_%' AND nspname <> 'information_schema' ORDER BY CASE WHEN nspname=current_schema() THEN 0 ELSE 1 END, nspname",ct)).Rows;
        return rows.Select(r=>Text(r[0])).ToArray();
    }
    public async Task TestAsync(CancellationToken ct) => await OpenAsync(ct);
    public string Quote(string name) => profile.Kind switch
    {
        DatabaseKind.MySQL => "`" + name.Replace("`", "``") + "`",
        DatabaseKind.SqlServer => "[" + name.Replace("]", "]]") + "]",
        _ => "\"" + name.Replace("\"", "\"\"") + "\""
    };
    public string Qualified(DbObject table) => profile.Kind == DatabaseKind.MySQL
        ? $"{Quote(table.Database)}.{Quote(table.Name)}" : string.IsNullOrEmpty(table.Schema) ? Quote(table.Name) : $"{Quote(table.Schema)}.{Quote(table.Name)}";
    public string PageSql(DbObject table, string filter, int page, int size)=>PageSql(table,"*",filter,page,size);
    private string PageSql(DbObject table,string select,string filter,int page,int size,string orderBy="",bool probeNext=false)
    {
        if (page < 0 || size is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(size));
        // Ask for one extra row without changing the offset stride.
        int fetch=probeNext?size+1:size;
        var target=profile.Kind==DatabaseKind.MySQL&&profile.Database==table.Database?Quote(table.Name):Qualified(table);
        var sql = $"SELECT {select} FROM {target}" + (string.IsNullOrWhiteSpace(filter) ? "" : " WHERE " + filter);
        if(orderBy.Length>0)sql+=" ORDER BY "+orderBy;
        else if(profile.Kind==DatabaseKind.SqlServer)sql+=" ORDER BY (SELECT NULL)";
        return profile.Kind switch {
            DatabaseKind.MySQL => $"{sql} LIMIT {fetch} OFFSET {(long)page * size};",
            DatabaseKind.PostgreSQL => $"{sql} OFFSET {(long)page * size} ROWS FETCH NEXT {fetch} ROWS ONLY;",
            _ => $"{sql} OFFSET {(long)page * size} ROWS FETCH NEXT {fetch} ROWS ONLY;" };
    }
    public BrowseQuery BuildBrowse(DbObject table,IReadOnlyList<ColumnInfo> columns,string filter,int page,int size,BrowseSort? sort=null,bool probeNext=false)
    {
        var previews=LargeColumns.PreviewIndexes(columns,profile.Kind);
        var order=new List<string>();
        if(sort is not null){
            var column=columns.FirstOrDefault(c=>c.Name==sort.Column)??throw new ArgumentException("排序字段不存在，请重新打开表。");
            // Qualify the source column so ORDER BY never compares truncated preview aliases.
            order.Add(Quote(table.Name)+"."+Quote(column.Name)+(sort.Descending?" DESC":" ASC"));
        }
        order.AddRange(columns.Where(c=>c.PrimaryKey && c.Name!=sort?.Column).Select(c=>Quote(c.Name)));
        string orderBy=string.Join(", ",order);
        if(previews.Count==0)return new(PageSql(table,"*",filter,page,size,orderBy,probeNext),previews);
        var previewSet=previews.ToHashSet();
        var select=string.Join(", ",columns.Select((column,index)=>previewSet.Contains(index)?PreviewExpression(column,LargeColumns.PreviewLength)+" AS "+Quote(column.Name):Quote(column.Name)));
        return new(PageSql(table,select,filter,page,size,orderBy,probeNext),previews);
    }
    private string PreviewExpression(ColumnInfo column,int length)
    {
        var name=Quote(column.Name);var type=column.Type.ToLowerInvariant();
        return profile.Kind switch{
            DatabaseKind.MySQL=>$"LEFT({name}, {length})",
            DatabaseKind.PostgreSQL=>type=="bytea"?$"SUBSTRING({name} FROM 1 FOR {length})":$"LEFT(CAST({name} AS TEXT), {length})",
            _=>type.Contains("binary")||type.StartsWith("image")?$"SUBSTRING({name}, 1, {length})":$"LEFT(CONVERT(NVARCHAR(MAX), {name}), {length})"
        };
    }
    public Task<QueryResult> QueryAsync(string sql, int limit, CancellationToken ct)=>RunQueryAsync(sql,[],limit,ct);
    private static string[] ColumnTypeNames(DbDataReader reader)
    {
        var names=new string[reader.FieldCount];
        for(int i=0;i<names.Length;i++)
        {
            try{names[i]=reader.GetDataTypeName(i)??"";}
            catch{names[i]="";}
        }
        return names;
    }
    private async Task<QueryResult> RunQueryAsync(string sql,IReadOnlyList<(string Name,object? Value)> parameters,int limit,CancellationToken ct)
    {
        var conn = await OpenAsync(ct);
        try
        {
            await using var cmd = conn.CreateCommand(); cmd.CommandText = sql; cmd.CommandTimeout = 0;
            foreach(var (name,value) in parameters){var parameter=cmd.CreateParameter();parameter.ParameterName=name;parameter.Value=value??DBNull.Value;cmd.Parameters.Add(parameter);}
            await using var reader = await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, ct);
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            var types = Enumerable.Range(0, reader.FieldCount).Select(reader.GetFieldType).ToArray();
            var rows = new List<object?[]>(); bool truncated = false;
            while (await reader.ReadAsync(ct))
            {
                if (rows.Count >= limit) { truncated = true; break; }
                var row = new object?[reader.FieldCount];
                for (int i = 0; i < row.Length; i++) row[i] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            return new(columns, rows, reader.RecordsAffected, truncated,types,null,ColumnTypeNames(reader));
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // SQL Server can leave a connection unusable after ATTENTION/cancel.
            // Drop it so the next operation opens a clean session.
            var stale = _connection;
            _connection = null;
            if (stale is not null) { try { await stale.DisposeAsync(); } catch { } }
            throw new OperationCanceledException(ct);
        }
    }
    public async Task<object?[]> ReadValuesAsync(DbObject table,IReadOnlyList<ColumnInfo> columns,IReadOnlyList<ColumnInfo> keyColumns,IReadOnlyList<object?> keyValues,CancellationToken ct)
    {
        if(columns.Count==0)return [];
        if(keyColumns.Count==0)throw new InvalidOperationException("该对象没有主键，无法按行读取完整内容。");
        if(keyValues.Count!=keyColumns.Count)throw new ArgumentException("主键值数量与主键字段不一致。",nameof(keyValues));
        var parameters=keyColumns.Select((column,index)=>("@k"+index,keyValues[index] is null or DBNull ? (object?)DBNull.Value : keyValues[index])).ToArray();
        var sql=$"SELECT {string.Join(", ",columns.Select(column=>Quote(column.Name)))} FROM {Qualified(table)} WHERE {string.Join(" AND ",keyColumns.Select((column,index)=>Quote(column.Name)+" = @k"+index))}";
        var result=await RunQueryAsync(sql,parameters,1,ct);
        if(result.Rows.Count==0)throw new InvalidOperationException("该行已不存在或主键已变化，请刷新后重试。");
        return result.Rows[0];
    }
    private async Task<QueryResult> Metadata(string sql, CancellationToken ct, params (string, string)[] values)
    {
        var conn = await OpenAsync(ct); await using var cmd = conn.CreateCommand(); cmd.CommandText = sql;
        foreach (var (name, value) in values) { var p = cmd.CreateParameter(); p.ParameterName = name; p.Value = value; cmd.Parameters.Add(p); }
        await using var reader = await cmd.ExecuteReaderAsync(ct); var rows = new List<object?[]>();
        while (await reader.ReadAsync(ct)) { var row = new object[reader.FieldCount]; reader.GetValues(row); rows.Add(row); }
        return new([], rows, 0, false);
    }
    private static string Text(object? x) => x is null or DBNull ? "" : Convert.ToString(x, CultureInfo.InvariantCulture) ?? "";
    public async Task<IReadOnlyList<string>> DatabasesAsync(CancellationToken ct)
    {
        var sql = profile.Kind switch { DatabaseKind.MySQL => "SHOW DATABASES", DatabaseKind.PostgreSQL => "SELECT datname FROM pg_database WHERE datallowconn AND NOT datistemplate ORDER BY datname", _ => "SELECT name FROM sys.databases WHERE state=0 ORDER BY name" };
        return (await Metadata(sql, ct)).Rows.Select(r => Text(r[0])).ToArray();
    }
    public async Task<IReadOnlyList<DbObject>> ObjectsAsync(string database, CancellationToken ct)
    {
        var conn = await OpenAsync(ct);
        if (profile.Kind == DatabaseKind.SqlServer) await conn.ChangeDatabaseAsync(database, ct);
        var sql = profile.Kind switch {
            DatabaseKind.MySQL => "SELECT '',TABLE_NAME,CASE WHEN TABLE_TYPE='VIEW' THEN '视图' ELSE '表' END FROM information_schema.TABLES WHERE TABLE_SCHEMA=@db UNION ALL SELECT '',ROUTINE_NAME,CASE WHEN ROUTINE_TYPE='PROCEDURE' THEN '存储过程' ELSE '函数' END FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA=@db UNION ALL SELECT '',TRIGGER_NAME,'触发器' FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=@db ORDER BY 2",
            DatabaseKind.PostgreSQL => "SELECT table_schema,table_name,CASE WHEN table_type='VIEW' THEN '视图' ELSE '表' END,'' FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema') UNION ALL SELECT n.nspname,p.proname,CASE WHEN p.prokind='p' THEN '存储过程' ELSE '函数' END,pg_get_function_identity_arguments(p.oid) FROM pg_proc p JOIN pg_namespace n ON p.pronamespace=n.oid WHERE n.nspname NOT IN ('pg_catalog','information_schema') AND p.prokind IN ('f','p') UNION ALL SELECT sequence_schema,sequence_name,'序列','' FROM information_schema.sequences ORDER BY 1,2",
            _ => "SELECT s.name,o.name,CASE o.type WHEN 'U' THEN N'表' WHEN 'V' THEN N'视图' WHEN 'P' THEN N'存储过程' ELSE N'函数' END FROM sys.objects o JOIN sys.schemas s ON o.schema_id=s.schema_id WHERE o.type IN ('U','V','P','FN','TF','IF') AND o.is_ms_shipped=0 ORDER BY s.name,o.name" };
        return (await Metadata(sql, ct, ("@db", database))).Rows.Select(r => new DbObject(database, Text(r[0]), Text(r[1]), Text(r[2]),r.Length>3?Text(r[3]):"")).ToArray();
    }
    // 表列表只关心表/视图，跳过存储过程、函数与触发器，避免在大库上读取冗余元数据
    public async Task<IReadOnlyList<DbObject>> ObjectsLiteAsync(string database, CancellationToken ct)
    {
        var conn = await OpenAsync(ct);
        if (profile.Kind == DatabaseKind.SqlServer) await conn.ChangeDatabaseAsync(database, ct);
        var sql = profile.Kind switch {
            DatabaseKind.MySQL => "SELECT '',TABLE_NAME,CASE WHEN TABLE_TYPE='VIEW' THEN '视图' ELSE '表' END FROM information_schema.TABLES WHERE TABLE_SCHEMA=@db ORDER BY 2",
            DatabaseKind.PostgreSQL => "SELECT table_schema,table_name,CASE WHEN table_type='VIEW' THEN '视图' ELSE '表' END FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema') ORDER BY 1,2",
            _ => "SELECT s.name,o.name,CASE o.type WHEN 'U' THEN N'表' WHEN 'V' THEN N'视图' END FROM sys.objects o JOIN sys.schemas s ON o.schema_id=s.schema_id WHERE o.type IN ('U','V') AND o.is_ms_shipped=0 ORDER BY s.name,o.name" };
        return (await Metadata(sql, ct, ("@db", database))).Rows.Select(r => new DbObject(database, Text(r[0]), Text(r[1]), Text(r[2]))).ToArray();
    }
    public async Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(DbObject table, CancellationToken ct)
    {
        var conn = await OpenAsync(ct);
        if (profile.Kind == DatabaseKind.SqlServer) await conn.ChangeDatabaseAsync(table.Database, ct);
        var sql = profile.Kind switch {
            DatabaseKind.MySQL => "SELECT COLUMN_NAME,COLUMN_TYPE,IS_NULLABLE,COLUMN_KEY,COLUMN_DEFAULT,COLUMN_COMMENT,COLLATION_NAME,EXTRA FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=@db AND TABLE_NAME=@table ORDER BY ORDINAL_POSITION",
            DatabaseKind.PostgreSQL => "SELECT a.attname,pg_catalog.format_type(a.atttypid,a.atttypmod),CASE WHEN a.attnotnull THEN 'NO' ELSE 'YES' END,CASE WHEN EXISTS(SELECT 1 FROM pg_index i WHERE i.indrelid=c.oid AND i.indisprimary AND a.attnum=ANY(i.indkey)) THEN 'PRI' ELSE '' END,pg_get_expr(d.adbin,d.adrelid),col_description(c.oid,a.attnum) FROM pg_attribute a JOIN pg_class c ON a.attrelid=c.oid JOIN pg_namespace n ON c.relnamespace=n.oid LEFT JOIN pg_attrdef d ON a.attrelid=d.adrelid AND a.attnum=d.adnum WHERE n.nspname=@schema AND c.relname=@table AND a.attnum>0 AND NOT a.attisdropped ORDER BY a.attnum",
            _ => "SELECT c.name,t.name+CASE WHEN t.name IN ('varchar','char','varbinary','binary','nvarchar','nchar') THEN '('+CASE WHEN c.max_length=-1 THEN 'max' ELSE CONVERT(varchar(10),CASE WHEN t.name IN ('nvarchar','nchar') THEN c.max_length/2 ELSE c.max_length END) END+')' WHEN t.name IN ('decimal','numeric') THEN '('+CONVERT(varchar(10),c.precision)+','+CONVERT(varchar(10),c.scale)+')' ELSE '' END,CASE WHEN c.is_nullable=1 THEN 'YES' ELSE 'NO' END,CASE WHEN EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON i.object_id=ic.object_id AND i.index_id=ic.index_id WHERE i.object_id=o.object_id AND i.is_primary_key=1 AND ic.column_id=c.column_id) THEN 'PRI' ELSE '' END,dc.definition,CAST(ep.value AS nvarchar(4000)) FROM sys.columns c JOIN sys.objects o ON c.object_id=o.object_id JOIN sys.schemas s ON o.schema_id=s.schema_id JOIN sys.types t ON c.user_type_id=t.user_type_id LEFT JOIN sys.default_constraints dc ON c.default_object_id=dc.object_id LEFT JOIN sys.extended_properties ep ON ep.major_id=o.object_id AND ep.minor_id=c.column_id AND ep.name='MS_Description' WHERE s.name=@schema AND o.name=@table ORDER BY c.column_id" };
        var rows=await Metadata(sql, ct, ("@db", table.Database), ("@schema", table.Schema), ("@table", table.Name));
        var generatedSql=profile.Kind switch{
            DatabaseKind.MySQL=>"SELECT COLUMN_NAME,CASE WHEN EXTRA LIKE '%auto_increment%' THEN '1' ELSE '0' END,GENERATION_EXPRESSION,CASE WHEN EXTRA LIKE '%STORED GENERATED%' THEN '1' ELSE '0' END FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=@db AND TABLE_NAME=@table AND (EXTRA LIKE '%auto_increment%' OR EXTRA LIKE '%VIRTUAL GENERATED%' OR EXTRA LIKE '%STORED GENERATED%')",
            DatabaseKind.PostgreSQL=>"SELECT a.attname,CASE WHEN a.attidentity<>'' OR pg_get_expr(d.adbin,d.adrelid) LIKE 'nextval(%' THEN '1' ELSE '0' END,CASE WHEN a.attgenerated<>'' THEN pg_get_expr(d.adbin,d.adrelid) ELSE '' END,CASE WHEN a.attgenerated='s' THEN '1' ELSE '0' END FROM pg_attribute a JOIN pg_class c ON a.attrelid=c.oid JOIN pg_namespace n ON c.relnamespace=n.oid LEFT JOIN pg_attrdef d ON a.attrelid=d.adrelid AND a.attnum=d.adnum WHERE n.nspname=@schema AND c.relname=@table AND a.attnum>0 AND NOT a.attisdropped AND (a.attidentity<>'' OR a.attgenerated<>'' OR pg_get_expr(d.adbin,d.adrelid) LIKE 'nextval(%')",
            _=>"SELECT c.name,CASE WHEN c.is_identity=1 THEN '1' ELSE '0' END,cc.definition,CASE WHEN cc.is_persisted=1 THEN '1' ELSE '0' END FROM sys.columns c JOIN sys.objects o ON c.object_id=o.object_id JOIN sys.schemas s ON o.schema_id=s.schema_id JOIN sys.types t ON c.user_type_id=t.user_type_id LEFT JOIN sys.computed_columns cc ON c.object_id=cc.object_id AND c.column_id=cc.column_id WHERE s.name=@schema AND o.name=@table AND (c.is_identity=1 OR c.is_computed=1 OR t.name IN ('timestamp','rowversion'))"};
        var generated=(await Metadata(generatedSql,ct,("@db",table.Database),("@schema",table.Schema),("@table",table.Name))).Rows.ToDictionary(r=>Text(r[0]),StringComparer.Ordinal);
        // MariaDB returns SQL expressions (including quotes) for COLUMN_DEFAULT.
        bool rawDefaults=profile.Kind==DatabaseKind.MySQL && !conn.ServerVersion.Contains("MariaDB",StringComparison.OrdinalIgnoreCase);
        return rows.Rows.Select(r => {
            generated.TryGetValue(Text(r[0]),out var g);
            bool hasDefault=r[4] is not null and not DBNull;
            string type=Text(r[1]),value=Text(r[4]),collation=r.Length>6?Text(r[6]):"",extra=r.Length>7?Text(r[7]):"";
            // 生成列必须有生成表达式；SQL Server 的 timestamp/rowversion 虽无表达式也由服务器自动维护
            string generationExpression=g is {Length:>2}?Text(g[2]):"";
            bool isGeneratedColumn=generationExpression.Length>0
                || (profile.Kind==DatabaseKind.SqlServer && (type.Equals("timestamp",StringComparison.OrdinalIgnoreCase)||type.Equals("rowversion",StringComparison.OrdinalIgnoreCase)));
            // An implicit NULL reported by MariaDB must not follow a column into NOT NULL.
            // A literal string with that value is reported as 'NULL' (including the quotes).
            if(profile.Kind==DatabaseKind.MySQL && !rawDefaults && value=="NULL"){value="";hasDefault=false;}
            if(rawDefaults && hasDefault && !extra.Contains("DEFAULT_GENERATED",StringComparison.OrdinalIgnoreCase)
                && (collation.Length>0 || (type.StartsWith("date") || type.StartsWith("time")) && !value.StartsWith("CURRENT_TIMESTAMP",StringComparison.OrdinalIgnoreCase))){
                value=value.IndexOfAny(['\\','\0'])<0?"'"+value.Replace("'","''")+"'":DataValues.String(value,profile.Kind);
            }
            return new ColumnInfo(Text(r[0]),type,Text(r[2])=="YES",Text(r[3])=="PRI",value,Text(r[5]),
                IsGenerated:isGeneratedColumn,HasDefault:hasDefault,IsIdentity:g is {Length:>1}&&Text(g[1])=="1",
                GenerationExpression:generationExpression,Stored:g is {Length:>3}&&Text(g[3])=="1")
                {Collation=collation,Extra=extra};
        }).ToArray();
    }
    public async Task<IReadOnlyList<IndexInfo>> IndexesAsync(DbObject table, CancellationToken ct)
    {
        var sql = profile.Kind switch {
            DatabaseKind.MySQL => "SELECT INDEX_NAME,COLUMN_NAME,CASE WHEN INDEX_NAME='PRIMARY' THEN '主键' WHEN NON_UNIQUE=0 THEN '唯一' ELSE '普通' END FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=@db AND TABLE_NAME=@table ORDER BY INDEX_NAME,SEQ_IN_INDEX",
            DatabaseKind.PostgreSQL => "SELECT i.indexname,i.indexdef,CASE WHEN EXISTS(SELECT 1 FROM pg_constraint con JOIN pg_class ic ON con.conindid=ic.oid JOIN pg_namespace ns ON ic.relnamespace=ns.oid WHERE ic.relname=i.indexname AND ns.nspname=i.schemaname AND con.contype='p') THEN '主键' ELSE '索引定义' END FROM pg_indexes i WHERE i.schemaname=@schema AND i.tablename=@table",
            _ => "SELECT i.name,c.name,CASE WHEN i.is_primary_key=1 THEN '主键' WHEN i.is_unique=1 THEN '唯一' ELSE '普通' END FROM sys.indexes i JOIN sys.index_columns ic ON i.object_id=ic.object_id AND i.index_id=ic.index_id JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id JOIN sys.tables t ON t.object_id=i.object_id JOIN sys.schemas s ON t.schema_id=s.schema_id WHERE t.name=@table AND s.name=@schema ORDER BY i.name,ic.key_ordinal" };
        return (await Metadata(sql,ct,("@db",table.Database),("@schema",table.Schema),("@table",table.Name))).Rows.Select(r => new IndexInfo(Text(r[0]),Text(r[1]),Text(r[2]))).ToArray();
    }
    public async ValueTask DisposeAsync() { if (_connection is not null) await _connection.DisposeAsync(); }
    public async Task<int> ApplyChangesAsync(DbObject table,IReadOnlyList<RowChange> changes,CancellationToken ct)
    {
        var columns=await ColumnsAsync(table,ct);
        var commands=EditCommandBuilder.Build(this,profile.Kind,table,columns,changes);
        if(profile.Kind==DatabaseKind.MySQL){
            var engine=await Metadata("SELECT e.TRANSACTIONS FROM information_schema.TABLES t JOIN information_schema.ENGINES e ON t.ENGINE=e.ENGINE WHERE t.TABLE_SCHEMA=@db AND t.TABLE_NAME=@table",ct,("@db",table.Database),("@table",table.Name));
            if(engine.Rows.Count!=1 || Text(engine.Rows[0][0])!="YES")throw new InvalidOperationException("该 MySQL 表引擎不支持事务，禁止批量在线编辑。");
        }
        return await RelationalBatchWriter.ApplyAsync(await OpenAsync(ct),commands,ct);
    }
}
