using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using DbMink.Models;
using DbMink.Services;
using Npgsql;
using NpgsqlTypes;

namespace DbMink.Providers;

public sealed partial class RelationalProvider
{
    public async Task<IReadOnlyList<QueryResult>> ExplainAsync(string sql,CancellationToken ct)
    {
        if(profile.Kind!=DatabaseKind.SqlServer)return await QueryMultipleAsync("EXPLAIN "+sql,500,ct);
        await QueryAsync("SET SHOWPLAN_TEXT ON",1,ct);
        try{return await QueryMultipleAsync(sql,500,ct);}
        finally{await QueryAsync("SET SHOWPLAN_TEXT OFF",1,CancellationToken.None);}
    }
    public async Task<IReadOnlyList<QueryResult>> QueryMultipleAsync(string sql,int limit,CancellationToken ct)
    {
        var connection=await OpenAsync(ct);await using var command=connection.CreateCommand();command.CommandText=sql;command.CommandTimeout=0;
        await using var reader=await command.ExecuteReaderAsync(ct);var results=new List<QueryResult>();
        do{
            var columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetFieldType).ToArray();var columnTypes=ColumnTypeNames(reader);
            var rows=new List<object?[]>();bool truncated=false;
            while(await reader.ReadAsync(ct)){
                if(rows.Count>=limit){truncated=true;continue;}
                var values=new object?[reader.FieldCount];for(int i=0;i<values.Length;i++)values[i]=await reader.IsDBNullAsync(i,ct)?null:reader.GetValue(i);rows.Add(values);
            }
            results.Add(new(columns,rows,reader.RecordsAffected,truncated,types,null,columnTypes));
            if(results.Count>100)throw new InvalidOperationException("一次最多保留 100 个结果集，请拆分脚本。");
        }while(await reader.NextResultAsync(ct));
        return results;
    }
    public async IAsyncEnumerable<QueryResult> StreamAsync(string sql,int batchSize,[EnumeratorCancellation] CancellationToken ct)
    {
        if(batchSize is <1 or >10000)throw new ArgumentOutOfRangeException(nameof(batchSize));
        var connection=await OpenAsync(ct);await using var command=connection.CreateCommand();command.CommandText=sql;command.CommandTimeout=0;
        await using var reader=await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess,ct);
        var columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetFieldType).ToArray();var columnTypes=ColumnTypeNames(reader);var rows=new List<object?[]>();
        while(await reader.ReadAsync(ct)){
            var values=new object?[reader.FieldCount];for(int i=0;i<values.Length;i++)values[i]=await reader.IsDBNullAsync(i,ct)?null:reader.GetValue(i);rows.Add(values);
            if(rows.Count==batchSize){yield return new(columns,rows,0,false,types,null,columnTypes);rows=[];}
        }
        if(rows.Count>0 || reader.FieldCount>0)yield return new(columns,rows,0,false,types,null,columnTypes);
    }
    public async Task<long> InsertRowsAsync(DbObject table,IReadOnlyList<string> columns,IAsyncEnumerable<object?[]> rows,IProgress<TransferProgress>? progress,CancellationToken ct)
    {
        if(table.Kind!="表")throw new InvalidOperationException("批量写入仅支持普通表。");
        var metadata=await ColumnsAsync(table,ct);var known=metadata.ToDictionary(c=>c.Name,StringComparer.Ordinal);
        if(columns.Count==0 || columns.Distinct(StringComparer.Ordinal).Count()!=columns.Count || columns.Any(n=>!known.TryGetValue(n,out var col)||col.IsGenerated||(col.IsIdentity&&profile.Kind!=DatabaseKind.SQLite)))throw new InvalidOperationException("映射字段重复、无效或包含生成字段。");
        if(profile.Kind==DatabaseKind.MySQL){
            var engine=await Metadata("SELECT e.TRANSACTIONS FROM information_schema.TABLES t JOIN information_schema.ENGINES e ON t.ENGINE=e.ENGINE WHERE t.TABLE_SCHEMA=@db AND t.TABLE_NAME=@table",ct,("@db",table.Database),("@table",table.Name));
            if(engine.Rows.Count!=1 || Text(engine.Rows[0][0])!="YES")throw new InvalidOperationException("批量写入要求支持事务的表引擎。");
        }
        var connection=await OpenAsync(ct);var tx=await connection.BeginTransactionAsync(ct);bool committing=false;long count=0;
        try{
            await using var command=connection.CreateCommand();command.Transaction=tx;command.CommandTimeout=30;
            command.CommandText=$"INSERT INTO {Qualified(table)} ({string.Join(", ",columns.Select(Quote))}) VALUES ({string.Join(", ",columns.Select((_,i)=>"@v"+i))});";
            for(int i=0;i<columns.Count;i++){var p=command.CreateParameter();p.ParameterName="@v"+i;command.Parameters.Add(p);}
            await foreach(var row in rows.WithCancellation(ct)){
                if(row.Length!=columns.Count)throw new InvalidOperationException("导入行与字段映射数量不一致。");
                for(int i=0;i<row.Length;i++){
                    var value=DataValues.ForColumn(row[i],known[columns[i]],profile.Kind);var p=command.Parameters[i];p.Value=value??DBNull.Value;
                    if(p is NpgsqlParameter np){np.ResetDbType();if(value is string)np.NpgsqlDbType=NpgsqlDbType.Unknown;}
                }
                await command.ExecuteNonQueryAsync(ct);count++;if(count%200==0)progress?.Report(new(count,"写入中（事务未提交）"));
            }
            ct.ThrowIfCancellationRequested();committing=true;await tx.CommitAsync(CancellationToken.None);progress?.Report(new(count,"写入已提交"));return count;
        }catch(Exception ex){bool failed=false;try{await tx.RollbackAsync(CancellationToken.None);}catch{failed=true;}
            if(committing||failed)throw new EditCommitUncertainException("批量写入结果未知，请核对目标表，禁止直接重复导入。",ex);throw;
        }finally{try{await tx.DisposeAsync();}catch{}}
    }
    public async Task<string> DefinitionAsync(DbObject obj,CancellationToken ct)
    {
        if(profile.Kind==DatabaseKind.MySQL){
            var kind=obj.Kind switch{"视图"=>"VIEW","存储过程"=>"PROCEDURE","函数"=>"FUNCTION","触发器"=>"TRIGGER",_=>"TABLE"};
            var result=await QueryAsync($"SHOW CREATE {kind} {Qualified(obj)}",1,ct);
            int index=result.Columns.ToList().FindIndex(c=>c.StartsWith("Create ",StringComparison.OrdinalIgnoreCase)||c=="SQL Original Statement");
            if(result.Rows.Count>0 && index>=0)return Text(result.Rows[0][index]);
        }
        if(profile.Kind==DatabaseKind.SqlServer && obj.Kind!="表"){
            var result=await Metadata("SELECT OBJECT_DEFINITION(OBJECT_ID(@name))",ct,("@name",Qualified(obj)));return result.Rows.Count>0?Text(result.Rows[0][0]):"";
        }
        if(profile.Kind==DatabaseKind.PostgreSQL && obj.Kind is "函数" or "存储过程"){
            var result=await Metadata("SELECT pg_get_functiondef(p.oid) FROM pg_proc p JOIN pg_namespace n ON p.pronamespace=n.oid WHERE n.nspname=@schema AND p.proname=@name AND pg_get_function_identity_arguments(p.oid)=@args",ct,("@schema",obj.Schema),("@name",obj.Name),("@args",obj.Signature));
            return string.Join(";\n",result.Rows.Select(r=>Text(r[0])));
        }
        if(profile.Kind==DatabaseKind.PostgreSQL&&obj.Kind=="序列"){
            var result=await Metadata("SELECT data_type::text,start_value,min_value,max_value,increment_by,cycle,cache_size FROM pg_sequences WHERE schemaname=@schema AND sequencename=@name",ct,("@schema",obj.Schema),("@name",obj.Name));
            if(result.Rows.Count!=1)throw new InvalidOperationException("无法读取序列定义。");var r=result.Rows[0];
            return $"CREATE SEQUENCE {Qualified(obj)} AS {SchemaTools.ValidType(Text(r[0]))} START WITH {Text(r[1])} MINVALUE {Text(r[2])} MAXVALUE {Text(r[3])} INCREMENT BY {Text(r[4])} {(Text(r[5]).Equals("True",StringComparison.OrdinalIgnoreCase)?"CYCLE":"NO CYCLE")} CACHE {Text(r[6])};";
        }
        if(profile.Kind==DatabaseKind.PostgreSQL && obj.Kind=="视图"){
            var result=await Metadata("SELECT pg_get_viewdef(c.oid,true) FROM pg_class c JOIN pg_namespace n ON c.relnamespace=n.oid WHERE n.nspname=@schema AND c.relname=@name",ct,("@schema",obj.Schema),("@name",obj.Name));
            return $"CREATE VIEW {Qualified(obj)} AS\n"+(result.Rows.Count>0?Text(result.Rows[0][0]):"");
        }
        var columns=await ColumnsAsync(obj,ct);var fks=await ForeignKeysAsync(obj.Database,ct);
        return SchemaTools.CreateTable(this,profile.Kind,obj,columns)+"\n"+string.Join("\n",fks.Where(f=>f.Schema==obj.Schema&&f.Table==obj.Name).GroupBy(f=>f.Name).Select(g=>SchemaTools.ForeignKeySql(this,obj,g.ToArray())));
    }
    public async Task<IReadOnlyList<ForeignKeyInfo>> ForeignKeysAsync(string database,CancellationToken ct)
    {
        var connection=await OpenAsync(ct);if(profile.Kind==DatabaseKind.SqlServer)await connection.ChangeDatabaseAsync(database,ct);
        var sql=profile.Kind switch{
            DatabaseKind.MySQL=>"SELECT k.CONSTRAINT_NAME,k.TABLE_SCHEMA,k.TABLE_NAME,k.COLUMN_NAME,k.REFERENCED_TABLE_SCHEMA,k.REFERENCED_TABLE_NAME,k.REFERENCED_COLUMN_NAME,r.DELETE_RULE,r.UPDATE_RULE FROM information_schema.KEY_COLUMN_USAGE k JOIN information_schema.REFERENTIAL_CONSTRAINTS r ON r.CONSTRAINT_SCHEMA=k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME=k.CONSTRAINT_NAME AND r.TABLE_NAME=k.TABLE_NAME WHERE k.TABLE_SCHEMA=@db AND k.REFERENCED_TABLE_NAME IS NOT NULL ORDER BY k.CONSTRAINT_NAME,k.ORDINAL_POSITION",
            DatabaseKind.PostgreSQL=>"SELECT con.conname,ns.nspname,c.relname,a.attname,rns.nspname,rc.relname,ra.attname,CASE con.confdeltype WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT' WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT' END,CASE con.confupdtype WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT' WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT' END,con.condeferrable,con.condeferred FROM pg_constraint con JOIN pg_class c ON con.conrelid=c.oid JOIN pg_namespace ns ON c.relnamespace=ns.oid JOIN pg_class rc ON con.confrelid=rc.oid JOIN pg_namespace rns ON rc.relnamespace=rns.oid JOIN LATERAL unnest(con.conkey,con.confkey) WITH ORDINALITY AS k(att,refatt,ord) ON true JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum=k.att JOIN pg_attribute ra ON ra.attrelid=rc.oid AND ra.attnum=k.refatt WHERE con.contype='f' ORDER BY con.conname,k.ord",
            _=>"SELECT fk.name,s.name,t.name,c.name,rs.name,rt.name,rc.name,REPLACE(fk.delete_referential_action_desc,'_',' '),REPLACE(fk.update_referential_action_desc,'_',' ') FROM sys.foreign_keys fk JOIN sys.foreign_key_columns f ON fk.object_id=f.constraint_object_id JOIN sys.tables t ON f.parent_object_id=t.object_id JOIN sys.schemas s ON t.schema_id=s.schema_id JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=f.parent_column_id JOIN sys.tables rt ON f.referenced_object_id=rt.object_id JOIN sys.schemas rs ON rt.schema_id=rs.schema_id JOIN sys.columns rc ON rc.object_id=rt.object_id AND rc.column_id=f.referenced_column_id ORDER BY fk.name,f.constraint_column_id"};
        return (await Metadata(sql,ct,("@db",database))).Rows.Select(r=>new ForeignKeyInfo(Text(r[0]),Text(r[1]),Text(r[2]),Text(r[3]),Text(r[4]),Text(r[5]),Text(r[6]),r.Length>7?Text(r[7]):"NO ACTION",r.Length>8?Text(r[8]):"NO ACTION",r.Length>9&&r[9] is true,r.Length>10&&r[10] is true)).ToArray();
    }

    public async Task<TableInfo> TableInfoAsync(DbObject table,CancellationToken ct)
    {
        if(profile.Kind==DatabaseKind.MySQL)return await MySqlTableInfoAsync(table,ct);
        if(profile.Kind==DatabaseKind.PostgreSQL)return await PostgreSqlTableInfoAsync(table,ct);
        return await SqlServerTableInfoAsync(table,ct);
    }

    private static void AddTableInfo(List<TableInfoEntry> entries,string label,object? value)
    {
        if(value is null or DBNull)return;
        var text=Text(value).Trim();
        if(text.Length>0)entries.Add(new(label,text));
    }

    private static long? TableInfoInt64(object? value)
    {
        if(value is null or DBNull)return null;
        try{return Convert.ToInt64(value,CultureInfo.InvariantCulture);}
        catch{return null;}
    }

    private async Task<TableInfo> MySqlTableInfoAsync(DbObject table,CancellationToken ct)
    {
        var result=await Metadata("SELECT TABLE_TYPE,ENGINE,TABLE_ROWS,AUTO_INCREMENT,ROW_FORMAT,CREATE_TIME,UPDATE_TIME,CHECK_TIME,DATA_LENGTH,INDEX_LENGTH,MAX_DATA_LENGTH,DATA_FREE,TABLE_COLLATION,TABLE_COMMENT FROM information_schema.TABLES WHERE TABLE_SCHEMA=@db AND TABLE_NAME=@table",ct,("@db",table.Database),("@table",table.Name));
        if(result.Rows.Count==0)throw new InvalidOperationException("未找到表信息，可能缺少元数据访问权限。");
        var r=result.Rows[0];
        var entries=new List<TableInfoEntry>();
        AddTableInfo(entries,"对象类型",Text(r[0]) switch{"BASE TABLE"=>"表","VIEW"=>"视图","SYSTEM VIEW"=>"系统视图",var kind=>kind.Length>0?kind:null});
        if(r[2] is not null and not DBNull)entries.Add(new("行数（估算）",TableInfoFormat.Count(r[2])));
        AddTableInfo(entries,"引擎",r[1]);
        if(r[3] is not null and not DBNull)entries.Add(new("自动递增",TableInfoFormat.Count(r[3])));
        AddTableInfo(entries,"行格式",r[4]);
        AddTableInfo(entries,"创建时间",r[5] is null or DBNull?null:TableInfoFormat.Time(r[5]));
        AddTableInfo(entries,"修改时间",r[6] is null or DBNull?null:TableInfoFormat.Time(r[6]));
        AddTableInfo(entries,"检查时间",r[7] is null or DBNull?null:TableInfoFormat.Time(r[7]));
        AddTableInfo(entries,"数据长度",r[8] is null or DBNull?null:TableInfoFormat.Bytes(r[8]));
        AddTableInfo(entries,"索引长度",r[9] is null or DBNull?null:TableInfoFormat.Bytes(r[9]));
        AddTableInfo(entries,"最大数据长度",r[10] is null or DBNull?null:TableInfoFormat.Bytes(r[10]));
        AddTableInfo(entries,"数据可用空间",r[11] is null or DBNull?null:TableInfoFormat.Bytes(r[11]));
        AddTableInfo(entries,"排序规则",r[12]);
        return new TableInfo(entries,Text(r[13]).Trim());
    }

    private async Task<TableInfo> PostgreSqlTableInfoAsync(DbObject table,CancellationToken ct)
    {
        var schema=string.IsNullOrWhiteSpace(table.Schema)?profile.Schema:table.Schema;
        const string sql="SELECT c.relkind,c.reltuples::bigint,CASE WHEN c.relkind IN ('r','m') THEN pg_total_relation_size(c.oid) END,CASE WHEN c.relkind IN ('r','m') THEN pg_relation_size(c.oid) END,CASE WHEN c.relkind IN ('r','m') THEN pg_indexes_size(c.oid) END,pg_get_userbyid(c.relowner),COALESCE(ts.spcname,'默认'),obj_description(c.oid,'pg_class'),s.last_analyze,s.last_autoanalyze,c.relpersistence FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace LEFT JOIN pg_tablespace ts ON ts.oid=c.reltablespace LEFT JOIN pg_stat_user_tables s ON s.relid=c.oid WHERE n.nspname=COALESCE(NULLIF(@schema,''),current_schema()) AND c.relname=@table AND c.relkind IN ('r','p','v','m','f')";
        var result=await Metadata(sql,ct,("@schema",schema??""),("@table",table.Name));
        if(result.Rows.Count==0)throw new InvalidOperationException("未找到表信息，可能缺少元数据访问权限。");
        var r=result.Rows[0];
        var entries=new List<TableInfoEntry>();
        string kind=Text(r[0]);
        AddTableInfo(entries,"对象类型",kind switch{"r"=>"表","p"=>"分区表","v"=>"视图","m"=>"物化视图","f"=>"外部表",_=>kind.Length>0?kind:null});
        if(kind is "r" or "p" or "m"){
            var rows=TableInfoInt64(r[1]);
            entries.Add(new("行数（估算）",rows>=0?TableInfoFormat.Count(rows):"—"));
        }
        if(r[2] is not null and not DBNull)entries.Add(new("总大小",TableInfoFormat.Bytes(r[2])));
        if(r[3] is not null and not DBNull)entries.Add(new("表大小",TableInfoFormat.Bytes(r[3])));
        if(r[4] is not null and not DBNull)entries.Add(new("索引大小",TableInfoFormat.Bytes(r[4])));
        AddTableInfo(entries,"所有者",r[5]);
        AddTableInfo(entries,"表空间",r[6]);
        AddTableInfo(entries,"持久化",Text(r[10]) switch{"p"=>"永久","u"=>"未记录（UNLOGGED）","t"=>"临时",_=>null});
        AddTableInfo(entries,"上次 ANALYZE",r[8] is null or DBNull?null:TableInfoFormat.Time(r[8]));
        AddTableInfo(entries,"上次自动 ANALYZE",r[9] is null or DBNull?null:TableInfoFormat.Time(r[9]));
        return new TableInfo(entries,Text(r[7]).Trim());
    }

    private async Task<TableInfo> SqlServerTableInfoAsync(DbObject table,CancellationToken ct)
    {
        var connection=await OpenAsync(ct);
        if(!string.IsNullOrWhiteSpace(table.Database))await connection.ChangeDatabaseAsync(table.Database,ct);
        const string sql="SELECT o.type_desc,o.create_date,o.modify_date,(SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id=o.object_id AND p.index_id IN (0,1)),(SELECT SUM(a.total_pages) FROM sys.partitions p JOIN sys.allocation_units a ON p.partition_id=a.container_id WHERE p.object_id=o.object_id),(SELECT SUM(a.used_pages) FROM sys.partitions p JOIN sys.allocation_units a ON p.partition_id=a.container_id WHERE p.object_id=o.object_id),(SELECT SUM(CASE WHEN p.index_id<=1 THEN a.data_pages ELSE 0 END) FROM sys.partitions p JOIN sys.allocation_units a ON p.partition_id=a.container_id WHERE p.object_id=o.object_id),CAST(ep.value AS nvarchar(4000)) FROM sys.objects o JOIN sys.schemas s ON o.schema_id=s.schema_id LEFT JOIN sys.extended_properties ep ON ep.major_id=o.object_id AND ep.minor_id=0 AND ep.name='MS_Description' WHERE s.name=COALESCE(NULLIF(@schema,''),'dbo') AND o.name=@table AND o.type IN ('U','V')";
        var result=await Metadata(sql,ct,("@schema",table.Schema??""),("@table",table.Name));
        if(result.Rows.Count==0)throw new InvalidOperationException("未找到表信息，可能缺少元数据访问权限。");
        var r=result.Rows[0];
        var entries=new List<TableInfoEntry>();
        AddTableInfo(entries,"对象类型",Text(r[0]) switch{"USER_TABLE"=>"表","VIEW"=>"视图",var kind=>kind.Length>0?kind:null});
        if(r[3] is not null and not DBNull)entries.Add(new("行数",TableInfoFormat.Count(r[3])));
        long? totalPages=TableInfoInt64(r[4]),usedPages=TableInfoInt64(r[5]),dataPages=TableInfoInt64(r[6]);
        long dataBytes=(dataPages??0)*8192L,totalBytes=(totalPages??0)*8192L,usedBytes=(usedPages??0)*8192L;
        if(dataPages is not null)entries.Add(new("数据大小",TableInfoFormat.Bytes(dataBytes)));
        if(usedPages is not null)entries.Add(new("索引大小",TableInfoFormat.Bytes(Math.Max(0,usedBytes-dataBytes))));
        if(totalPages is not null)entries.Add(new("总大小",TableInfoFormat.Bytes(totalBytes)));
        if(totalPages is not null&&usedPages is not null)entries.Add(new("未使用空间",TableInfoFormat.Bytes(Math.Max(0,totalBytes-usedBytes))));
        AddTableInfo(entries,"创建时间",r[1] is null or DBNull?null:TableInfoFormat.Time(r[1]));
        AddTableInfo(entries,"修改时间",r[2] is null or DBNull?null:TableInfoFormat.Time(r[2]));
        return new TableInfo(entries,Text(r[7]).Trim());
    }
}
