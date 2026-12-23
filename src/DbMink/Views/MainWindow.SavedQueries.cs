using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DbMink.Models;
using DbMink.ViewModels;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private async Task NewSavedQueryAsync(ObjectNode node)
    {
        if(node.Database is not {} database)return;
        if(node.IsQueryHint && PathTo(_vm.Nodes,node,[]) is {Count:>=2} path)node=path[^2];
        var query=await _vm.CreateSavedQueryAsync(node.Profile,database);
        await ExpandTreeNodeAsync(node);
        OpenSavedQuery(node.Profile,database,query);
        _vm.Log("已新建保存的查询 · "+query.Name);
    }
    private Task OpenSavedQueryAsync(ObjectNode node)
    {
        if(node.SavedQuery is not {} query || _vm.Busy || !FlushGridEdits())return Task.CompletedTask;
        OpenSavedQuery(node.Profile,node.Database??node.Profile.Database,query);
        return Task.CompletedTask;
    }
    private void OpenSavedQuery(ConnectionProfile profile,string database,SavedQuery query)
    {
        SetConnectionContextSilently(profile);
        var existing=_vm.Tabs.FirstOrDefault(t=>t.SavedQueryId==query.Id);
        if(existing is not null)_vm.Tab=existing;
        else{
            var target=MainViewModel.CloneForDatabase(profile,database);
            _vm.NewQuery(query.Sql,target);
            var tab=_vm.Tab!;
            tab.Title=query.Name;tab.SavedSql=query.Sql;tab.SavedQueryId=query.Id;
        }
        if(!EditorPane.IsVisible){ClearFocusState();SetEditorVisible(true);}
        UpdateWorkspaceState();
        SqlEditor.Focus();
        _vm.Log("已打开保存的查询 · "+query.Name);
    }
    private async Task RenameSavedQueryAsync(ObjectNode node)
    {
        if(node.SavedQuery is not {} query)return;
        var dialog=DialogUi.Dialog("重命名查询 · "+query.Name,480);
        dialog.SizeToContent=SizeToContent.Height;dialog.CanResize=false;
        var nameBox=new TextBox{Text=query.Name};
        var status=DialogUi.Status();
        var rename=DialogUi.Primary("重命名",()=>{},88);
        rename.Click+=(_,_)=>{
            var name=nameBox.Text?.Trim()??"";
            try{
                if(name.Length==0)throw new ArgumentException("查询名称不能为空。");
                if(name.Length>120)throw new ArgumentException("查询名称不能超过 120 个字符。");
                if(_vm.SavedQueries.Any(q=>q.Id!=query.Id && q.ConnectionId==query.ConnectionId && q.Database==query.Database && string.Equals(q.Name,name,StringComparison.CurrentCultureIgnoreCase)))
                    throw new ArgumentException("同一数据库下已存在同名查询。");
                dialog.Close(name);
            }catch(Exception ex){DialogUi.Error(status,ex.Message);}
        };
        var body=new StackPanel{Margin=new Thickness(24,18)};
        body.Children.Add(DialogUi.Field("查询名称",nameBox));
        dialog.Content=DialogUi.Shell("重命名查询",query.Name,new Border{Child=body},DialogUi.Footer(status,DialogUi.Secondary("取消",()=>dialog.Close(),88),rename));
        var result=await dialog.ShowDialog<string?>(this);
        if(result is null)return;
        if(!await _vm.UpdateSavedQueryAsync(query with{Name=result,UpdatedAt=DateTimeOffset.Now}))return;
        foreach(var tab in _vm.Tabs.Where(t=>t.SavedQueryId==query.Id))tab.Title=result;
        _vm.Log("已重命名查询 · "+result);
    }
    private async Task DeleteSavedQueryAsync(ObjectNode node)
    {
        if(node.SavedQuery is not {} query)return;
        if(!await Confirm($"删除已保存的查询“{query.Name}”？仅移除本地保存的 SQL，不影响数据库。","删除查询"))return;
        if(!await _vm.DeleteSavedQueryAsync(query))return;
        foreach(var tab in _vm.Tabs.Where(t=>t.SavedQueryId==query.Id))tab.SavedQueryId=null;
        _vm.Log("已删除保存的查询 · "+query.Name);
    }
    private async Task<bool> SaveSavedQueryTabAsync(QueryTab tab)
    {
        if(tab.SavedQueryId is not {} id)return false;
        var query=_vm.SavedQueries.FirstOrDefault(q=>q.Id==id);
        if(query is null)return false;
        var sql=tab.Sql;
        bool persisted=await _vm.UpdateSavedQueryAsync(query with{Sql=sql,UpdatedAt=DateTimeOffset.Now});
        if(persisted)tab.SavedSql=sql;
        _vm.Log(persisted?"已保存到查询文件夹 · "+query.Name:"查询保存失败，请检查本地数据目录权限后重试。",persisted?"Info":"Error");
        return true;
    }
}
