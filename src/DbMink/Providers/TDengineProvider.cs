using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DbMink.Models;

namespace DbMink.Providers;
// TDengine uses taosAdapter REST (default port 6041), independently of ADO.NET.
public sealed class TDengineProvider : IDbProvider,IPagedObjectProvider
{
    private const int PageLimitMax=500;
    private const int LiteObjectLimit=5000;
    // TDengine 3.3 pushes ORDER BY on information_schema down below LIMIT when the key is a bare
    // column, so pages/ranks drift; a CAST key keeps the global sort in front of LIMIT/OFFSET.
    private const string NameOrder="CAST(table_name AS VARCHAR(256))";
    private readonly ConnectionProfile _profile;
    private readonly HttpClient _http;
    public TDengineProvider(ConnectionProfile profile,HttpMessageHandler? handler=null)
    {
        _profile = profile;
        _http = (handler is null ? new HttpClient() : new HttpClient(handler)); _http.Timeout=Timeout.InfiniteTimeSpan;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{profile.Username}:{profile.Password}")));
    }
    public string Quote(string name) => "`" + name.Replace("`", "``") + "`";
    public string Qualified(DbObject table) => $"{Quote(table.Database)}.{Quote(table.Name)}";
    public string PageSql(DbObject table, string filter, int page, int size)=>PageSql(table,"*",filter,page,size);
    private string PageSql(DbObject table,string select,string filter,int page,int size,string orderBy="",bool probeNext=false)
    {
        if (page < 0 || size is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(size));
        // Ask for one extra row without changing the offset stride.
        int fetch=probeNext?size+1:size;
        return $"SELECT {select} FROM {(_profile.Database==table.Database?Quote(table.Name):Qualified(table))}" + (string.IsNullOrWhiteSpace(filter) ? "" : " WHERE " + filter) + (orderBy.Length==0?"":" ORDER BY "+orderBy) + $" LIMIT {fetch} OFFSET {(long)page * size};";
    }
    public BrowseQuery BuildBrowse(DbObject table,IReadOnlyList<ColumnInfo> columns,string filter,int page,int size,BrowseSort? sort=null,bool probeNext=false)
    {
        var previews=Services.LargeColumns.PreviewIndexes(columns,DatabaseKind.TDengine);
        string orderBy="";
        if(sort is not null){
            var column=columns.FirstOrDefault(c=>c.Name==sort.Column)??throw new ArgumentException("排序字段不存在，请重新打开表。");
            orderBy=Quote(column.Name)+(sort.Descending?" DESC":" ASC");
        }
        if(previews.Count==0)return new(PageSql(table,"*",filter,page,size,orderBy,probeNext),previews);
        var previewSet=previews.ToHashSet();
        var select=string.Join(", ",columns.Select((column,index)=>previewSet.Contains(index)?$"SUBSTR({Quote(column.Name)}, 1, {Services.LargeColumns.PreviewLength}) AS {Quote(column.Name)}":Quote(column.Name)));
        return new(PageSql(table,select,filter,page,size,orderBy,probeNext),previews);
    }
    public async Task TestAsync(CancellationToken ct) => await QueryAsync("SELECT SERVER_VERSION()", 1, ct);
    public async Task<QueryResult> QueryAsync(string sql, int limit, CancellationToken ct)
    {
        var builder = new UriBuilder(_profile.Ssl ? "https" : "http", _profile.Host, _profile.Port, "rest/sql" + (string.IsNullOrWhiteSpace(_profile.Database) ? "" : "/" + Uri.EscapeDataString(_profile.Database)));
        builder.Query = "tz=" + Uri.EscapeDataString(_profile.Timezone) + "&row_with_meta=true";
        using var request = new HttpRequestMessage(HttpMethod.Post, builder.Uri) { Content = new StringContent(sql, Encoding.UTF8, "text/plain") };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        // Hard transport cap prevents an unbounded REST response from exhausting memory.
        using var buffer = new MemoryStream(); var bytes = new byte[16384]; int count;
        while ((count = await stream.ReadAsync(bytes, ct)) > 0) { if (buffer.Length + count > 32 * 1024 * 1024) throw new InvalidOperationException("TDengine 响应超过 32 MB，请添加 LIMIT 或缩小时间范围。"); await buffer.WriteAsync(bytes.AsMemory(0,count),ct); }
        buffer.Position = 0; using var doc = await JsonDocument.ParseAsync(buffer, cancellationToken: ct); var root = doc.RootElement;
        if (root.TryGetProperty("code", out var code) && code.GetInt32() != 0) throw new InvalidOperationException(root.TryGetProperty("desc",out var desc) ? desc.GetString() : "TDengine 查询失败");
        var meta = root.TryGetProperty("column_meta", out var metaElement) ? metaElement.EnumerateArray().ToArray() : [];
        var columns = meta.Select(x => x[0].GetString() ?? "").ToArray();
        var columnTypes = meta.Select(x => x.GetArrayLength() > 1 && x[1].ValueKind == JsonValueKind.String ? x[1].GetString() ?? "" : "").ToArray();
        var displayTypes = meta.Select(x => x.GetArrayLength() > 1 ? TypeDisplayName(x[1]) : "").ToArray();
        var rows = new List<object?[]>(); bool truncated = false;
        if (root.TryGetProperty("data", out var data)) foreach (var row in data.EnumerateArray()) {
            if (rows.Count == limit) { truncated = true; break; }
            var cells=row.ValueKind==JsonValueKind.Object ? columns.Select(name=>row.GetProperty(name)).ToArray() : row.EnumerateArray().ToArray();
            rows.Add(cells.Select((cell,index) => ConvertValue(cell, index < columnTypes.Length ? columnTypes[index] : "")).ToArray());
        }
        return new(columns, rows, 0, truncated, null, null, displayTypes);
    }
    private static string TypeDisplayName(JsonElement value)
    {
        string raw=value.ValueKind==JsonValueKind.String?value.GetString()??"":value.ValueKind==JsonValueKind.Number?value.GetRawText():"";
        if(string.IsNullOrWhiteSpace(raw))return "";
        return raw.Trim().ToUpperInvariant() switch
        {
            "1"=>"BOOL","2"=>"TINYINT","3"=>"SMALLINT","4"=>"INT","5"=>"BIGINT","6"=>"FLOAT","7"=>"DOUBLE",
            "8"=>"BINARY","9"=>"TIMESTAMP","10"=>"NCHAR","11"=>"JSON","12"=>"VARCHAR","13"=>"VARBINARY",
            "14"=>"GEOMETRY","15"=>"DECIMAL",_=>raw
        };
    }
    private static object? ConvertValue(JsonElement value,string type)
    {
        if(value.ValueKind==JsonValueKind.Null)return null;
        if(value.ValueKind is JsonValueKind.True or JsonValueKind.False)return value.GetBoolean();
        var name=type.ToUpperInvariant();
        if(value.ValueKind==JsonValueKind.String){
            var text=value.GetString();
            if(name=="TIMESTAMP"&&text is not null&&DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.None,out var stamp))return stamp.DateTime;
            return text;
        }
        if(value.ValueKind!=JsonValueKind.Number)return value.ToString();
        if(name=="BOOL"){if(value.TryGetInt64(out var flag))return flag!=0;return value.GetDouble()!=0;}
        if(name is "FLOAT" or "DOUBLE"){if(value.TryGetDouble(out var number))return number;return value.ToString();}
        if(name.StartsWith("DECIMAL",StringComparison.Ordinal)){if(value.TryGetDecimal(out var dec))return dec;return value.ToString();}
        if(name.StartsWith("BIGINT UNSIGNED",StringComparison.Ordinal)||name=="UBIGINT"){if(value.TryGetUInt64(out var huge))return huge;if(value.TryGetDouble(out var approx))return approx;return value.ToString();}
        if(name.Contains("INT",StringComparison.Ordinal)){if(value.TryGetInt64(out var signed))return signed;if(value.TryGetUInt64(out var unsigned))return unsigned;if(value.TryGetDouble(out var wide))return wide;return value.ToString();}
        if(value.TryGetDouble(out var fallback))return fallback;
        return value.ToString();
    }
    public async Task<IReadOnlyList<string>> DatabasesAsync(CancellationToken ct) => (await QueryAsync("SHOW DATABASES",10000,ct)).Rows.Select(x => x[0]?.ToString() ?? "").ToArray();
    public async Task<IReadOnlyList<DbObject>> ObjectsAsync(string database, CancellationToken ct)
    {
        var tables = await QueryAsync($"SELECT table_name, stable_name FROM information_schema.ins_tables WHERE db_name = {Services.DataValues.String(database,DatabaseKind.TDengine)}",10000,ct);
        var stables = await QueryAsync($"SHOW {Quote(database)}.STABLES",10000,ct);
        int parentColumn=tables.Columns.ToList().FindIndex(c=>c.Equals("stable_name",StringComparison.OrdinalIgnoreCase));
        return stables.Rows.Select(x=>new DbObject(database,"",x[0]?.ToString() ?? "","超级表")).Concat(tables.Rows.Select(x=>{
            string parent=parentColumn>=0?x[parentColumn]?.ToString()??"":"";return new DbObject(database,"",x[0]?.ToString()??"",parent.Length>0?"子表":"普通表",Parent:parent);
        })).ToArray();
    }
    public async Task<IReadOnlyList<string>> StablesAsync(string database,CancellationToken ct)
        =>(await QueryAsync($"SHOW {Quote(database)}.STABLES",10000,ct)).Rows.Select(r=>r[0]?.ToString()??"").Where(n=>n.Length>0).ToArray();
    public async Task<ObjectPage> TablesPageAsync(string database,string? stableName,string? search,int offset,int pageSize,CancellationToken ct)
    {
        if(offset<0||pageSize is <1 or >PageLimitMax)throw new ArgumentOutOfRangeException(nameof(offset));
        var sql=$"SELECT table_name FROM information_schema.ins_tables WHERE {TableScope(database,stableName)}{TableSearch(search)} ORDER BY {NameOrder} LIMIT {pageSize+1} OFFSET {offset}";
        var names=(await QueryAsync(sql,pageSize+1,ct)).Rows.Select(r=>r[0]?.ToString()??"").Where(n=>n.Length>0).ToArray();
        return new(names.Take(pageSize).ToArray(),names.Length>pageSize);
    }
    public async Task<long> CountTablesAsync(string database,string? stableName,string? search,CancellationToken ct)
    {
        var sql=$"SELECT COUNT(*) FROM information_schema.ins_tables WHERE {TableScope(database,stableName)}{TableSearch(search)}";
        var rows=(await QueryAsync(sql,1,ct)).Rows;
        return rows.Count>0&&long.TryParse(rows[0][0]?.ToString(),out var count)?count:0;
    }
    public async Task<long> TableRankAsync(string database,string? stableName,string name,CancellationToken ct)
    {
        var sql=$"SELECT COUNT(*) FROM information_schema.ins_tables WHERE {TableScope(database,stableName)} AND {NameOrder} < {Services.DataValues.String(name,DatabaseKind.TDengine)}";
        var rows=(await QueryAsync(sql,1,ct)).Rows;
        return rows.Count>0&&long.TryParse(rows[0][0]?.ToString(),out var rank)?rank:0;
    }
    public async Task<IReadOnlyList<DbObject>> ObjectsLiteAsync(string database,CancellationToken ct)
    {
        var stables=await StablesAsync(database,ct);
        var sql=$"SELECT table_name FROM information_schema.ins_tables WHERE {TableScope(database,null)} ORDER BY {NameOrder} LIMIT {LiteObjectLimit}";
        var tables=(await QueryAsync(sql,LiteObjectLimit,ct)).Rows.Select(r=>r[0]?.ToString()??"").Where(n=>n.Length>0).Select(n=>new DbObject(database,"",n,"普通表"));
        return stables.Select(n=>new DbObject(database,"",n,"超级表")).Concat(tables).ToArray();
    }
    private static string TableScope(string database,string? stableName)
    {
        var scope="db_name = "+Services.DataValues.String(database,DatabaseKind.TDengine);
        return stableName is null?scope+" AND (stable_name IS NULL OR stable_name = '')":scope+" AND stable_name = "+Services.DataValues.String(stableName,DatabaseKind.TDengine);
    }
    private static string TableSearch(string? search)=>string.IsNullOrWhiteSpace(search)?"":" AND table_name LIKE "+Services.DataValues.String("%"+search+"%",DatabaseKind.TDengine);
    public async Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(DbObject table, CancellationToken ct) => (await QueryAsync($"DESCRIBE {Qualified(table)}",10000,ct)).Rows.Select(r=>{
        var type=r[1]?.ToString()??"";if(type is "BINARY" or "NCHAR" or "VARCHAR" or "VARBINARY")type+="("+r[2]+")";
        return new ColumnInfo(r[0]?.ToString()??"",type,true,false,"",r.Length>3?r[3]?.ToString()??"":"",r.Length>3&&r[3]?.ToString()=="TAG");}).ToArray();
    public async Task<string> DefinitionAsync(DbObject obj,CancellationToken ct)
    {
        var result=await QueryAsync($"SHOW CREATE {(obj.Kind=="超级表"?"STABLE":"TABLE")} {Qualified(obj)}",1,ct);
        if(result.Rows.Count==0||result.Rows[0].Length<2)throw new InvalidOperationException("服务器未返回对象定义。");
        return result.Rows[0][1]?.ToString()??"";
    }
    public async Task<TableInfo> TableInfoAsync(DbObject table,CancellationToken ct)
    {
        var entries=new List<TableInfoEntry>();
        if(!string.IsNullOrWhiteSpace(table.Kind))entries.Add(new("对象类型",table.Kind));
        if(!string.IsNullOrWhiteSpace(table.Parent))entries.Add(new("所属超级表",table.Parent));
        try
        {
            var columns=await ColumnsAsync(table,ct);
            int tags=columns.Count(c=>c.IsTag);
            entries.Add(new("列数",(columns.Count-tags).ToString(CultureInfo.InvariantCulture)));
            if(tags>0)entries.Add(new("标签数",tags.ToString(CultureInfo.InvariantCulture)));
        }
        catch(OperationCanceledException){throw;}
        catch{}
        try
        {
            string sql=table.Kind=="超级表"
                ?$"SELECT create_time FROM information_schema.ins_stables WHERE db_name = {Services.DataValues.String(table.Database,DatabaseKind.TDengine)} AND stable_name = {Services.DataValues.String(table.Name,DatabaseKind.TDengine)}"
                :$"SELECT create_time FROM information_schema.ins_tables WHERE db_name = {Services.DataValues.String(table.Database,DatabaseKind.TDengine)} AND table_name = {Services.DataValues.String(table.Name,DatabaseKind.TDengine)}";
            var result=await QueryAsync(sql,1,ct);
            if(result.Rows.Count>0&&result.Rows[0].Length>0&&result.Rows[0][0] is not null and not DBNull)
                entries.Add(new("创建时间",Services.TableInfoFormat.Time(result.Rows[0][0])));
        }
        catch(OperationCanceledException){throw;}
        catch{}
        return new TableInfo(entries);
    }
    public async Task<long> InsertRowsAsync(DbObject table,IReadOnlyList<string> columns,IAsyncEnumerable<object?[]> rows,IProgress<TransferProgress>? progress,CancellationToken ct)
    {
        if(table.Kind is not ("普通表" or "子表"))throw new InvalidOperationException("TDengine 导入需选择普通表或子表，不能直接写入超级表。");
        var metadata=(await ColumnsAsync(table,ct)).ToDictionary(c=>c.Name,StringComparer.Ordinal);
        if(columns.Count==0||columns.Distinct().Count()!=columns.Count||columns.Any(n=>!metadata.TryGetValue(n,out var c)||c.IsTag))throw new InvalidOperationException("映射字段无效、重复或包含标签。");
        string head=$"INSERT INTO {Qualified(table)} ({string.Join(", ",columns.Select(Quote))}) VALUES ";
        var values=new List<string>();int bytes=0;long committed=0;bool sending=false;
        async Task Flush(){if(values.Count==0)return;ct.ThrowIfCancellationRequested();sending=true;await QueryAsync(head+string.Join(" ",values),1,ct);sending=false;committed+=values.Count;values.Clear();bytes=0;progress?.Report(new(committed,"TDengine 已写入（无跨批次事务）"));}
        try{
            await foreach(var row in rows.WithCancellation(ct)){
                if(row.Length!=columns.Count)throw new FormatException("导入行与字段映射数量不一致。");
                string tuple="("+string.Join(", ",row.Select((v,i)=>Services.DataValues.Literal(Services.DataValues.ForColumn(v,metadata[columns[i]],DatabaseKind.TDengine),DatabaseKind.TDengine)))+")";
                int size=Encoding.UTF8.GetByteCount(tuple);if(size>512*1024)throw new FormatException("单行数据超过 512 KB，请调整导入内容。");
                if(values.Count>=200||bytes+size>512*1024)await Flush();values.Add(tuple);bytes+=size;
            }
            await Flush();return committed;
        }catch(Exception ex){throw new InvalidOperationException($"TDengine 导入中断；已确认写入 {committed} 行。{(sending?"当前批次结果未知，请核对服务器。":"")}TDengine 不支持跨批次回滚，请核对数据后再继续。",ex);}
    }
    public Task<IReadOnlyList<IndexInfo>> IndexesAsync(DbObject table,CancellationToken ct) => Task.FromResult<IReadOnlyList<IndexInfo>>([]);
    public ValueTask DisposeAsync() { _http.Dispose(); return ValueTask.CompletedTask; }
}
