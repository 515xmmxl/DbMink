using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.ViewModels;
public sealed partial class MainViewModel
{
    private readonly Dictionary<Guid,string> _selectedDatabases=new();
    private readonly Dictionary<(Guid,string),ConnectionProfile> _usedProfiles=new();
    public bool IsClosed(ConnectionProfile profile)=>_disconnected.Contains(profile.Id);
    public bool IsOpen(ConnectionProfile profile)=>_connected.Contains(profile.Id);
    public ConnectionProfile DefaultProfile(ConnectionProfile profile)=>CloneForDatabase(profile,_selectedDatabases.GetValueOrDefault(profile.Id,profile.Database));
    public ConnectionProfile? CurrentProfile=>Connection is not {} p?null:Tab?.Connection?.Id==p.Id?Tab.Connection:CloneForDatabase(p,_selectedDatabases.GetValueOrDefault(p.Id,p.Database));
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
            if(clear){node.Loaded=false;node.Children.Clear();node.Children.Add(new(){Label="打开连接后加载数据库",Profile=profile,Kind=ObjectNodeKind.Hint,Loaded=true});}
        }
    }
    public async Task<IReadOnlyList<string>> ReadDatabasesAsync(ConnectionProfile profile,CancellationToken ct)
    {
        EnsureConnected(profile);await using var provider=_createProvider(profile);var names=await provider.DatabasesAsync(ct);ct.ThrowIfCancellationRequested();EnsureConnected(profile);Connected(profile);return names;
    }
    public void SelectDatabase(string database)
    {
        if(Busy)throw new InvalidOperationException("请等待当前任务完成后再切换数据库。");
        var profile=Connection??throw new InvalidOperationException("请选择连接。");EnsureConnected(profile);
        if(Tab is {} tab){
            EnsureNoPendingEdits(tab);
            var target=CloneForDatabase(profile,database);
            if(tab.IsTableTab)NewQuery(profile:target);
            else{tab.Connection=target;tab.Result=null;tab.ResultSets=[];tab.ResultIndex=0;ResultChanged?.Invoke(null);}
        }
        _selectedDatabases[profile.Id]=database;Log("当前数据库 · "+database);
    }
    public Task<bool> ExecuteDdlAsync(ConnectionProfile profile,string sql)
    {
        return Run();
        async Task<bool> Run(){bool success=false;await Guard(async ct=>{
            EnsureConnected(profile);await using var provider=_createProvider(profile);
            var outcomes=await ScriptRunner.RunAsync(provider,new StringReader(sql),profile.Kind,false,1,null,ct);
            var error=outcomes.FirstOrDefault(o=>o.Error is not null);if(error is not null)throw new InvalidOperationException(error.Error);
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
