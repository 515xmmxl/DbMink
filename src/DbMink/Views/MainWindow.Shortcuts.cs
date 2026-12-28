using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DbMink.Models;
using DbMink.Services;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private readonly Dictionary<string,ShortcutAction> _shortcutLookup=new();
    private readonly HashSet<string> _reportedShortcutConflicts=[];

    internal KeyGesture? ShortcutGesture(string actionId)=>ShortcutCatalog.EffectiveGesture(_vm.Settings,actionId);

    // Native menu accelerators fire regardless of focus, so scoped actions stay on the window router.
    internal KeyGesture? NativeShortcutGesture(string actionId)=>
        ShortcutCatalog.Find(actionId)?.Scope==ShortcutScope.Global?ShortcutGesture(actionId):null;

    internal void RefreshShortcuts()
    {
        _shortcutLookup.Clear();
        foreach(var (action,gesture) in ShortcutCatalog.ResolveAll(_vm.Settings))
        {
            var key=ShortcutCatalog.Canonical(gesture);
            if(_shortcutLookup.TryGetValue(key,out var existing))
            {
                if(_reportedShortcutConflicts.Add(key))
                    _vm.Log($"快捷键冲突：{ShortcutCatalog.Describe(gesture)} 同时用于「{existing.Title}」和「{action.Title}」，已保留前者。","Warn");
                continue;
            }
            _shortcutLookup[key]=action;
        }
    }

    private void ApplyShortcutLabels()
    {
        SetGesture(FileNewConnection,"connection.new");SetGesture(FileOpenConnection,"connection.open");SetGesture(FileCloseConnection,"connection.close");
        SetGesture(FileEditConnection,"connection.edit");SetGesture(FileCopyConnection,"connection.copy");SetGesture(FileDeleteConnection,"connection.delete");
        SetGesture(FileNewQuery,"query.new");SetGesture(FileOpenScript,"query.open");SetGesture(FileSaveScript,"query.save");
        SetGesture(FileHistory,"query.history");SetGesture(FileBackup,"connection.backup");
        SetGesture(QueryRunMenuItem,"query.execute");SetGesture(QueryRunSelectionMenuItem,"query.executeSelection");SetGesture(QueryStopMenuItem,"query.stop");
        SetGesture(QueryRunCurrentMenuItem,"query.executeCurrent");SetGesture(ExecuteCurrentEditorSqlMenu,"query.executeCurrent");
        SetGesture(RunAllMenuItem,"query.execute");SetGesture(RunSelectionMenuItem,"query.executeSelection");SetGesture(RunCurrentMenuItem,"query.executeCurrent");
        SetGesture(QueryFormatMenuItem,"query.format");SetGesture(QueryCompletionMenuItem,"query.complete");SetGesture(QueryExportMenuItem,"query.export");
        SetGesture(SuggestEditorSqlMenu,"query.complete");
        ToolTip.SetTip(SuggestSqlButton,ShortcutTip("智能补全","query.complete"));
        SetGesture(ViewFindObjectMenuItem,"view.findObject");
        SetGesture(ViewSidebarMenuItem,"view.sidebar");SetGesture(ViewEditorMenuItem,"view.editor");SetGesture(ViewLogsMenuItem,"view.logs");
        SetGesture(ViewFocusMenuItem,"view.focus");SetGesture(ViewThemeMenuItem,"view.theme");
        SetGesture(ToolsCreateDatabase,"database.create");SetGesture(ToolsCreateTable,"table.create");SetGesture(ToolsTemplates,"query.templates");
        SetGesture(ToolsExplain,"query.explain");SetGesture(ToolsChart,"tools.chart");SetGesture(ToolsDatabase,"tools.database");SetGesture(ToolsSettings,"tools.settings");
        SetGesture(FileCloseQuery,"query.close");
        SetGesture(ViewCatalogMenuItem,"view.catalog");
        SetGesture(ViewRefreshMenuItem,"view.refresh");
        SetGesture(ViewNextTab,"tabs.next");
        SetGesture(ViewPreviousTab,"tabs.previous");
        SetGesture(ToolsDesign,"table.design");
        SetGesture(HelpManual,"help.manual");
        SetGesture(HelpShortcuts,"help.shortcuts");
        SetGesture(HelpUpdate,"tools.update");SetGesture(HelpAbout,"tools.about");
        SetGesture(ExecuteEditorSqlMenu,"query.execute");SetGesture(ExecuteSelectionEditorSqlMenu,"query.executeSelection");SetGesture(FormatEditorSqlMenu,"query.format");

        ToolTip.SetTip(ObjectFilter,ShortcutTip("查找已加载的连接、库或表","view.findObject"));
        ToolTip.SetTip(NewConnectionButton,ShortcutTip("新建数据库连接","connection.new"));
        ToolTip.SetTip(OpenScriptButton,ShortcutTip("打开脚本","query.open"));
        ToolTip.SetTip(HistoryButton,ShortcutTip("查询历史","query.history"));
        ToolTip.SetTip(DatabaseToolsButton,ShortcutTip("数据库工具","tools.database"));
        ToolTip.SetTip(SettingsButton,ShortcutTip("设置","tools.settings"));
        ToolTip.SetTip(ChartButton,ShortcutTip("图表","tools.chart"));
        ToolTip.SetTip(FilterTableButton,ShortcutTip("展开或收起整表筛选","data.filter"));
        ToolTip.SetTip(RefreshPageButton,RefreshActionTip());
        ToolTip.SetTip(AddRowButton,ShortcutTip("新增行","data.addRow"));
        ToolTip.SetTip(DeleteRowButton,ShortcutTip("删除选中行","data.deleteRow"));
        ToolTip.SetTip(CommitEditsButton,ShortcutTip("提交变更","data.commit")+(OperatingSystem.IsMacOS()?" / ⌘S":" / Ctrl+S"));
        ToolTip.SetTip(RevertEditsButton,ShortcutTip("撤销变更","data.revert"));
        SetGesture(ResultViewCellMenuItem,"data.viewCell");
        SetGesture(ResultCopyRowMenuItem,"data.copyRow");
        StartRunKey.Text=ShortcutTip("运行全部","query.execute");
        StartSaveKey.Text=ShortcutTip("保存脚本","query.save");
        StartRefreshKey.Text=ShortcutTip("刷新","view.refresh");
        UpdateMenuState();
        ToolTip.SetTip(NewQueryButton,ShortcutTip("新建查询","query.new"));
        ToolTip.SetTip(ShowTablesButton,ShortcutTip("浏览当前数据库的表","view.catalog"));
        ToolTip.SetTip(ExecuteSqlButton,ShortcutTip("运行编辑器中的全部 SQL","query.execute"));
        ToolTip.SetTip(ExplainSqlButton,ShortcutTip("解释当前语句的执行计划","query.explain"));
        ToolTip.SetTip(StopSqlButton,ShortcutTip("终止当前任务","query.stop"));
        ToolTip.SetTip(FormatSqlButton,ShortcutTip("格式化 SQL","query.format"));
        ToolTip.SetTip(SaveScriptButton,ShortcutTip("保存 SQL","query.save"));
        ToolTip.SetTip(ExportResultButton,ShortcutTip("导出查询结果","query.export"));
        ToolTip.SetTip(SidebarToggleButton,ShortcutTip("显示或隐藏连接侧栏","view.sidebar"));
        ToolTip.SetTip(EditorToggleButton,ShortcutTip("展开或收起 SQL 编辑器","view.editor"));
        ToolTip.SetTip(FocusModeButton,ShortcutTip("隐藏侧栏、SQL 编辑器与日志，将空间留给表数据","view.focus"));
    }

    private void SetGesture(MenuItem item,string actionId)=>item.InputGesture=ShortcutGesture(actionId);
    // 与 RefreshCurrent 的实际分支保持一致，避免“刷新当前页”在不同标签下产生歧义
    private string RefreshActionTip()=>_vm.Tab switch
    {
        {IsCatalogTab:true}=>ShortcutTip("重新加载表列表","view.refresh"),
        {IsStructureTab:true}=>ShortcutTip("重新加载表结构","view.refresh"),
        {IsTableTab:true}=>ShortcutTip("重新加载表数据","view.refresh"),
        _=>ShortcutTip("刷新连接与对象树","view.refresh")
    };

    private string ShortcutTip(string title,string actionId)
    {
        var text=ShortcutCatalog.Describe(ShortcutCatalog.EffectiveText(_vm.Settings,actionId));
        return text=="未设置"?title:$"{title}（{text}）";
    }

    private async void WorkspaceKeyDown(object? sender,KeyEventArgs e)
    {
        if(e.Key==Key.None||IsModifierKey(e.Key))return;
        // 数据表格内 Ctrl+S / ⌘S 直接提交事务，避免触发全局“保存脚本”文件选择框
        if(e.Key==Key.S && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta
            && Results.IsKeyboardFocusWithin && _vm.Tab?.Edits is not null)
        {
            e.Handled=true;
            if(IsWritableSession(out _))CommitDataEdits(sender,new RoutedEventArgs());
            else _vm.Log("当前表格只读或连接已关闭，无法提交变更。","Warn");
            return;
        }
        if(!_shortcutLookup.TryGetValue(ShortcutCatalog.Canonical(e.Key,e.KeyModifiers),out var action))return;
        if(!ShortcutApplies(action.Scope))return;
        e.Handled=true;
        try{await RunShortcutAsync(action.Id);}
        catch(Exception ex){_vm.Log("快捷键执行失败："+ex.Message,"Error");}
    }

    private bool ShortcutApplies(ShortcutScope scope)=>scope switch
    {
        ShortcutScope.Editor=>SqlEditor.IsKeyboardFocusWithin,
        ShortcutScope.Tree=>ObjectTree.IsKeyboardFocusWithin,
        ShortcutScope.Grid=>Results.IsKeyboardFocusWithin,
        ShortcutScope.Browse=>_vm.Tab?.Table is not null,
        _=>true
    };

    private static bool IsModifierKey(Key key)=>key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    private async Task RunShortcutAsync(string id)
    {
        var args=new RoutedEventArgs();
        switch(id)
        {
            case "connection.new":NewConnection(this,args);break;
            case "connection.open":ConnectDatabase(this,args);break;
            case "connection.close":DisconnectDatabase(this,args);break;
            case "connection.edit":SelectTreeConnection();EditConnection(this,args);break;
            case "connection.copy":SelectTreeConnection();CopyConnection(this,args);break;
            case "connection.delete":SelectTreeConnection();DeleteConnection(this,args);break;
            case "database.create":CreateDatabase(this,args);break;
            case "table.create":CreateTable(this,args);break;
            case "connection.backup":WorkspaceBackup(this,args);break;
            case "query.new":NewQuery(this,args);break;
            case "query.open":OpenScript(this,args);break;
            case "query.save":SaveScript(this,args);break;
            case "query.close":CloseTab(this,args);break;
            case "query.execute":if(_vm.Tab?.IsRedisConsoleTab==true){await RunRedisConsoleFromUiAsync();}else await Run();break;
            case "query.executeSelection":await Run(selectionOnly:true);break;
            case "query.executeCurrent":RunCurrentStatement(this,args);break;
            case "query.stop":StopSql(this,args);break;
            case "query.format":FormatSql(this,args);break;
            case "query.complete":await ShowCompletionFromShortcut();break;
            case "query.history":ShowHistory(this,args);break;
            case "query.templates":ShowTemplates(this,args);break;
            case "query.explain":ExplainSql(this,args);break;
            case "query.export":ExportResult(this,args);break;
            case "view.findObject":FindObject(this,args);break;
            case "view.sidebar":ToggleSidebar(this,args);break;
            case "view.editor":ToggleEditor(this,args);break;
            case "view.logs":ToggleLogs(this,args);break;
            case "view.focus":ToggleFocusMode(this,args);break;
            case "view.theme":ToggleTheme(this,args);break;
            case "view.catalog":ShowCatalog(this,args);break;
            case "view.refresh":await RefreshCurrent();break;
            case "tabs.next":SelectRelativeTab(1);break;
            case "tabs.previous":SelectRelativeTab(-1);break;
            case "data.filter":FocusWhereFilter();break;
            case "data.previousPage":PreviousPage(this,args);break;
            case "data.nextPage":NextPage(this,args);break;
            case "data.viewCell":ViewCell(this,args);break;
            case "data.copyRow":CopyRow(this,args);break;
            case "data.addRow":AddDataRow(this,args);break;
            case "data.deleteRow":DeleteDataRow(this,args);break;
            case "data.setNull":SetCellNull(this,args);break;
            case "data.commit":CommitDataEdits(this,args);break;
            case "data.revert":RevertDataEdits(this,args);break;
            case "data.editCell":EditCurrentCell(this,args);break;
            case "data.setValue":SetCellValue(this,args);break;
            case "data.fillDown":FillDown(this,args);break;
            case "data.copySelection":CopySelection(this,args);break;
            case "data.paste":PasteSelection(this,args);break;
            case "tools.chart":OpenChart(this,args);break;
            case "tools.database":OpenDatabaseTools(this,args);break;
            case "table.design":DesignCurrentTable(this,args);break;
            case "help.manual":ShowManual(this,args);break;
            case "help.shortcuts":ShowShortcuts(this,args);break;
            case "tools.settings":ShowSettings(this,args);break;
            case "tools.update":CheckForUpdates(this,args);break;
            case "tools.about":await App.ShowAbout(this);break;
        }
    }

    private void SelectTreeConnection()
    {
        if(ObjectTree.SelectedItem is ObjectNode node)_vm.Connection=node.Profile;
    }

    private async void ShowCompletionMenu(object? sender,RoutedEventArgs e)=>await ShowCompletionFromShortcut();
    private async Task ShowCompletionFromShortcut()
    {
        if(!_vm.HasTab)return;
        if(!EditorPane.IsVisible)SetEditorVisible(true);
        SqlEditor.Focus();
        await ShowCompletion();
    }

    private void SelectRelativeTab(int delta)
    {
        if(_vm.Busy || _vm.Tabs.Count<2||_vm.Tab is not {} current)return;
        int index=_vm.Tabs.IndexOf(current);
        _vm.Tab=_vm.Tabs[(index+delta+_vm.Tabs.Count)%_vm.Tabs.Count];
    }

    private async Task RefreshCurrent()
    {
        if(_vm.Busy)return;
        if(_vm.Tab is {IsCatalogTab:true} catalogTab){await EnsureCatalogLoadedAsync(catalogTab,forceReload:true);return;}
        if(_vm.Tab is {IsStructureTab:true} structureTab){await LoadStructureAsync(structureTab,forceReload:true);return;}
        if(_vm.Tab?.Table is not null){await Browse(_vm.Tab.Page,_vm.Tab.Filter);return;}
        await RefreshConnectionsPreservingStateAsync();
    }

    private void FocusWhereFilter()
    {
        if(_vm.Tab?.Table is null)return;
        SetFilterExpanded(true);
        FilterEditor.UpdateLayout();
        if(WhereFilter.IsVisible){WhereFilter.Focus();WhereFilter.SelectAll();}
        else FilterRows.Children.OfType<FilterRow>().FirstOrDefault()?.FocusInput();
    }
}
