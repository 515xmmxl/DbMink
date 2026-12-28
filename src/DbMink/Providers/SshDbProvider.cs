using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using DbMink.Models;
using DbMink.ViewModels;
using Renci.SshNet;

namespace DbMink.Providers;
public sealed class SshDbProvider : IDbProvider,IEditableDbProvider,IPagedObjectProvider,ISchemaProvider
{
    private readonly ConnectionProfile _profile;
    private readonly IDbProvider _names;
    private readonly SemaphoreSlim _gate=new(1,1);
    private SshTunnel? _tunnel;
    private IDbProvider? _inner;
    public SshDbProvider(ConnectionProfile profile){_profile=MainViewModel.CloneForDatabase(profile,null);_names=DbProviderFactory.CreateDirect(_profile);}
    public static string Fingerprint(byte[] hostKey)=>SshTunnel.Fingerprint(hostKey);
    private async Task<IDbProvider> Open(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try{
            if(_inner is not null)return _inner;
            _tunnel=await SshTunnel.OpenAsync(_profile,ct);
            var local=MainViewModel.CloneForDatabase(_profile,null);local.Host=_tunnel.LocalHost;local.Port=_tunnel.LocalPort;local.Ssh.Enabled=false;local.UsePooling=false;local.MinimumPoolSize=0;
            _inner=DbProviderFactory.CreateDirect(local);return _inner;
        }catch{await CleanupAsync();throw;}
        finally{_gate.Release();}
    }
    private async ValueTask CleanupAsync(){var tunnel=_tunnel;_tunnel=null;if(tunnel is not null)await tunnel.DisposeAsync();}
    public async Task TestAsync(CancellationToken ct)=>await(await Open(ct)).TestAsync(ct);
    public async Task<IReadOnlyList<string>> DatabasesAsync(CancellationToken ct)=>await(await Open(ct)).DatabasesAsync(ct);
    public async Task<IReadOnlyList<string>> SchemasAsync(string database,CancellationToken ct)
    {
        var inner=await Open(ct);
        return inner is ISchemaProvider schemas?await schemas.SchemasAsync(database,ct):[];
    }
    public async Task<IReadOnlyList<DbObject>> ObjectsAsync(string database,CancellationToken ct)=>await(await Open(ct)).ObjectsAsync(database,ct);
    public async Task<IReadOnlyList<string>> StablesAsync(string database,CancellationToken ct)
    {
        var inner=await Open(ct);
        return inner is IPagedObjectProvider paged
            ?await paged.StablesAsync(database,ct)
            :(await inner.ObjectsAsync(database,ct)).Where(o=>o.Kind=="超级表").Select(o=>o.Name).ToArray();
    }
    public async Task<ObjectPage> TablesPageAsync(string database,string? stableName,string? search,int offset,int pageSize,CancellationToken ct)
    {
        var inner=await Open(ct);
        return inner is IPagedObjectProvider paged
            ?await paged.TablesPageAsync(database,stableName,search,offset,pageSize,ct)
            :ObjectPaging.Slice(await inner.ObjectsAsync(database,ct),stableName,search,offset,pageSize);
    }
    public async Task<long> CountTablesAsync(string database,string? stableName,string? search,CancellationToken ct)
    {
        var inner=await Open(ct);
        return inner is IPagedObjectProvider paged
            ?await paged.CountTablesAsync(database,stableName,search,ct)
            :ObjectPaging.Count(await inner.ObjectsAsync(database,ct),stableName,search);
    }
    public async Task<long> TableRankAsync(string database,string? stableName,string name,CancellationToken ct)
    {
        var inner=await Open(ct);
        return inner is IPagedObjectProvider paged
            ?await paged.TableRankAsync(database,stableName,name,ct)
            :ObjectPaging.Rank(await inner.ObjectsAsync(database,ct),stableName,name);
    }
    public async Task<IReadOnlyList<DbObject>> ObjectsLiteAsync(string database,CancellationToken ct)
    {
        var inner=await Open(ct);
        if(inner is IPagedObjectProvider paged)return await paged.ObjectsLiteAsync(database,ct);
        if(inner is ILiteObjectProvider lite)return await lite.ObjectsLiteAsync(database,ct);
        return await inner.ObjectsAsync(database,ct);
    }
    public async Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(DbObject table,CancellationToken ct)=>await(await Open(ct)).ColumnsAsync(table,ct);
    public async Task<IReadOnlyList<IndexInfo>> IndexesAsync(DbObject table,CancellationToken ct)=>await(await Open(ct)).IndexesAsync(table,ct);
    public async Task<QueryResult> QueryAsync(string sql,int limit,CancellationToken ct)=>await(await Open(ct)).QueryAsync(sql,limit,ct);
    public async Task<IReadOnlyList<QueryResult>> QueryMultipleAsync(string sql,int limit,CancellationToken ct)=>await(await Open(ct)).QueryMultipleAsync(sql,limit,ct);
    public async Task<IReadOnlyList<QueryResult>> ExplainAsync(string sql,CancellationToken ct)=>await(await Open(ct)).ExplainAsync(sql,ct);
    public async IAsyncEnumerable<QueryResult> StreamAsync(string sql,int batchSize,[EnumeratorCancellation]CancellationToken ct){var provider=await Open(ct);await foreach(var batch in provider.StreamAsync(sql,batchSize,ct))yield return batch;}
    public async Task<string> DefinitionAsync(DbObject obj,CancellationToken ct)=>await(await Open(ct)).DefinitionAsync(obj,ct);
    public async Task<TableInfo> TableInfoAsync(DbObject table,CancellationToken ct)=>await(await Open(ct)).TableInfoAsync(table,ct);
    public async Task<IReadOnlyList<ForeignKeyInfo>> ForeignKeysAsync(string database,CancellationToken ct)=>await(await Open(ct)).ForeignKeysAsync(database,ct);
    public async Task<long> InsertRowsAsync(DbObject table,IReadOnlyList<string> columns,IAsyncEnumerable<object?[]> rows,IProgress<TransferProgress>? progress,CancellationToken ct)=>await(await Open(ct)).InsertRowsAsync(table,columns,rows,progress,ct);
    public async Task<int> ApplyChangesAsync(DbObject table,IReadOnlyList<RowChange> changes,CancellationToken ct){var inner=await Open(ct);if(inner is not IEditableDbProvider editable)throw new NotSupportedException("当前连接不支持事务编辑。");return await editable.ApplyChangesAsync(table,changes,ct);}
    public string Quote(string name)=>_names.Quote(name);
    public string Qualified(DbObject table)=>_names.Qualified(table);
    public string PageSql(DbObject table,string filter,int page,int size)=>_names.PageSql(table,filter,page,size);
    public BrowseQuery BuildBrowse(DbObject table,IReadOnlyList<ColumnInfo> columns,string filter,int page,int size,BrowseSort? sort=null,bool probeNext=false)=>_names.BuildBrowse(table,columns,filter,page,size,sort,probeNext);
    public async Task<object?[]> ReadValuesAsync(DbObject table,IReadOnlyList<ColumnInfo> columns,IReadOnlyList<ColumnInfo> keyColumns,IReadOnlyList<object?> keyValues,CancellationToken ct)=>await(await Open(ct)).ReadValuesAsync(table,columns,keyColumns,keyValues,ct);
    public async ValueTask DisposeAsync(){try{if(_inner is not null)await _inner.DisposeAsync();}finally{await CleanupAsync();await _names.DisposeAsync();_gate.Dispose();}}
}
