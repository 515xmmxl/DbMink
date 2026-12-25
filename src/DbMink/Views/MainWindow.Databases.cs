using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private bool _loadingDatabases;
    private bool _loadingSchemas;
    private CancellationTokenSource? _databaseRequest;
    private CancellationTokenSource? _schemaRequest;
    private readonly Dictionary<Guid,IReadOnlyList<string>> _databaseLists=new();
    private readonly Dictionary<Guid,IReadOnlyList<string>> _redisDatabaseLists=new();
    private readonly Dictionary<(Guid ProfileId,string Database),IReadOnlyList<string>> _schemaLists=new();
    private void UpdateConnectionControls()
    {
        if(DatabasePicker is null)return;
        UpdateConnectionPickerDisplay();
        var p=_vm.Connection;
        ConnectionDot.Fill=Avalonia.Media.Brush.Parse(p is null?"#8C99AA":_vm.IsClosed(p)?"#D86B55":_vm.IsOpen(p)?"#24A36B":"#8C99AA");
        bool available=p is not null&&!_vm.IsClosed(p)&&!_vm.Busy;
        bool redis=p?.Kind==DatabaseKind.Redis;
        DatabasePicker.PlaceholderText=redis?"选择逻辑库":"选择数据库";
        DatabasePicker.IsEnabled=available;
        bool showSchema=p?.Kind==DatabaseKind.PostgreSQL&&_vm.Tab is {IsQueryTab:true}&&!_vm.IsClosed(p);
        SchemaPicker.IsVisible=showSchema;
        SchemaPicker.IsEnabled=showSchema&&!_vm.Busy;
        FileOpenConnection.IsEnabled=p is not null&&!_vm.IsOpen(p)&&!_vm.Busy;
        FileCloseConnection.IsEnabled=p is not null&&_vm.IsOpen(p);
        ShowTablesButton.IsEnabled=p is not null&&!redis&&available&&!string.IsNullOrWhiteSpace(_vm.CurrentProfile?.Database);
        if(p is not null&&_vm.IsClosed(p)){_databaseRequest?.Cancel();_schemaRequest?.Cancel();CancelCompletion();}
        if(Results is not null)UpdateEditControls();
    }
    private void ResetSchemaPicker()
    {
        if(SchemaPicker is null)return;
        _loadingSchemas=true;
        try{SchemaPicker.ItemsSource=Array.Empty<string>();SchemaPicker.SelectedItem=null;}finally{_loadingSchemas=false;}
    }
    private void ResetDatabasePickerSelection()
    {
        _loadingDatabases=true;
        try
        {
            if(_vm.Connection?.Kind==DatabaseKind.Redis)DatabasePicker.SelectedItem=$"db{CurrentRedisDbIndex()}";
            else DatabasePicker.SelectedItem=_vm.CurrentProfile?.Database;
        }
        finally{_loadingDatabases=false;}
    }
    private async Task RefreshDatabasePicker(bool reload=false)
    {
        if(DatabasePicker is null)return;
        _databaseRequest?.Cancel();using var request=new CancellationTokenSource(TimeSpan.FromSeconds(8));_databaseRequest=request;
        var p=_vm.Connection;
        try{
            UpdateConnectionControls();
            _loadingDatabases=true;
            if(p is null){DatabasePicker.ItemsSource=Array.Empty<string>();DatabasePicker.SelectedItem=null;}
            else if(p.Kind==DatabaseKind.Redis)
            {
                var current=CurrentRedisDbIndex();var currentLabel=$"db{current}";
                var items=_redisDatabaseLists.TryGetValue(p.Id,out var cached)&&cached.Count>0?cached:new[]{currentLabel};
                DatabasePicker.ItemsSource=items;DatabasePicker.SelectedItem=currentLabel;
            }
            else
            {
                var current=_vm.CurrentProfile?.Database??"";
                var initial=_databaseLists.TryGetValue(p.Id,out var existing)?existing:current.Length>0?new[]{current}:Array.Empty<string>();
                DatabasePicker.ItemsSource=initial;DatabasePicker.SelectedItem=current;
            }
            _loadingDatabases=false;
            if(p is null||_vm.IsClosed(p)){ResetSchemaPicker();return;}
            if(p.Kind==DatabaseKind.Redis)
            {
                if((reload||!_redisDatabaseLists.ContainsKey(p.Id))&&(_vm.IsOpen(p)||reload))
                {
                    var count=await _vm.ReadRedisDatabaseCountAsync(p,request.Token);request.Token.ThrowIfCancellationRequested();
                    if(count<1)count=16;
                    _redisDatabaseLists[p.Id]=Enumerable.Range(0,count).Select(i=>$"db{i}").ToArray();
                }
                if(_vm.Connection?.Id!=p.Id)return;
                _loadingDatabases=true;
                var current=CurrentRedisDbIndex();var currentLabel=$"db{current}";
                var items=_redisDatabaseLists.TryGetValue(p.Id,out var cached)?cached:new[]{currentLabel};
                if(!items.Contains(currentLabel))items=items.Append(currentLabel).ToArray();
                DatabasePicker.ItemsSource=items;DatabasePicker.SelectedItem=currentLabel;
                _loadingDatabases=false;
                UpdateConnectionControls();
                return;
            }
            if(reload||!_databaseLists.ContainsKey(p.Id)){
                var names=await _vm.ReadDatabasesAsync(p,request.Token);request.Token.ThrowIfCancellationRequested();
                if(reload)foreach(var key in _schemaLists.Keys.Where(k=>k.ProfileId==p.Id).ToArray())_schemaLists.Remove(key);
                _databaseLists[p.Id]=names;
            }
            if(_vm.Connection?.Id!=p.Id)return;
            _loadingDatabases=true;DatabasePicker.ItemsSource=_databaseLists[p.Id];DatabasePicker.SelectedItem=_vm.CurrentProfile?.Database;_loadingDatabases=false;UpdateConnectionControls();
            if(p.Kind==DatabaseKind.PostgreSQL)await RefreshSchemaPickerAsync(p,reload,request.Token);
        }catch(OperationCanceledException){}catch(Exception ex){_vm.Log("数据库列表加载失败："+ex.Message,"Warn");}
        finally{_loadingDatabases=false;if(_databaseRequest==request)_databaseRequest=null;}
    }
    private async Task RefreshSchemaPickerAsync(ConnectionProfile profile,bool reload,CancellationToken ct)
    {
        if(SchemaPicker is null)return;
        if(profile.Kind!=DatabaseKind.PostgreSQL){ResetSchemaPicker();return;}
        var database=_vm.CurrentProfile?.Database??"";
        if(database.Length==0){ResetSchemaPicker();return;}
        var key=(profile.Id,database);
        IReadOnlyList<string>? names=_schemaLists.GetValueOrDefault(key);
        if((reload||names is null)&&_vm.IsOpen(profile)&&!_vm.Busy)
        {
            _schemaRequest?.Cancel();
            using var schemaRequest=CancellationTokenSource.CreateLinkedTokenSource(ct);
            schemaRequest.CancelAfter(TimeSpan.FromSeconds(6));
            _schemaRequest=schemaRequest;
            try
            {
                names=await _vm.ReadSchemasAsync(profile,database,schemaRequest.Token);
                if(schemaRequest.IsCancellationRequested)return;
                if(names.Count>0)_schemaLists[key]=names;
            }
            catch(OperationCanceledException)
            {
                if(schemaRequest.IsCancellationRequested||ct.IsCancellationRequested)return;
            }
            catch(Exception ex){_vm.Log("命名空间列表加载失败："+ex.Message,"Warn");}
            finally{if(_schemaRequest==schemaRequest)_schemaRequest=null;}
        }
        if(_vm.Connection?.Id!=profile.Id)return;
        var current=_vm.CurrentProfile;
        if(current?.Id!=profile.Id||current.Database!=database)return;
        names??=_schemaLists.GetValueOrDefault(key);
        var tab=_vm.Tab;
        if(tab is not {IsQueryTab:true}||tab.Connection?.Id!=profile.Id){ResetSchemaPicker();UpdateConnectionControls();return;}
        string selected=tab.Schema;
        if(names is {Count:>0})
        {
            if(string.IsNullOrWhiteSpace(selected)||!names.Any(n=>string.Equals(n,selected,StringComparison.Ordinal)))
                selected=_vm.SelectedSchema(profile.Id,database);
            if(string.IsNullOrWhiteSpace(selected)||!names.Any(n=>string.Equals(n,selected,StringComparison.Ordinal)))
                selected=names[0];
            if(!string.Equals(tab.Schema,selected,StringComparison.Ordinal)||!string.Equals(tab.Connection?.Schema,selected,StringComparison.Ordinal))
            {
                if(!_vm.Busy)_vm.SelectSchema(selected,log:false);
                else selected=tab.Schema;
            }
        }
        _loadingSchemas=true;
        SchemaPicker.ItemsSource=names??(string.IsNullOrWhiteSpace(selected)?Array.Empty<string>():new[]{selected});
        SchemaPicker.SelectedItem=selected;
        _loadingSchemas=false;
        UpdateConnectionControls();
    }
    private async void ChangeDatabase(object? sender,SelectionChangedEventArgs e)
    {
        if(_loadingDatabases||DatabasePicker.SelectedItem is not string selected)return;
        var p=_vm.Connection;
        if(p is null)return;
        if(p.Kind==DatabaseKind.Redis)
        {
            if(!int.TryParse(selected.StartsWith("db",StringComparison.OrdinalIgnoreCase)?selected[2..]:selected,out int db)||db<0)return;
            await ChangeRedisDatabaseAsync(p,db);
            return;
        }
        if(selected==_vm.CurrentProfile?.Database)return;
        bool catalog=_vm.Tab?.IsCatalogTab==true;
        bool tableTab=_vm.Tab?.IsTableTab==true;
        try{
            if(!FlushGridEdits())throw new InvalidOperationException("请完成当前单元格输入。");
            _vm.SelectDatabase(selected);
            CancelCompletion();_objectSuggestions.Clear();_columnSuggestions.Clear();
            _schemaRequest?.Cancel();
            UpdateConnectionControls();
            if(catalog)await ShowTableCatalogAsync(_vm.CurrentProfile,retargetCurrent:true,forceReload:true);
            else if(tableTab)await ShowTableCatalogAsync(_vm.CurrentProfile,forceReload:true);
            else await RefreshSchemaPickerAsync(p,false,CancellationToken.None);
        }
        catch(Exception ex){_vm.Log(ex.Message);ResetDatabasePickerSelection();}
    }
    private async Task ChangeRedisDatabaseAsync(ConnectionProfile profile,int db)
    {
        if(_vm.Tab is {IsRedisBrowserTab:true} browser&&browser.Connection?.Id==profile.Id)
        {
            if(!await HandleRedisDraftBeforeLeaveAsync(browser,browser.Title)){ResetDatabasePickerSelection();return;}
        }
        try
        {
            if(!FlushGridEdits())throw new InvalidOperationException("请完成当前单元格输入。");
            if(!await _vm.SelectRedisDatabaseAsync(db)){ResetDatabasePickerSelection();return;}
            if(_vm.Tab is {IsRedisBrowserTab:true} tab)ShowRedisBrowserTab(tab);
            else if(_vm.Tab is {IsRedisConsoleTab:true} console)ShowRedisConsoleTab(console);
            CancelCompletion();
            UpdateConnectionControls();
            _=RefreshDatabasePicker();
        }
        catch(Exception ex){_vm.Log(ex.Message);ResetDatabasePickerSelection();}
    }
    private void ChangeSchema(object? sender,SelectionChangedEventArgs e)
    {
        if(_loadingSchemas||SchemaPicker.SelectedItem is not string schema||schema==_vm.Tab?.Schema)return;
        try{
            if(!FlushGridEdits())throw new InvalidOperationException("请完成当前单元格输入。");
            _vm.SelectSchema(schema);
            CancelCompletion();_objectSuggestions.Clear();_columnSuggestions.Clear();
            UpdateConnectionControls();
        }
        catch(Exception ex){_vm.Log(ex.Message);_loadingSchemas=true;try{SchemaPicker.SelectedItem=_vm.Tab?.Schema;}finally{_loadingSchemas=false;}}
    }
    private async void ReloadDatabases(object? sender,RoutedEventArgs e)=>await RefreshDatabasePicker(true);
    private ConnectionProfile RequireContext(bool database)
    {
        if(_vm.Busy)throw new InvalidOperationException("请等待当前任务结束。");
        var p=_vm.CurrentProfile??throw new InvalidOperationException("请先选择连接。");
        if(_vm.IsClosed(p))throw new InvalidOperationException("请先打开连接。");
        if(database&&string.IsNullOrWhiteSpace(p.Database))throw new InvalidOperationException("请先选择数据库。");return p;
    }
    private async Task RefreshConnectionsPreservingStateAsync()
    {
        foreach(var node in _vm.Nodes.Where(n=>n.IsConnection&&n.Loaded&&!_vm.IsClosed(n.Profile)).ToArray())
            await RefreshObjects(node.Profile);
        if(_vm.Connection is not null&&!_vm.IsClosed(_vm.Connection))await RefreshDatabasePicker(true);
        _vm.Log("连接与对象已刷新。");
    }
    private async Task RefreshObjects(ConnectionProfile profile,string? database=null)
    {
        _vm.CancelObjectPaging(profile.Id);
        _objectSuggestions.Clear();_columnSuggestions.Clear();
        await RefreshDatabasePicker(true);
        foreach(var node in _vm.Nodes.Where(n=>n.Profile.Id==profile.Id).ToArray()){
            var openDatabases=node.Children.Where(c=>c.IsDatabase&&c.IsOpen).Select(c=>c.Database).Where(d=>d is not null).ToHashSet();
            if(database is not null)openDatabases.Add(database);
            node.Loaded=false;await _vm.ExpandAsync(node);
            foreach(var dbNode in node.Children.Where(c=>c.IsDatabase&&c.Database is not null&&openDatabases.Contains(c.Database)).ToArray())await _vm.ExpandAsync(dbNode);
        }
    }
    private async void CreateDatabase(object? sender,RoutedEventArgs e)
    {
        try{
            var profile=RequireContext(false);await using var provider=DbProviderFactory.Create(profile);
            var dialog=DialogUi.Dialog("新建数据库 · "+profile.Name,600,400);dialog.CanResize=false;
            var name=new TextBox{Watermark="数据库名称"};var preview=new TextBox{IsReadOnly=true,AcceptsReturn=true,Height=96,FontFamily=new Avalonia.Media.FontFamily("Consolas,monospace")};var status=DialogUi.Status();
            var create=new Button{Content="创建",MinWidth=88};create.Classes.Add("primary");
            var body=new StackPanel{Margin=new Thickness(24,20)};
            body.Children.Add(new TextBlock{Text="将执行 CREATE DATABASE；名称不能为空。",Classes={"hint"},Margin=new Thickness(0,0,0,16)});
            body.Children.Add(DialogUi.Field("数据库名称",name));
            body.Children.Add(new TextBlock{Text="预览",Classes={"hint"},Margin=new Thickness(0,4,0,6)});
            body.Children.Add(preview);
            dialog.Content=DialogUi.Shell("新建数据库",profile.Name,body,DialogUi.Footer(status,DialogUi.Secondary("取消",()=>dialog.Close(),88),create));
            name.TextChanged+=(_,_)=>{try{preview.Text=DatabaseDdl.CreateDatabase(provider,profile.Kind,name.Text??"");status.Text="";}catch(Exception ex){preview.Text="";status.Text=ex.Message;}};
            create.Click+=async(_,_)=>{
                try{var database=DatabaseDdl.Name(name.Text);var sql=DatabaseDdl.CreateDatabase(provider,profile.Kind,database);create.IsEnabled=false;
                    if(await _vm.ExecuteDdlAsync(profile,sql)){dialog.Close();await RefreshObjects(profile);if(_vm.Connection?.Id==profile.Id&&FlushGridEdits()){try{_vm.SelectDatabase(database);}catch(Exception ex){_vm.Log(ex.Message);}}await RefreshDatabasePicker();}
                    else status.Text=_vm.Status;
                }catch(Exception ex){status.Text=ex.Message;}finally{create.IsEnabled=true;}
            };
            await dialog.ShowDialog(this);
        }catch(Exception ex){_vm.Log(ex.Message);}
    }
    private async void CreateTable(object? sender,RoutedEventArgs e)
    {
        try{await CreateTableAsync(RequireContext(true));}catch(Exception ex){_vm.Log(ex.Message);}
    }
    private async Task CreateTableAsync(ConnectionProfile profile)
    {
        await using var provider=DbProviderFactory.Create(profile);
        var defaultSchema=profile.Kind==DatabaseKind.PostgreSQL
            ?(string.IsNullOrWhiteSpace(profile.Schema)?_vm.SelectedSchema(profile.Id,profile.Database):profile.Schema)
            :profile.Schema;
        await new ObjectDesignerWindow(provider,profile.Kind,profile.Database,null,async sql=>{
            if(!await _vm.ExecuteDdlAsync(profile,sql))return false;await RefreshObjects(profile,profile.Database);return true;
        },true,defaultSchema).ShowDialog<string?>(this);
    }
    private (ConnectionProfile Profile,DbObject Table) SelectedTable()
    {
        var p=RequireContext(true);
        if(ObjectTree.SelectedItem is ObjectNode{Object:{} obj} node&&node.Profile.Id==p.Id&&obj.Kind is "表" or "普通表" or "子表" or "超级表")return (DbMink.ViewModels.MainViewModel.CloneForDatabase(node.Profile,node.Database),obj);
        if(_vm.Tab?.Table is {} table&&table.Kind is "表" or "普通表" or "子表" or "超级表")return(p,table);
        throw new InvalidOperationException("请先在对象树选择数据表。");
    }
    private async void RenameTable(object? sender,RoutedEventArgs e)
    {
        try{
            var (profile,table)=SelectedTable();await RenameTableAsync(profile,table);
        }catch(Exception ex){_vm.Log(ex.Message);}
    }
    private async Task RenameTableAsync(ConnectionProfile profile,DbObject table)
    {
        try{
            if(_vm.Busy||_vm.IsClosed(profile))throw new InvalidOperationException("请先打开连接并等待当前任务完成。");
            if(!FlushGridEdits())return;_vm.EnsureObjectHasNoDrafts(profile,table);
            if(profile.Kind==DatabaseKind.TDengine)throw new NotSupportedException("TDengine 当前不支持表重命名。");
            await using var provider=DbProviderFactory.Create(profile);
            var dialog=DialogUi.Dialog("重命名表 · "+table.Name,560,280);dialog.CanResize=false;
            var name=new TextBox{Text=table.Name,Watermark="新表名"};var status=DialogUi.Status();var rename=new Button{Content="重命名",MinWidth=88};rename.Classes.Add("primary");
            var subtitle=string.IsNullOrWhiteSpace(table.Schema)?table.Database+"."+table.Name:table.Database+"."+table.Schema+"."+table.Name;
            var body=new StackPanel{Margin=new Thickness(24,20)};body.Children.Add(DialogUi.Field("新表名",name));
            dialog.Content=DialogUi.Shell("重命名表",subtitle,body,DialogUi.Footer(status,DialogUi.Secondary("取消",()=>dialog.Close(),88),rename));
            rename.Click+=async(_,_)=>{try{_vm.EnsureObjectHasNoDrafts(profile,table);rename.IsEnabled=false;if(await _vm.ExecuteDdlAsync(profile,DatabaseDdl.RenameTable(provider,profile.Kind,table,name.Text??""))){_vm.InvalidateObject(profile,table);dialog.Close();await RefreshObjects(profile,table.Database);if(TableCatalogPanel.IsVisible)await ShowTableCatalog();}else status.Text=_vm.Status;}catch(Exception ex){status.Text=ex.Message;}finally{rename.IsEnabled=true;}};await dialog.ShowDialog(this);
        }catch(Exception ex){_vm.Log(ex.Message);}
    }
    private async void DropTable(object? sender,RoutedEventArgs e)
    {
        try{
            var (profile,table)=SelectedTable();await DropTableAsync(profile,table);
        }catch(Exception ex){_vm.Log(ex.Message);}
    }
    private async Task DropTableAsync(ConnectionProfile profile,DbObject table)
    {
        if(!FlushGridEdits())return;_vm.EnsureObjectHasNoDrafts(profile,table);
        if(!await Confirm($"永久删除 {table.Database}.{table.Schema}.{table.Name} 及其全部数据？此操作不可撤销。"+(table.Kind=="超级表"?"该超级表的所有子表也会受影响。":""),"永久删除"))return;
        _vm.EnsureObjectHasNoDrafts(profile,table);await using var provider=DbProviderFactory.Create(profile);
        if(await _vm.ExecuteDdlAsync(profile,DatabaseDdl.DropTable(provider,table))){_vm.InvalidateObject(profile,table);await RefreshObjects(profile,table.Database);if(TableCatalogPanel.IsVisible)await ShowTableCatalog();}
    }
}
