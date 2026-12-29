using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.ViewModels;
public sealed partial class MainViewModel
{
    private readonly Dictionary<Guid,string> _selectedDatabases=new();
    private readonly Dictionary<(Guid ProfileId,string Database),string> _selectedSchemas=new();
    private readonly Dictionary<(Guid,string),ConnectionProfile> _usedProfiles=new();
    public bool IsClosed(ConnectionProfile profile)=>_disconnected.Contains(profile.Id);
    public bool IsOpen(ConnectionProfile profile)=>_connected.Contains(profile.Id);
    public string SelectedSchema(Guid profileId,string database)=>_selectedSchemas.GetValueOrDefault((profileId,database),"");
    public ConnectionProfile DefaultProfile(ConnectionProfile profile)
    {
        var database=_selectedDatabases.GetValueOrDefault(profile.Id,profile.Database);
        var clone=CloneForDatabase(profile,database);
        if(clone.Kind==DatabaseKind.PostgreSQL && string.IsNullOrWhiteSpace(clone.Schema))
            clone.Schema=SelectedSchema(profile.Id,database);
        return clone;
    }
    public ConnectionProfile? CurrentProfile
    {
        get
        {
            if(Connection is not {} p)return null;
            if(Tab?.Connection?.Id==p.Id)return Tab.Connection;
            var database=_selectedDatabases.GetValueOrDefault(p.Id,p.Database);
            var clone=CloneForDatabase(p,database);
            if(clone.Kind==DatabaseKind.PostgreSQL && string.IsNullOrWhiteSpace(clone.Schema))
                clone.Schema=SelectedSchema(p.Id,database);
            return clone;
        }
    }
    public void SelectSchema(string schema,bool log=true)
    {
        if(Busy)throw new InvalidOperationException("请等待当前任务完成后再切换命名空间。");
        CancelPageLoad();
        var profile=Connection??throw new InvalidOperationException("请选择连接。");
        if(profile.Kind!=DatabaseKind.PostgreSQL)return;
        EnsureConnected(profile);
        if(Tab is not {} tab || tab.Connection is null || tab.Connection.Id!=profile.Id)return;
        var database=tab.Connection.Database;
        _selectedSchemas[(profile.Id,database)]=schema;
        var target=CloneForDatabase(tab.Connection,database);
        target.Schema=schema;
        tab.Connection=target;
        tab.Schema=schema;
        if(log)Log("当前命名空间 · "+schema);
    }
    private static string ConnectionIconColor(ConnectionProfile p)=>string.IsNullOrWhiteSpace(p.Color)?p.Kind.DefaultColor():p.Color;
    private static string ConnectionNodeLabel(ConnectionProfile p)=>(p.Favorite?"★ ":"")+p.Name;
    public void RefreshConnectionVisuals(ConnectionProfile profile)
    {
        foreach(var node in Nodes.Where(n=>n.Profile.Id==profile.Id)){node.Label=ConnectionNodeLabel(profile);node.IconColor=ConnectionIconColor(profile);}
    }
    public async Task SaveConnectionPreferencesAsync(ConnectionProfile profile)
    {
        await Guard(async _=>{await Store.SaveConnectionsAsync(Connections);RefreshConnectionVisuals(profile);Log("连接外观已保存。");});
    }
    private void UpdateConnectionNodes(ConnectionProfile profile,bool clear=false){
        if(clear)CancelObjectPaging(profile.Id);
        foreach(var node in Nodes.Where(n=>n.Profile.Id==profile.Id)){
            node.Label=ConnectionNodeLabel(profile);node.IconColor=ConnectionIconColor(profile);node.IsOpen=_connected.Contains(profile.Id);
            if(clear){node.Loaded=false;node.IsExpanded=false;node.Children.Clear();node.Children.Add(CreateLoadPlaceholder(profile));}
        }
    }
    public async Task<IReadOnlyList<string>> ReadDatabasesAsync(ConnectionProfile profile,CancellationToken ct)
    {
        EnsureConnected(profile);await using var provider=_createProvider(profile);var names=await provider.DatabasesAsync(ct);ct.ThrowIfCancellationRequested();EnsureConnected(profile);Connected(profile);return names;
    }
    public async Task<IReadOnlyList<string>> ReadSchemasAsync(ConnectionProfile profile,string database,CancellationToken ct)
    {
        EnsureConnected(profile);
        if(profile.Kind!=DatabaseKind.PostgreSQL)return [];
        await using var provider=_createProvider(CloneForDatabase(profile,database));
        if(provider is not ISchemaProvider schemas)return [];
        var names=await schemas.SchemasAsync(database,ct);ct.ThrowIfCancellationRequested();EnsureConnected(profile);return names;
    }
    public void SelectDatabase(string database)
    {
        if(Busy)throw new InvalidOperationException("请等待当前任务完成后再切换数据库。");
        CancelPageLoad();
        var profile=Connection??throw new InvalidOperationException("请选择连接。");EnsureConnected(profile);
        if(Tab is {} tab){
            EnsureNoPendingEdits(tab);
            var target=CloneForDatabase(profile,database);
            if(target.Kind==DatabaseKind.PostgreSQL)target.Schema=SelectedSchema(profile.Id,database);
            if(tab.IsTableTab)NewQuery(profile:target);
            else{tab.Connection=target;tab.Schema=target.Schema;tab.Result=null;tab.ResultSets=[];tab.ResultIndex=0;ResultChanged?.Invoke(null);}
        }
        _selectedDatabases[profile.Id]=database;Log("当前数据库 · "+database);
    }
    public Task<bool> ExecuteDdlAsync(ConnectionProfile profile,string sql)
    {
        return Run();
        async Task<bool> Run(){bool success=false;await Guard(async ct=>{
            EnsureConnected(profile);await using var provider=_createProvider(profile);
            if(profile.Kind==DatabaseKind.SQLite && provider is SqliteProvider sqlite)
                await sqlite.ExecuteScriptAsync(sql,ct);
            else
            {
                var outcomes=await ScriptRunner.RunAsync(provider,new StringReader(sql),profile.Kind,false,1,null,ct);
                var error=outcomes.FirstOrDefault(o=>o.Error is not null);if(error is not null)throw new InvalidOperationException(error.Error);
            }
            Connected(profile);success=true;Log("对象操作已完成。");
        });return success;}
    }
    public void EnsureObjectHasNoDrafts(ConnectionProfile profile,DbObject table)
    {
        foreach(var tab in Tabs.Where(t=>t.Connection?.Id==profile.Id&&t.Table is {} obj&&obj.Database==table.Database&&obj.Schema==table.Schema&&obj.Name==table.Name))EnsureNoPendingEdits(tab);
    }
    public void InvalidateObject(ConnectionProfile profile,DbObject table)
    {
        foreach(var tab in Tabs.Where(t=>t.Connection?.Id==profile.Id&&t.Table is {} obj&&obj.Database==table.Database&&obj.Schema==table.Schema&&obj.Name==table.Name)){tab.ClearBrowseState();tab.Result=null;tab.ResultSets=[];}
        ResultChanged?.Invoke(Tab?.Result);
    }
}
