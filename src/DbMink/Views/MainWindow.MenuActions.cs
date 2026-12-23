using Avalonia.Controls;
using Avalonia.Interactivity;
using DbMink.Models;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    internal void ExecuteMenuAction(string action)
    {
        if(OwnedWindows.Any(window=>window.IsVisible))return;
        var args=new RoutedEventArgs();
        switch(action)
        {
            case "NewConnection":NewConnection(this,args);break;
            case "OpenConnection":ConnectDatabase(this,args);break;
            case "CloseConnection":DisconnectDatabase(this,args);break;
            case "EditConnection":EditConnection(this,args);break;
            case "CopyConnection":CopyConnection(this,args);break;
            case "DeleteConnection":DeleteConnection(this,args);break;
            case "NewQuery":NewQuery(this,args);break;
            case "OpenScript":OpenScript(this,args);break;
            case "SaveScript":SaveScript(this,args);break;
            case "CloseTab":CloseTab(this,args);break;
            case "RunSql":RunSql(this,args);break;
            case "RunSelectionSql":RunSelectionSql(this,args);break;
            case "RunCurrentStatement":RunCurrentStatement(this,args);break;
            case "StopSql":StopSql(this,args);break;
            case "FormatSql":FormatSql(this,args);break;
            case "ShowCompletionMenu":ShowCompletionMenu(this,args);break;
            case "ExportResult":ExportResult(this,args);break;
            case "ShowHistory":ShowHistory(this,args);break;
            case "WorkspaceBackup":WorkspaceBackup(this,args);break;
            case "FindObject":FindObject(this,args);break;
            case "NextTab":SelectRelativeTab(1);break;
            case "PreviousTab":SelectRelativeTab(-1);break;
            case "DesignCurrentTable":DesignCurrentTable(this,args);break;
            case "ShowManual":ShowManual(this,args);break;
            case "ShowShortcuts":ShowShortcuts(this,args);break;
            case "ToggleSidebar":ToggleSidebar(this,args);break;
            case "ToggleEditor":ToggleEditor(this,args);break;
            case "ToggleLogs":ToggleLogs(this,args);break;
            case "ToggleFocusMode":ToggleFocusMode(this,args);break;
            case "ToggleTheme":ToggleTheme(this,args);break;
            case "ShowCatalog":ShowCatalog(this,args);break;
            case "RefreshCurrent":_=RefreshCurrent();break;
            case "CreateDatabase":CreateDatabase(this,args);break;
            case "CreateTable":CreateTable(this,args);break;
            case "ShowTemplates":ShowTemplates(this,args);break;
            case "ExplainSql":ExplainSql(this,args);break;
            case "OpenChart":OpenChart(this,args);break;
            case "OpenDatabaseTools":OpenDatabaseTools(this,args);break;
            case "ShowSettings":ShowSettings(this,args);break;
            case "CheckForUpdates":CheckForUpdates(this,args);break;
        }
    }
    private async void RefreshFromMenu(object? sender,RoutedEventArgs e)=>await RefreshCurrent();
    private void NextTabFromMenu(object? sender,RoutedEventArgs e)=>SelectRelativeTab(1);
    private void PreviousTabFromMenu(object? sender,RoutedEventArgs e)=>SelectRelativeTab(-1);
    private async void DesignCurrentTable(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy)return;
        if(_vm.Tab?.IsCatalogTab==true || TableCatalogPanel.IsVisible){OpenCatalogDesign(sender,e);return;}
        if(_vm.Tab is {IsStructureTab:true}){DesignStructureTabTable(sender,e);return;}
        if(_vm.Tab is {Table:{} table,Connection:{} profile} && IsTableObject(table) && !_vm.IsClosed(profile))
            await OpenDesigner(profile,table);
        else _vm.Log("请先打开要设计的表。");
    }
    internal void UpdateMenuState()
    {
        if(FileNewQuery is null)return;
        void Enable(MenuItem item,string id,bool enabled){
            item.IsEnabled=enabled;
            App.UpdateMacCommand(id,enabled);
        }
        bool idle=!_vm.Busy;
        bool sqlKind=_vm.Connection?.Kind != DatabaseKind.Redis;
        bool connected=idle && sqlKind && _vm.Connection is {} c && !_vm.IsClosed(c);
        bool page=idle && sqlKind && _vm.Tab is {IsCatalogTab:false,IsStructureTab:false,IsRedisBrowserTab:false,IsRedisConsoleTab:false};
        FileNewQuery.Header=sqlKind?"新建查询":"新建命令行";
        bool script=page && SqlEditor.Document.TextLength>0;
        bool results=page && _vm.Tab?.Result is {Columns.Count:>0};
        var table=_vm.Tab?.IsCatalogTab==true?TableCatalogGrid.SelectedItem as DbObject:(_vm.Tab?.Table??_vm.Tab?.StructureObject);
        Enable(FileNewQuery,"query.new",idle);
        Enable(FileOpenScript,"query.open",idle);
        Enable(FileSaveScript,"query.save",page);
        Enable(FileCloseQuery,"query.close",idle&&_vm.HasTab);
        Enable(FileOpenConnection,"connection.open",idle && _vm.Connection is {} profile && !_vm.IsOpen(profile));
        Enable(FileCloseConnection,"connection.close",idle && _vm.Connection is {} pc && _vm.IsOpen(pc));
        Enable(FileEditConnection,"connection.edit",idle&&_vm.Connection!=null);
        Enable(FileCopyConnection,"connection.copy",idle&&_vm.Connection!=null);
        Enable(FileDeleteConnection,"connection.delete",idle&&_vm.Connection!=null);
        Enable(QueryRunMenuItem,"query.execute",script&&connected);
        Enable(QueryRunSelectionMenuItem,"query.executeSelection",script&&connected&&SqlEditor.SelectionLength>0);
        Enable(QueryRunCurrentMenuItem,"query.executeCurrent",script&&connected);
        Enable(QueryStopMenuItem,"query.stop",!idle);
        Enable(QueryFormatMenuItem,"query.format",script);
        Enable(QueryCompletionMenuItem,"query.complete",page);
        Enable(QueryExportMenuItem,"query.export",results);
        Enable(ToolsExplain,"query.explain",script&&connected);
        ExplainSqlButton.IsEnabled=script&&connected;
        RunAllMenuItem.IsEnabled=script&&connected;
        RunSelectionMenuItem.IsEnabled=script&&connected&&SqlEditor.SelectionLength>0;
        RunCurrentMenuItem.IsEnabled=script&&connected;
        Enable(ToolsChart,"tools.chart",results);
        Enable(ToolsDesign,"table.design",connected&&sqlKind&&table is not null&&IsTableObject(table));
        Enable(ToolsCreateTable,"table.create",connected&&sqlKind&&!string.IsNullOrEmpty(_vm.CurrentProfile?.Database));
        Enable(ToolsCreateDatabase,"database.create",connected&&sqlKind);
        Enable(ToolsDatabase,"tools.database",idle&&sqlKind);
        Enable(ViewNextTab,"tabs.next",idle&&_vm.Tabs.Count>1);
        Enable(ViewPreviousTab,"tabs.previous",idle&&_vm.Tabs.Count>1);
        Enable(ViewEditorMenuItem,"view.editor",page);
        Enable(ViewCatalogMenuItem,"view.catalog",ShowTablesButton.IsEnabled);
        Enable(ViewRefreshMenuItem,"view.refresh",idle&&_vm.Connection!=null);
    }
    private async void ShowAbout(object? sender,RoutedEventArgs e)=>await App.ShowAbout(this);
}
