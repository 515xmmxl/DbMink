using System.Data;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.CodeCompletion;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Views;
public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _vm=new();
    private QueryTab? _displayedTab;
    private DataTable? _resultData;
    private ResultRows? _resultRows;
    private string? _sortMember;
    private bool _sortAscending;
    private bool _loading;
    private bool _closingSaved;
    private bool _closingCheck;
    private bool _quitting;
    private Point _dragStart;
    private QueryTab? _dragTab;
    private CompletionWindow? _completion;
    public MainWindow()
    {
        InitializeComponent();DataContext=_vm;InitializeCompletion();InitializeSqlContextMenu();InitWorkbench();InitRedisHost();
        Title=$"{AppInfo.DisplayName} — 数据库工作台";
        AppVersionText.Text=$"{AppInfo.DisplayName} {AppInfo.Version} · 数据库工具";
        HelpAbout.Header=$"关于 {AppInfo.DisplayName}";
        if(OperatingSystem.IsMacOS())AppTitleBar.IsVisible=false;
        AddHandler(KeyDownEvent,WorkspaceKeyDown,Avalonia.Interactivity.RoutingStrategies.Tunnel);
        TableCatalogGrid.AddHandler(PointerPressedEvent,CatalogPointerPressed,RoutingStrategies.Tunnel,handledEventsToo:true);
        TableCatalogGrid.AddHandler(ContextRequestedEvent,CatalogContextRequested,RoutingStrategies.Tunnel,handledEventsToo:true);
        ObjectTree.ContextMenu!.Opening+=(_,_)=>{if(ObjectTree.SelectedItem is ObjectNode selected)BuildTreeContextMenu(selected);};
        ObjectTree.ContainerPrepared+=(_,e)=>PrepareTreeItem(e.Container as TreeViewItem);
        ObjectTree.AddHandler(ScrollViewer.ScrollChangedEvent,TreeScrolled,RoutingStrategies.Bubble,handledEventsToo:true);
        SqlEditor.SyntaxHighlighting=SqlHighlighting.Create(DatabaseKind.MySQL,false);
        SqlEditor.TextChanged+=(_,_)=>{if(!_loading && _displayedTab is not null)_displayedTab.Sql=SqlEditor.Text;};
        _vm.ResultChanged+=ShowResult;
        _vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(MainViewModel.Busy))UpdateEditControls();if(e.PropertyName is nameof(MainViewModel.Busy) or nameof(MainViewModel.ConnectionStatus) or nameof(MainViewModel.Connection))UpdateConnectionControls();if(e.PropertyName==nameof(MainViewModel.HasTab))UpdateWorkspaceState();};
        Closed+=(_,_)=>{_databaseRequest?.Cancel();_schemaRequest?.Cancel();foreach(var tab in _vm.Tabs){ReleaseCatalogTab(tab);ReleaseTableDrawerTab(tab);_vm.ReleaseRedisBrowser(tab);}_vm.CancelObjectPaging();_ = _vm.ReleaseAllRedisSessionsAsync();};
        Results.RowEditEnded+=(_,_)=>UpdateEditControls();
        Results.LoadingRow+=(_,e)=>e.Row.Header=(_gridOwner is {IsTableTab:true} tab?(long)tab.Page*tab.PageSize:0)+e.Row.Index+1;
        Results.SelectionChanged+=(_,_)=>ResultSelectionChanged();
        Results.Sorting+=SortResults;
        Results.LayoutUpdated+=(_,_)=>UpdateResultsFillerMask();
        Results.SizeChanged+=(_,_)=>UpdateResultsFillerMask();
        Results.AddHandler(ContextRequestedEvent,(sender,e)=>{
            _filterSource=e.TryGetPosition(Results,out _)?ItemAt<ResultRow>(e.Source):null;
        },RoutingStrategies.Tunnel,handledEventsToo:true);
        Results.AddHandler(PointerPressedEvent,ResultPointerPressed,RoutingStrategies.Tunnel,handledEventsToo:true);
        InitializeCellEditing();
        UpdateEditControls();
        UpdateWorkspaceState();
        var expansion=TreeViewItem.IsExpandedProperty.Changed.AddClassHandler<TreeViewItem>(async(item,args)=>{
            if(item.DataContext is not ObjectNode node||!item.GetVisualAncestors().Contains(ObjectTree))return;
            node.IsExpanded=item.IsExpanded;
            if(!item.IsExpanded){if(node.IsDatabase)node.IsOpen=false;return;}
            if(node.IsConnection&&!_vm.IsOpen(node.Profile)&&!node.Loaded&&!await EnsureConnectionOpenForTreeAsync(node)){node.IsExpanded=false;return;}
            if(node.IsColumnCategory){await _vm.EnsureColumnCategoryAsync(node);return;}
            if(node.IsLazyCategory){await _vm.EnsureLazyCategoryAsync(node);return;}
            if(!node.Loaded&&!_vm.Busy)await _vm.ExpandAsync(node);
            if(node.IsDatabase)node.IsOpen=true;
        });
        Closed+=(_,_)=>expansion.Dispose();
        // ListBoxItem 会把 PointerPressed 标记为已处理，必须用 Tunnel + handledEventsToo 才能启动标签拖拽
        QueryTabs.AddHandler(PointerPressedEvent,TabsPointerPressed,RoutingStrategies.Tunnel,handledEventsToo:true);
        QueryTabs.AddHandler(PointerMovedEvent,TabsPointerMoved,RoutingStrategies.Tunnel,handledEventsToo:true);
        QueryTabs.AddHandler(DragDrop.DragOverEvent,TabsDragOver);
        QueryTabs.AddHandler(DragDrop.DropEvent,TabsDrop);
        var heartbeat=new Avalonia.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(60)};
        heartbeat.Tick+=async(_,_)=>await _vm.HeartbeatAsync();Closed+=(_,_)=>{heartbeat.Stop();_updates?.Dispose();};
        Opened+=async (_,_)=>{await _vm.InitializeAsync();ApplySettings();ApplySavedWindowState();UpdateWorkspaceState();heartbeat.Start();InitializeUpdates();if(OperatingSystem.IsMacOS())App.RefreshMacMenu(this);};
        Closing+=async (_,e)=>{
            if(_closingSaved)return;e.Cancel=true;
            if(!await PrepareCloseAsync())return;
            _closingSaved=true;Close();
        };
    }
    internal async void RequestQuit()
    {
        if(_quitting||_closingSaved)return;
        _quitting=true;
        try
        {
            if(!await PrepareCloseAsync())return;
            _closingSaved=true;
            foreach(var window in OwnedWindows.ToArray())if(window.IsVisible)window.Close();
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        }
        finally{_quitting=false;}
    }
    private async Task<bool> PrepareCloseAsync()
    {
        _vm.Cancel();
        _vm.CancelObjectPaging();
        if(_vm.Busy){_vm.Log("正在取消当前任务，请等待完成后再关闭窗口。");return false;}
        if(_closingCheck)return false;
        _closingCheck=true;
        try
        {
            if(!FlushGridEdits())return false;
            // Prompt above the active dialog; a modal child would otherwise block or hide the confirmation.
            var owner=OwnedWindows.LastOrDefault(w=>w.IsVisible)??(Window)this;
            if(!await ResolveUnsavedTabsAsync(_vm.Tabs.ToArray(),"退出应用",owner:owner))return false;
            try{
                _vm.Settings.WindowMaximized=WindowState==WindowState.Maximized;
                if(!_vm.Settings.WindowMaximized){_vm.Settings.Width=Width;_vm.Settings.Height=Height;}
                CaptureWorkspaceLayout();await _vm.Store.SaveSettingsAsync(_vm.Settings);
            }
            catch(Exception ex){_vm.Log("布局保存失败："+ex.Message);}
            return true;
        }
        finally{_closingCheck=false;}
    }
    private void ApplySettings()
    {
        RequestedThemeVariant=_vm.Settings.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ApplyWindowGeometry();
        _sidebarWidthBeforeCollapse=Math.Clamp(_vm.Settings.SidebarWidth,180,500);
        WorkspaceGrid.ColumnDefinitions[0].Width=new GridLength(SidebarPanel.IsVisible?_sidebarWidthBeforeCollapse:0);
        SetSqlSize(_vm.Settings.FontSize);SqlEditor.WordWrap=_vm.Settings.WordWrap;SqlEditor.ShowLineNumbers=_vm.Settings.LineNumbers;
        SqlEditor.FontFamily=new Avalonia.Media.FontFamily(_vm.Settings.FontFamily);
        EditorWorkspaceGrid.RowDefinitions[2].Height=new GridLength(Math.Clamp(_vm.Settings.EditorRatio,.2,5),GridUnitType.Star);
        EditorWorkspaceGrid.RowDefinitions[4].Height=new GridLength(1,GridUnitType.Star);
        _expandedEditorHeight=EditorWorkspaceGrid.RowDefinitions[2].Height;_expandedResultsHeight=EditorWorkspaceGrid.RowDefinitions[4].Height;
        if(!EditorPane.IsVisible){EditorWorkspaceGrid.RowDefinitions[2].Height=new GridLength(0);EditorWorkspaceGrid.RowDefinitions[3].Height=new GridLength(0);}
        RefreshShortcuts();ApplyShortcutLabels();
        SqlHighlighting.Apply(SqlEditor,_vm.CurrentProfile?.Kind??DatabaseKind.MySQL,_vm.Settings.Dark,_vm.Settings.HighlightCurrentLine);
        if(StructureDdlEditor is not null&&_vm.Tab?.Connection is {} structureProfile)
            SqlHighlighting.Apply(StructureDdlEditor,structureProfile.Kind,_vm.Settings.Dark,false);
        ApplyTableDrawerSettings();
    }
    private void ApplyWindowGeometry()
    {
        double width=Math.Clamp(_vm.Settings.Width,1040,3840);
        double height=Math.Clamp(_vm.Settings.Height,680,2160);
        var screen=Screens.ScreenFromWindow(this)??Screens.Primary;
        if(screen is not null)
        {
            var area=screen.WorkingArea;
            double scale=screen.Scaling>0?screen.Scaling:1;
            width=Math.Min(width,Math.Max(MinWidth,area.Width/scale));
            height=Math.Min(height,Math.Max(MinHeight,area.Height/scale));
            Width=width;Height=height;
            int x=area.X+(int)Math.Max(0,(area.Width-width*scale)/2);
            int y=area.Y+(int)Math.Max(0,(area.Height-height*scale)/2);
            Position=new PixelPoint(x,y);
        }
        else { Width=width;Height=height; }
    }
    private void ApplySavedWindowState()
    {
        if(Screens.ScreenFromWindow(this) is null&&Screens.Primary is null)return;
        WindowState=_vm.Settings.WindowMaximized?WindowState.Maximized:WindowState.Normal;
    }
    private int Size => int.Parse((PageSize.SelectedItem as ComboBoxItem)?.Content?.ToString()??"100");
    private async void NewConnection(object? sender,RoutedEventArgs e)
    { var profile=await new ConnectionDialog().ShowDialog<ConnectionProfile?>(this);if(profile is not null)await _vm.SaveProfileAsync(profile); }
    private async void EditConnection(object? sender,RoutedEventArgs e)
    { if(_vm.Connection is not {} current){_vm.Log("请先选择连接。");return;}var p=await new ConnectionDialog(current).ShowDialog<ConnectionProfile?>(this);if(p is not null)await _vm.SaveProfileAsync(p,current.Id); }
    private async void CopyConnection(object? sender,RoutedEventArgs e)
    {if(_vm.Connection is not {} current)return;var p=MainViewModel.CloneForDatabase(current,null);p.Id=Guid.NewGuid();p.Name+=" 副本";await _vm.SaveProfileAsync(p);}
    private async void DeleteConnection(object? sender,RoutedEventArgs e)
    {
        if(_vm.Connection is not {} p)return;
        int queries=_vm.SavedQueries.Count(q=>q.ConnectionId==p.Id);
        var note=queries>0?$"\n该连接下的 {queries} 条已保存查询也会一并移除。":"";
        if(!await Confirm($"删除连接“{p.Name}”？数据库中的数据不会被删除。{note}"))return;
        if(!await CloseConnectionAsync(p,deletingConnection:true))return;
        await _vm.DeleteProfileAsync(p);
        UpdateConnectionControls();
        UpdateWorkspaceState();
    }
    private void NewQuery(object? sender,RoutedEventArgs e)
    {
        if(_vm.Connection?.Kind == DatabaseKind.Redis)
        {
            int db = _vm.Tab is {IsRedisBrowserTab:true} or {IsRedisConsoleTab:true} ? _vm.Tab.RedisDbIndex : (int.TryParse(_vm.Connection.Database, out int d) && d>=0 ? d : 0);
            OpenConsoleFlow(_vm.Connection, db);
            return;
        }
        if(_vm.Busy || !FlushGridEdits())return;
        _vm.NewQuery();
        if(!EditorPane.IsVisible){ClearFocusState();SetEditorVisible(true);}
        UpdateWorkspaceState();
        SqlEditor.Focus();
        SqlEditor.SelectAll();
    }
    private async void CloseTab(object? sender,RoutedEventArgs e)=>await CloseCurrentTab();
    private async void CloseTabItem(object? sender,RoutedEventArgs e)
    {
        if(sender is not Control{DataContext:QueryTab tab})return;
        await CloseTabAsync(tab);
    }
    private Task CloseCurrentTab()=>_vm.Tab is {} tab?CloseTabAsync(tab):Task.CompletedTask;
    private async Task CloseTabAsync(QueryTab tab)
    {
        if(_vm.Busy){_vm.Log("请先终止当前查询。");return;}
        bool active=ReferenceEquals(tab,_vm.Tab);
        if(active&&!FlushGridEdits())return;
        if(!await ResolveUnsavedTabsAsync([tab],"关闭标签页"))return;
        RemoveTabs([tab]);
    }
    private void QueryTabsMenuOpening(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        var current=QueryTabs.SelectedItem as QueryTab??_vm.Tab;
        int index=current is null?-1:_vm.Tabs.IndexOf(current);
        bool idle=!_vm.Busy;
        CloseTabMenu.IsEnabled=idle&&index>=0;
        CloseLeftTabsMenu.IsEnabled=idle&&index>0;
        CloseRightTabsMenu.IsEnabled=idle&&index>=0&&index<_vm.Tabs.Count-1;
        CloseOtherTabsMenu.IsEnabled=idle&&_vm.Tabs.Count>1;
        CloseAllTabsMenu.IsEnabled=idle&&_vm.Tabs.Count>0;
    }
    private async void CloseOtherTabs(object? sender,RoutedEventArgs e)
    {
        var current=QueryTabs.SelectedItem as QueryTab??_vm.Tab;
        if(current is null)return;
        await CloseTabsForMenuAsync(_vm.Tabs.Where(t=>!ReferenceEquals(t,current)).ToArray(),"其他标签","关闭其它标签");
    }
    private async void CloseLeftTabs(object? sender,RoutedEventArgs e)
    {
        var current=QueryTabs.SelectedItem as QueryTab??_vm.Tab;
        if(current is null)return;
        int index=_vm.Tabs.IndexOf(current);
        if(index<0)return;
        await CloseTabsForMenuAsync(_vm.Tabs.Take(index).ToArray(),"左侧标签","关闭左侧标签");
    }
    private async void CloseRightTabs(object? sender,RoutedEventArgs e)
    {
        var current=QueryTabs.SelectedItem as QueryTab??_vm.Tab;
        if(current is null)return;
        int index=_vm.Tabs.IndexOf(current);
        if(index<0)return;
        await CloseTabsForMenuAsync(_vm.Tabs.Skip(index+1).ToArray(),"右侧标签","关闭右侧标签");
    }
    private async void CloseAllTabs(object? sender,RoutedEventArgs e)
    {
        await CloseTabsForMenuAsync(_vm.Tabs.ToArray(),"部分标签","全部关闭");
    }
    private async Task CloseTabsForMenuAsync(IReadOnlyList<QueryTab> closing,string scope,string confirmTitle)
    {
        if(_vm.Busy){_vm.Log("请先终止当前查询。");return;}
        var targets=closing.Where(t=>_vm.Tabs.Contains(t)).Distinct().ToArray();
        if(targets.Length==0)return;
        if(!FlushGridEdits())return;
        if(!await ResolveUnsavedTabsAsync(targets,confirmTitle))return;
        RemoveTabs(targets);
    }
    private bool _revertingRedisTab;
    private async void ChangeTab(object? sender,SelectionChangedEventArgs e)
    {
        if(SqlEditor is null)return;
        if(!_revertingRedisTab && _displayedTab is {IsRedisBrowserTab:true} prevRedis && !ReferenceEquals(prevRedis, QueryTabs.SelectedItem) && (prevRedis.IsAuxDirty || _vm.GetRedisBrowser(prevRedis).IsDirtyDraft))
        {
            var target = QueryTabs.SelectedItem as QueryTab;
            if(!await HandleRedisDraftBeforeLeaveAsync(prevRedis, prevRedis.Title))
            {
                _revertingRedisTab = true;
                try { QueryTabs.SelectedItem = _displayedTab; _vm.Tab = _displayedTab; } finally { _revertingRedisTab = false; }
                return;
            }
            _vm.Tab = target;
        }
        if(!FlushGridEdits()){_vm.Tab=_displayedTab;return;}
        CancelCompletion();
        CaptureTabState();
        _displayedTab=QueryTabs.SelectedItem as QueryTab;
        LoadEditor(_displayedTab);
        _vm.SelectTab(_displayedTab);
        UpdateWorkspaceState();
        if(_displayedTab is not null)QueryTabs.ScrollIntoView(_displayedTab);
        _=RefreshDatabasePicker();
    }
    private void SetConnectionContextSilently(ConnectionProfile profile)
    {
        _vm.Connection=profile;
        SqlEditor.SyntaxHighlighting=SqlHighlighting.Create(profile.Kind,_vm.Settings.Dark);
        UpdateConnectionControls();
        _=RefreshDatabasePicker();
    }
    private async void RunSql(object? sender,RoutedEventArgs e)=>await Run();
    private async void RunSelectionSql(object? sender,RoutedEventArgs e)=>await Run(selectionOnly:true);
    private async void RunCurrentStatement(object? sender,RoutedEventArgs e)
    {
        if(RejectSqlOnRedisTab())return;
        if(string.IsNullOrWhiteSpace(SqlEditor.Text)){ReportSqlProblem("请输入要执行的 SQL。");return;}
        try{
            var statement=SqlTools.StatementAt(SqlEditor.Text,SqlEditor.CaretOffset,_vm.CurrentProfile?.Kind??DatabaseKind.MySQL,out int start,out int length);
            if(statement is null){ReportSqlProblem("光标不在可执行的 SQL 语句中。");return;}
            SqlEditor.Select(start,length);
        }catch(FormatException ex){ReportSqlProblem(ex.Message);return;}
        await Run(selectionOnly:true);
    }
    private async void ExplainSql(object? sender,RoutedEventArgs e)
    {
        if(RejectSqlOnRedisTab())return;
        if(string.IsNullOrWhiteSpace(SqlEditor.Text)){ReportSqlProblem("请输入要解释的 SQL。");return;}
        string sql;
        if(!string.IsNullOrWhiteSpace(SqlEditor.SelectedText))sql=SqlEditor.SelectedText;
        else{
            try{
                var statement=SqlTools.StatementAt(SqlEditor.Text,SqlEditor.CaretOffset,_vm.CurrentProfile?.Kind??DatabaseKind.MySQL,out _,out _);
                sql=string.IsNullOrWhiteSpace(statement)?SqlEditor.Text:statement;
            }catch(FormatException){sql=SqlEditor.Text;}
        }
        if(!string.IsNullOrWhiteSpace(sql)&&FlushGridEdits())await _vm.ExplainAsync(sql);
    }
    private async void ConnectDatabase(object? sender,RoutedEventArgs e){await _vm.ConnectAsync();await RefreshDatabasePicker(true);}
    private async void DisconnectDatabase(object? sender,RoutedEventArgs e){if(_vm.Connection is not {} profile)return;await CloseConnectionAsync(profile);}
    private async void OpenChart(object? sender,RoutedEventArgs e)
    {
        if(_vm.Tab?.Result is not {Columns.Count:>0} result){_vm.Log("请先执行查询。");return;}
        var window=new VisualizationWindow();window.ShowChart(result);await window.ShowDialog(this);
    }
    private async void OpenDatabaseTools(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy)return;
        await new DatabaseToolsWindow(_vm.Connections,_vm.CurrentProfile,(sql,profile)=>_vm.NewQuery(sql,profile),initialTable:_vm.Tab?.Table).ShowDialog(this);
    }
    private async Task Run(bool selectionOnly=false)
    {
        if(RejectSqlOnRedisTab())return;
        if(_vm.Tab is {IsCatalogTab:true} or {IsStructureTab:true})
        {
            var ctx=_vm.CurrentProfile??_vm.Connection;
            var queryTab=_vm.Tabs.FirstOrDefault(t=>t.IsQueryTab&&t.Connection?.Id==ctx?.Id&&t.Connection?.Database==ctx?.Database);
            if(queryTab is not null)_vm.Tab=queryTab;else _vm.NewQuery(profile:ctx);
            UpdateWorkspaceState();
        }
        if(!EditorPane.IsVisible)SetEditorVisible(true);
        if(selectionOnly&&string.IsNullOrWhiteSpace(SqlEditor.SelectedText)){ReportSqlProblem("请先在编辑器中选中要执行的 SQL。");return;}
        var sql=selectionOnly?SqlEditor.SelectedText:SqlEditor.Text;
        if(_vm.Busy){ReportSqlProblem("已有任务运行，请等待或终止当前任务。");return;}
        if(string.IsNullOrWhiteSpace(sql)){ReportSqlProblem("请输入要执行的 SQL。");return;}
        var profile=_vm.CurrentProfile;
        if(profile is null){ReportSqlProblem("请先在上方选择连接，再执行 SQL。");return;}
        if(_vm.IsClosed(profile)){ReportSqlProblem("该连接已关闭，请先打开连接再执行 SQL。");return;}
        if(!FlushGridEdits()){TaskLogPanel.IsVisible=true;TaskLogPanel.IsExpanded=true;return;}
        if(_vm.Tab?.Edits is {} edits&&(edits.PendingCount>0||edits.CommitUncertain)){
            ReportSqlProblem("请先提交或撤销数据改动；提交结果未知时，请先核对数据库并重新加载。");return;
        }
        if(_vm.Tab is null)_vm.NewQuery(SqlEditor.Text,profile);
        if(SqlTools.RequiresConfirmation(sql)&&!await Confirm("SQL 包含删除对象或结构的操作，可能永久删除数据。确定执行？","执行删除"))return;
        int baseLine=selectionOnly?SqlEditor.Document.GetLineByOffset(SqlEditor.SelectionStart).LineNumber-1:0;
        if(selectionOnly && profile.Kind==DatabaseKind.MySQL){
            try{
                string delimiter=SqlScript.SelectionDelimiter(SqlEditor.Text,SqlEditor.SelectionStart);
                if(delimiter!=";"){sql="DELIMITER "+delimiter+"\n"+sql;baseLine--;}
            }catch(FormatException ex){ReportSqlProblem(ex.Message);return;}
        }
        await _vm.ExecuteAsync(sql,lineOffset:baseLine);
        UpdateConnectionControls();
        if(_vm.Connection?.Kind==DatabaseKind.PostgreSQL&&_vm.Tab is {IsQueryTab:true})_=RefreshDatabasePicker();
        if(_vm.LastScriptErrorLine is not null||_vm.Status.StartsWith("操作失败：")){TaskLogPanel.IsVisible=true;TaskLogPanel.IsExpanded=true;}
        if(_vm.LastScriptErrorLine is {} line){line=Math.Clamp(line,1,SqlEditor.Document.LineCount);SqlEditor.CaretOffset=SqlEditor.Document.GetLineByNumber(line).Offset;SqlEditor.ScrollToLine(line);}
    }
    private void StopSql(object? sender,RoutedEventArgs e)=>_vm.Cancel();
    private void ToggleTheme(object? sender,RoutedEventArgs e){_vm.Settings.Dark=!_vm.Settings.Dark;ApplySettings();}
    private async void ClearLogs(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy)return;_vm.Logs.Clear();try{await _vm.Store.SaveLogsAsync([]);}catch(Exception ex){_vm.Log("清空日志文件失败："+ex.Message,"Warn");}
    }
    private async void TapNode(object? sender,TappedEventArgs e)
    {
        // The chevron sits outside the header presenter; taps there must only toggle expansion.
        if(e.Source is Control source && source.GetVisualAncestors().Any(a=>a is Panel{Name:"PART_ExpandCollapseChevronContainer"}))return;
        var tapped=ItemAt<ObjectNode>(e.Source);
        if(tapped is {IsLoadMoreHint:true,LoadMoreOf:{} category}){ObjectTree.SelectedItem=tapped;await _vm.LoadMoreObjectPageAsync(category);return;}
        if(tapped is {IsSavedQuery:true} savedQueryNode){if(ObjectTree.SelectedItem!=savedQueryNode)ObjectTree.SelectedItem=savedQueryNode;await OpenSavedQueryAsync(savedQueryNode);return;}
        if(tapped is not {Kind:ObjectNodeKind.Table or ObjectNodeKind.View} node)return;
        if(ObjectTree.SelectedItem!=node)ObjectTree.SelectedItem=node;
        await OpenSelected();
    }
    private async void DoubleTapNode(object? sender,TappedEventArgs e)
    {
        if(e.Source is Control source && source.GetVisualAncestors().Any(a=>a is Panel{Name:"PART_ExpandCollapseChevronContainer"}))return;
        if(ItemAt<ObjectNode>(e.Source) is not {Kind:ObjectNodeKind.Connection or ObjectNodeKind.Database} node)return;
        ObjectTree.SelectedItem=node;
        await OpenSelected();
        await ExpandTreeNodeAsync(node);
    }
    private async Task<bool> EnsureConnectionOpenForTreeAsync(ObjectNode node)
    {
        if(_vm.Busy)return false;
        if(node.Profile.Kind==DatabaseKind.Redis)return _vm.IsOpen(node.Profile)||await _vm.ConnectRedisAsync(node.Profile);
        SetConnectionContextSilently(node.Profile);
        if(!_vm.IsOpen(node.Profile))await _vm.ConnectAsync();
        if(!_vm.IsOpen(node.Profile))return false;
        await RefreshDatabasePicker();
        return true;
    }
    private async void OpenNodeMenu(object? sender,RoutedEventArgs e)=>await OpenSelected();
    private async Task OpenSelected()
    {
        if(ObjectTree.SelectedItem is not ObjectNode node)return;
        if(node.Profile.Kind==DatabaseKind.Redis){await OpenRedisTreeNodeAsync(node);return;}
        if(_vm.Busy)return;
        if(node.IsSavedQuery){await OpenSavedQueryAsync(node);return;}
        if(node.Object is null)
        {
            if(!TryBeginTreeAction())return;
            SetConnectionContextSilently(node.Profile);
            if(node.Database is null)
            {
                if(!_vm.IsOpen(node.Profile))await _vm.ConnectAsync();
                if(_vm.IsOpen(node.Profile)&&!node.Loaded)await _vm.ExpandAsync(node);
                if(node.Loaded)node.IsExpanded=true;
                await RefreshDatabasePicker();
                return;
            }
            if(!_vm.IsOpen(node.Profile))await _vm.ConnectAsync();
            if(!_vm.IsOpen(node.Profile)){_vm.Log("请先打开连接。","Warn");return;}
            if(!node.Loaded)await _vm.ExpandAsync(node);
            if(!node.Loaded)return;
            node.IsOpen=true;node.IsExpanded=true;
            await RefreshDatabasePicker();
            // TDengine 对象树只加载超级表骨架，表列表仍需自行读取；其他库直接复用树中已加载的对象
            var preloaded=node.Profile.Kind==DatabaseKind.TDengine?null:LoadedTreeObjects(node);
            await ShowTableCatalogAsync(MainViewModel.CloneForDatabase(node.Profile,node.Database),preloaded:preloaded);
            return;
        }
        if(!FlushGridEdits())return;
        await _vm.OpenTableAsync(node,Size);
    }
    private async void RefreshTree(object? sender,RoutedEventArgs e)=>await RefreshConnectionsPreservingStateAsync();
    private void PrepareTreeItem(TreeViewItem? item)
    {
        if(item is null)return;
        item.TemplateApplied+=(_,_)=>CompactTreeItem(item);
        item.Loaded+=(_,_)=>CompactTreeItem(item);
        item.ContainerPrepared+=(_,e)=>PrepareTreeItem(e.Container as TreeViewItem);
    }
    private static void CompactTreeItem(TreeViewItem item)
    {
        // Child nodes have their own indentation, even when a hidden sidebar is shown again.
        foreach(var part in item.GetVisualDescendants()){
            if(part is not Control control || control.TemplatedParent!=item)continue;
            if(part is Grid{Name:"PART_Header"} header)header.Margin=new Thickness(item.Level*12,0,0,0);
            else if(part is Panel{Name:"PART_ExpandCollapseChevronContainer"} chevron){chevron.Margin=new Thickness(0);break;}
        }
    }
    private void ShowResult(QueryResult? result)
    {
        _filterSource=null;
        CaptureGridState();
        ResetCellSelection();
        _shownResult=result;
        _gridOwner=_vm.Tab;
        SyncPageControls();
        ResultPicker.IsVisible=_vm.Tab?.ResultSets.Count>1;
        _loadingResults=true;
        ResultPicker.ItemsSource=_vm.Tab?.ResultSets.Select((r,i)=>$"结果 {i+1} · {r.Rows.Count} 行").ToArray();
        ResultPicker.SelectedIndex=_vm.Tab?.ResultIndex??-1;
        ResetResultSearch();
        _loadingResults=false;
        ObserveEditSession(_vm.Tab?.Edits);
        Results.ItemsSource=null;
        _resultRows?.Dispose();_resultRows=null;_sortMember=null;
        Results.Columns.Clear();_resultData=new DataTable();_resultTruncated=false;
        if(result is null){Results.ItemsSource=null;UpdateResultCount();UpdateEditControls();UpdateResultsFillerMask();return;}
        _resultData=_vm.Tab?.Edits?.Data??ResultTable.Create(result);
        _resultData.CaseSensitive=false;_resultTruncated=result.Truncated;
        var previews=_vm.Tab?.PreviewColumns;
        var headerTemplate=this.TryFindResource("ResultColumnHeaderTemplate",out var templateResource)?templateResource as IDataTemplate:null;
        var tableColumns=_vm.Tab?.TableColumns;
        for(int i=0;i<result.Columns.Count;i++){
            var type=_resultData.Columns[i].DataType;
            var converter=type==typeof(DateTime)||type==typeof(DateTimeOffset)||type==typeof(DateOnly)?DateTimeValueConverter.Instance:null;
            var fallbackType=result.Types is { } resultTypes&&i<resultTypes.Count?resultTypes[i]:null;
            Results.Columns.Add(new ResultTextColumn{ColumnIndex=i,Header=new ResultColumnHeader(result.Columns[i],ColumnTypeLabel(result,tableColumns,i,fallbackType)),HeaderTemplate=headerTemplate,DisplayConverter=converter,Previewed=previews?.Contains(i)==true,Binding=new Binding("["+i+"]"){Mode=BindingMode.TwoWay,Converter=converter,ConverterParameter=type},IsReadOnly=_vm.Tab?.Edits is not {} edits || !edits.CanEditColumn(i),CanUserSort=true,SortMemberPath="c"+i,Width=new DataGridLength(150)});
        }
        _resultRows=new ResultRows(_resultData.DefaultView);Results.ItemsSource=_resultRows;
        RestoreGridState(result);
        UpdateSortHeaders(result);
        UpdateResultCount();
        UpdateEditControls();
        UpdateResultsFillerMask();
    }
    private static string ColumnTypeLabel(QueryResult result,IReadOnlyList<ColumnInfo>? tableColumns,int index,Type? fallbackType)
    {
        if(tableColumns is {Count:>0}&&index<tableColumns.Count&&!string.IsNullOrWhiteSpace(tableColumns[index].Type))
            return tableColumns[index].Type;
        if(result.ColumnTypes is {Count:>0}&&index<result.ColumnTypes.Count&&!string.IsNullOrWhiteSpace(result.ColumnTypes[index]))
            return result.ColumnTypes[index].Trim();
        return TypeDisplayName(fallbackType);
    }
    private static string TypeDisplayName(Type? type)
    {
        if(type is null)return "";
        if(type==typeof(string))return "string";
        if(type==typeof(int))return "int";
        if(type==typeof(long))return "long";
        if(type==typeof(short))return "short";
        if(type==typeof(byte))return "byte";
        if(type==typeof(sbyte))return "sbyte";
        if(type==typeof(ushort))return "ushort";
        if(type==typeof(uint))return "uint";
        if(type==typeof(ulong))return "ulong";
        if(type==typeof(bool))return "bool";
        if(type==typeof(decimal))return "decimal";
        if(type==typeof(double))return "double";
        if(type==typeof(float))return "float";
        if(type==typeof(DateTime))return "datetime";
        if(type==typeof(DateTimeOffset))return "datetimeoffset";
        if(type==typeof(DateOnly))return "date";
        if(type==typeof(TimeOnly))return "time";
        if(type==typeof(TimeSpan))return "timespan";
        if(type==typeof(Guid))return "guid";
        if(type==typeof(byte[]))return "binary";
        return type.Name.ToLowerInvariant();
    }
    private bool _fillerMaskVisible;
    private Thickness _fillerMaskMargin;
    private void UpdateResultsFillerMask()
    {
        if(ResultsFillerMask is null||Results is null||!Results.IsVisible)return;
        var columns=DisplayColumns();
        double total=0;
        foreach(var column in columns)total+=Math.Max(0,column.ActualWidth);
        double rowHeader=Results.HeadersVisibility.HasFlag(DataGridHeadersVisibility.Row)?Results.RowHeaderWidth:0;
        double rightInset=0;
        foreach(var bar in Results.GetVisualDescendants().OfType<ScrollBar>())
            if(bar.IsEffectivelyVisible&&bar.Orientation==Orientation.Vertical)rightInset=Math.Max(rightInset,bar.Bounds.Width);
        double available=Math.Max(0,Results.Bounds.Width-rightInset);
        double lastRight=Math.Max(0,rowHeader+total);
        bool show=total>0&&lastRight<available-1;
        var margin=new Thickness(show?lastRight:0,0,show?rightInset:0,0);
        if(show==_fillerMaskVisible&&margin==_fillerMaskMargin)return;
        _fillerMaskVisible=show;_fillerMaskMargin=margin;
        ResultsFillerMask.IsVisible=show;
        ResultsFillerMask.Margin=margin;
    }
    private bool _loadingResults;
    private bool _loadingSearch;
    private string _resultFilter="";
    private bool _resultTruncated;
    private void ResetResultSearch()
    {
        _loadingSearch=true;ResultSearch.Text="";_loadingSearch=false;
        _resultFilter="";ClearResultSearchButton.IsVisible=false;
    }
    private void UpdateResultCount()
    {
        if(_resultData is null){RowCount.Text="0 行";return;}
        int total=_resultData.Rows.Cast<DataRow>().Count(r=>r.RowState!=DataRowState.Deleted);
        int visible=_resultData.DefaultView.Count;
        EmptyResults.IsVisible=visible==0;
        if(visible==0)EmptyResults.Text=_resultFilter.Length>0?"当前结果中没有匹配的记录，请修改或清除搜索条件。":
            _shownResult is null?"执行 SQL 后，结果将在这里显示。":
            _shownResult.Columns.Count==0?(_vm.LastScriptErrorLine is not null?"执行出错，请查看下方任务日志。":$"没有返回数据集 · 受影响 {Math.Max(0,_shownResult.Affected)} 行"):
            _gridOwner?.Filter.Length>0?"没有符合 WHERE 条件的记录。":"没有返回记录。";
        var suffix=_resultTruncated?"（已截断）":"";
        if(_cellSelectionMode && _cellSelection.Count>0)suffix+=$" · 已选 {_cellSelection.Count} 格";
        else if(Results.SelectedItems.Count>1)suffix+=$" · 已选 {Results.SelectedItems.Count}";
        RowCount.Text=visible!=total||_resultFilter.Length>0?$"显示 {visible} / {total} 行{suffix}":$"{total} 行{suffix}";
    }
    private bool ApplyResultFilter(string filter)
    {
        if(_resultData is null)return false;
        try{
            _resultData.DefaultView.RowFilter=filter;
            _resultFilter=filter;
            ClearResultSearchButton.IsVisible=filter.Length>0;
            ResetCellSelection();
            UpdateResultCount();
            UpdateSelectionActionStates();
            return true;
        }catch(Exception ex) when(ex is DataException or InvalidOperationException or FormatException or ArgumentException){
            _vm.Log("结果内筛选条件无效："+ex.Message,"Warn");
            return false;
        }
    }
    private void ResultSearchChanged(object? sender,TextChangingEventArgs e)
    {
        if(_loadingSearch||_resultData is null)return;
        ApplyResultFilter(ResultFilter.Search(_resultData,ResultSearch.Text));
    }
    private void ResultSearchKeyDown(object? sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){e.Handled=true;ClearResultSearch(sender,new RoutedEventArgs());}
        else if(e.Key==Key.Enter){e.Handled=true;if(_resultData is not null)ApplyResultFilter(ResultFilter.Search(_resultData,ResultSearch.Text));}
    }
    private void ClearResultSearch(object? sender,RoutedEventArgs e)
    {
        _loadingSearch=true;ResultSearch.Text="";_loadingSearch=false;
        ApplyResultFilter("");
    }
    private void FilterResultByCell(object? sender,RoutedEventArgs e)
    {
        if(_resultData is null || Results.SelectedItem is not ResultRow row || Results.CurrentColumn is not {} column){_vm.Log("请先选择要筛选的单元格。");return;}
        int index=Results.Columns.IndexOf(column);
        if(index<0)return;
        var filter=ResultFilter.Exact(_resultData,index,row[index]);
        if(filter is null){_vm.Log("二进制字段不支持按单元格值筛选。","Warn");return;}
        _loadingSearch=true;ResultSearch.Text="";_loadingSearch=false;
        if(ApplyResultFilter(filter))_vm.Log($"已按 {(Results.Columns[index] is ResultTextColumn c?c.HeaderName:Results.Columns[index].Header?.ToString())} 列的单元格值筛选结果。");
    }
    private void ChangeResult(object? sender,SelectionChangedEventArgs e)
    {
        if(!_loadingResults && FlushGridEdits())_vm.SelectResult(ResultPicker.SelectedIndex);
    }
    private async void CopyCell(object? sender,RoutedEventArgs e)
    {
        if(Results.SelectedItem is not ResultRow row || Results.CurrentColumn is not {} column || Clipboard is not {} clipboard)return;
        int index=Results.Columns.IndexOf(column);var tab=_vm.Tab;var text=SqlTools.Display(row[index]);
        if(tab?.PreviewColumns?.Contains(index)==true){
            var raw=PreviewedRawValue(tab,row,index);
            if(row.Row.RowState==DataRowState.Added)_vm.Log("新行尚未写入数据库，已复制当前预览内容。","Warn");
            else if(raw is null or DBNull)text="NULL";
            else if(tab.Result is {} result){
                await using var reader=LargeValueReader.Create(tab,result,out var reason);
                if(reader is null)_vm.Log("完整内容读取失败，已复制预览："+reason,"Warn");
                else{
                    var originals=OriginalValues(row.Row);
                    if(reader.IsComplete(originals))text=CopyText(raw);
                    else{
                        try{var values=await reader.ReadAsync(originals,CancellationToken.None);int position=reader.PositionOf(index);if(position>=0)text=CopyText(values[position]);}
                        catch(Exception ex){_vm.Log("完整内容读取失败，已复制预览："+ex.Message,"Warn");}
                    }
                }
            }else _vm.Log("完整内容读取失败，已复制预览：缺少结果信息。","Warn");
        }
        await clipboard.SetTextAsync(text);
    }
    private async void CopyObjectName(object? sender,RoutedEventArgs e)
    {if(ObjectTree.SelectedItem is ObjectNode{Object:{} obj} && Clipboard is not null)await Clipboard.SetTextAsync(obj.ToString());}
    private async void ViewStructure(object? sender,RoutedEventArgs e)
    {
        if(ObjectTree.SelectedItem is not ObjectNode{Object:{} obj} node)return;
        await OpenStructureTabAsync(node.Profile,obj);
    }
    private async void GenerateSelect(object? sender,RoutedEventArgs e)=>await Generate("select");
    private async void GenerateInsert(object? sender,RoutedEventArgs e)=>await Generate("insert");
    private async void GenerateCreate(object? sender,RoutedEventArgs e)=>await Generate("create");
    private async void GenerateIndex(object? sender,RoutedEventArgs e)=>await Generate("index");
    private async Task Generate(string kind)
    {
        if(ObjectTree.SelectedItem is not ObjectNode{Object:{} obj} node)return;
        await _vm.Guard(async ct=>{
            var profile=MainViewModel.CloneForDatabase(node.Profile,node.Database);await using var provider=DbProviderFactory.Create(profile);
            var columns=await provider.ColumnsAsync(obj,ct);
            var sql=kind switch{
                "select"=>provider.PageSql(obj,"",0,Size),
                "insert"=>SqlTools.InsertTemplate(provider,obj,columns),
                "index"=>profile.Kind==DatabaseKind.TDengine ? "-- TDengine 索引语法取决于版本与标签类型，请查阅服务器版本文档。" : $"CREATE INDEX {provider.Quote("idx_"+obj.Name)} ON {provider.Qualified(obj)} ({provider.Quote(columns.First().Name)});",
                _=>SqlTools.CreateTemplate(provider,obj,columns)};
            _vm.NewQuery(sql,profile);
        });
    }
    private async void OpenScript(object? sender,RoutedEventArgs e)
    {
        await _vm.Guard(async ct=>{
            var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="打开 SQL 脚本",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("SQL"){Patterns=["*.sql"]}]});
            if(files.Count==0)return;await using var stream=await files[0].OpenReadAsync();using var reader=new StreamReader(stream);
            _vm.NewQuery(await reader.ReadToEndAsync(ct));_vm.Tab!.Title=files[0].Name;_vm.Tab.FilePath=files[0].TryGetLocalPath();_vm.Tab.SavedSql=_vm.Tab.Sql;
        });
    }
    private async void SaveScript(object? sender,RoutedEventArgs e)
    {
        if(_vm.Tab is not {} tab)return;
        if(tab.SavedQueryId is not null){
            if(await SaveSavedQueryTabAsync(tab))return;
            tab.SavedQueryId=null;
        }
        var sql=tab.Sql;
        await _vm.Guard(async ct=>{
            var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title="保存 SQL 脚本",SuggestedFileName=Path.GetFileName(tab.FilePath)??"query.sql",DefaultExtension="sql"});
            if(file is null)return;
            async Task Write(Stream stream){
                await using var writer=new StreamWriter(stream,new UTF8Encoding(false),leaveOpen:true);
                await writer.WriteAsync(sql.AsMemory(),ct);
                await writer.FlushAsync(ct);
            }
            var path=file.TryGetLocalPath();
            if(path is not null)await AtomicFile.WriteAsync(path,Write,ct);
            else{
                await using var stream=await file.OpenWriteAsync();
                stream.SetLength(0);
                await Write(stream);
            }
            if(tab.IsQueryTab){tab.FilePath=path;tab.Title=file.Name;}
            tab.SavedSql=sql;
            _vm.Log($"脚本已保存 · {file.Name}");
        });
    }
    private async void ExportResult(object? sender,RoutedEventArgs e)
    {
        var tab=_vm.Tab;
        if(tab?.Result is not {} result){_vm.Log("当前没有可导出的查询结果。");return;}
        var needsFull=result.Rows.Count>0 && result.PreviewColumns is {Count:>0};
        if(needsFull){
            var probe=LargeValueReader.Create(tab,result,out var reason);
            if(probe is null){_vm.Log("大字段完整内容无法导出："+reason,"Warn");return;}
            await probe.DisposeAsync();
        }
        await _vm.Guard(async ct=>{
            var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title="导出当前结果（CSV / JSON / SQL / Excel）",SuggestedFileName="result.csv",FileTypeChoices=[new FilePickerFileType("CSV"){Patterns=["*.csv"]},new FilePickerFileType("JSON"){Patterns=["*.json"]},new FilePickerFileType("SQL INSERT"){Patterns=["*.sql"]},new FilePickerFileType("Excel 工作簿"){Patterns=["*.xlsx"]}]});
            if(file is null)return;var path=file.TryGetLocalPath()??throw new InvalidOperationException("请选择本地文件。");
            string format=Path.GetExtension(path).ToLowerInvariant() switch{".json"=>"json",".sql"=>"sql",".xlsx"=>"xlsx",_=>"csv"};
            var selected=result;
            if(needsFull){
                await using var reader=LargeValueReader.Create(tab,result,out var reason)??throw new InvalidOperationException("大字段完整内容无法读取："+reason);
                selected=await reader.ReadFullResultAsync(result,ct);
            }
            var profile=tab.Connection??_vm.Connection??new();DbObject? target=null;
            if(format=="sql"){target=await ChooseExportTarget(profile);if(target is null)return;}
            await using var provider=DbProviderFactory.Create(profile);
            await AtomicFile.WriteAsync(path,stream=>ResultExport.WriteAsync(selected,stream,format,provider,profile.Kind,target,ct),ct);
            _vm.Log($"已导出当前结果 {selected.Rows.Count} 行"+(selected.Truncated?"（不包含被截断的数据）":""));
        });
    }
    private Task<DbObject?> ChooseExportTarget(ConnectionProfile profile)
    {
        var window=DialogUi.Dialog("SQL 导出目标表",520);
        window.SizeToContent=SizeToContent.Height;window.CanResize=false;
        var name=new TextBox{Text=_vm.Tab?.Table?.Name??"exported_result",Watermark="目标表名"};var schema=new TextBox{Text=_vm.Tab?.Table?.Schema??(profile.Kind==DatabaseKind.PostgreSQL?"public":profile.Kind==DatabaseKind.SqlServer?"dbo":""),Watermark="Schema"};
        var panel=new StackPanel();
        panel.Children.Add(DialogUi.Field("Schema",schema));panel.Children.Add(DialogUi.Field("目标表名",name));
        var cancel=DialogUi.Secondary("取消",()=>window.Close((DbObject?)null),88);
        var export=DialogUi.Primary("导出",()=>{if(!string.IsNullOrWhiteSpace(name.Text))window.Close(new DbObject(profile.Database,schema.Text?.Trim()??"",name.Text.Trim(),"表"));},88);
        var body=new Border{Padding=new Thickness(24,20),Child=panel};
        window.Content=DialogUi.Shell("SQL 导出目标表","仅导出当前结果；请填写 INSERT 的目标表。自增与计算列需要在执行脚本前调整。",body,DialogUi.Footer(null,cancel,export));
        return window.ShowDialog<DbObject?>(this);
    }
    private async Task<bool> Confirm(string text,string action="确认")=>await DialogUi.ConfirmAsync(this,text,action);
    private async void ShowManual(object? sender,RoutedEventArgs e)=>await new ManualWindow().ShowDialog(this);
    private async void ShowSettings(object? sender,RoutedEventArgs e)=>await OpenSettings(false);
    private async void ShowShortcuts(object? sender,RoutedEventArgs e)=>await OpenSettings(true);
    private async Task OpenSettings(bool shortcuts)
    {
        var window=new SettingsWindow(_vm.Settings,async()=>{
            if(!_vm.Settings.PersistLogs)await _vm.Store.SaveLogsAsync([]);
            await _vm.Store.SaveSettingsAsync(_vm.Settings);
            ApplySettings();
            if(OperatingSystem.IsMacOS())App.RefreshMacMenu(this);
        },shortcuts);
        await window.ShowDialog(this);
    }
    private static T? ItemAt<T>(object? source) where T:class
    {
        if(source is not Control control)return null;
        return control.DataContext as T ?? control.GetVisualAncestors().OfType<Control>().Select(c=>c.DataContext).OfType<T>().FirstOrDefault();
    }
    private void TreePointerPressed(object? sender,PointerPressedEventArgs e)
    {
        var node=ItemAt<ObjectNode>(e.Source);
        if(e.GetCurrentPoint(ObjectTree).Properties.IsRightButtonPressed){
            if(node is null){ObjectTree.ContextMenu!.ItemsSource=Array.Empty<Control>();return;}
            ObjectTree.SelectedItem=node;BuildTreeContextMenu(node);
        }
    }
    private void TabsPointerPressed(object? sender,PointerPressedEventArgs e)
    {
        _dragStart=e.GetPosition(QueryTabs);_dragTab=ItemAt<QueryTab>(e.Source);
        if(_dragTab is {} middle&&e.GetCurrentPoint(QueryTabs).Properties.IsMiddleButtonPressed){e.Handled=true;_=CloseTabAsync(middle);return;}
    }
    private async void TabsPointerMoved(object? sender,PointerEventArgs e)
    {
        if(_dragTab is not {} tab || !e.GetCurrentPoint(QueryTabs).Properties.IsLeftButtonPressed || Distance(e.GetPosition(QueryTabs),_dragStart)<8)return;
        _dragTab=null;var data=new DataObject();data.Set("DbMink.Tab",_vm.Tabs.IndexOf(tab));await DragDrop.DoDragDrop(e,data,DragDropEffects.Move);
    }
    private void TabsDragOver(object? sender,DragEventArgs e)
    {e.DragEffects=e.Data.Contains("DbMink.Tab") ? DragDropEffects.Move : DragDropEffects.None;e.Handled=true;}
    private void TabsDrop(object? sender,DragEventArgs e)
    {
        if(e.Data.Get("DbMink.Tab") is int from && from>=0 && from<_vm.Tabs.Count)
        {
            int to=TabsDropIndex(from,e.GetPosition(QueryTabs).X);
            if(to>=0 && to!=from)
            {
                var tab=_vm.Tabs[from];
                _vm.Tabs.Move(from,to);
                _vm.Tab=tab;
            }
        }
        e.Handled=true;
    }
    // 按指针位置计算落点：落在哪个标签前半区就插到它前面，落在末尾空白处则放到最后
    private int TabsDropIndex(int from,double pointerX)
    {
        var items=new List<(int Index,double Center)>();
        foreach(var container in QueryTabs.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if(container.DataContext is not QueryTab tab)continue;
            int index=_vm.Tabs.IndexOf(tab);
            var origin=container.TranslatePoint(new Point(0,0),QueryTabs);
            if(index<0||origin is null)continue;
            items.Add((index,origin.Value.X+container.Bounds.Width/2));
        }
        if(items.Count==0)return -1;
        int to=0;
        foreach(var item in items)
            if(item.Index!=from && pointerX>item.Center)to++;
        return Math.Min(to,_vm.Tabs.Count-1);
    }
    private static double Distance(Point a,Point b)=>Math.Abs(a.X-b.X)+Math.Abs(a.Y-b.Y);
    private async void ShowHistory(object? sender,RoutedEventArgs e)
    {
        var window=DialogUi.Dialog("查询历史",960,660,720,480);
        var grid=new Grid{RowDefinitions=new RowDefinitions("Auto,2*,Auto,3*")};
        var search=new TextBox{Watermark="按连接、数据库或 SQL 搜索，按 Enter 载入",Margin=new Thickness(0,0,0,10)};
        var list=new ListBox{Classes={"flat"},Margin=new Thickness(0,0,0,6)};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        list.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<QueryHistoryEntry>((entry,_)=>{
            if(entry is null)return new Border();
            var row=new Grid{ColumnDefinitions=new("108,180,*,74")};
            void Add(int index,string text){
                var cell=new TextBlock{Text=text,FontSize=12,TextTrimming=Avalonia.Media.TextTrimming.CharacterEllipsis,Margin=new Thickness(3,4)};
                Grid.SetColumn(cell,index);row.Children.Add(cell);
            }
            Add(0,entry.ExecutedAt.ToLocalTime().ToString("MM-dd HH:mm:ss"));
            Add(1,entry.ConnectionName+" / "+entry.Database);
            Add(2,entry.Sql[..Math.Min(entry.Sql.Length,256)].ReplaceLineEndings(" "));
            Add(3,entry.Elapsed+" ms");
            return row;
        });
        var status=DialogUi.Status();status.Margin=new Thickness(0,6);
        var sql=new TextBox{AcceptsReturn=true,IsReadOnly=true,FontFamily=new Avalonia.Media.FontFamily("Menlo,Consolas,monospace")};
        Grid.SetRow(list,1);Grid.SetRow(status,2);Grid.SetRow(sql,3);
        grid.Children.Add(search);grid.Children.Add(list);grid.Children.Add(status);grid.Children.Add(sql);
        void Open(){
            if(list.SelectedItem is not QueryHistoryEntry entry)return;
            var profile=_vm.Connections.FirstOrDefault(p=>p.Id==entry.ConnectionId);
            if(profile is null){DialogUi.Error(status,"原连接已删除。可复制 SQL 后另选连接。");return;}
            if(!FlushGridEdits())return;
            _vm.NewQuery(entry.Sql,MainViewModel.CloneForDatabase(profile,entry.Database));window.Close();
        }
        var open=DialogUi.Primary("载入新查询页",Open);
        var copy=DialogUi.Secondary("复制 SQL",async()=>{
            try{if(Clipboard is {} clipboard){await clipboard.SetTextAsync(sql.Text);DialogUi.Info(status,"已复制 SQL。");}}
            catch(Exception ex){DialogUi.Error(status,ex.Message);}
        });
        void UpdateSelection(){
            var entry=list.SelectedItem as QueryHistoryEntry;sql.Text=entry?.Sql??"";
            copy.IsEnabled=open.IsEnabled=entry is not null;
            DialogUi.Info(status,entry is null?"没有匹配的查询。":$"{list.ItemCount} 条记录   ·   {entry.ConnectionName} / {entry.Database}   ·   {entry.Rows} 行   ·   {entry.Elapsed} ms");
        }
        void Filter(){
            var terms=(search.Text??"").Split(' ',StringSplitOptions.RemoveEmptyEntries);
            list.ItemsSource=_vm.History.Where(h=>terms.All(t=>h.ConnectionName.Contains(t,StringComparison.OrdinalIgnoreCase)
                || h.Database.Contains(t,StringComparison.OrdinalIgnoreCase) || h.Sql.Contains(t,StringComparison.OrdinalIgnoreCase))).ToArray();
            list.SelectedIndex=list.ItemCount>0?0:-1;UpdateSelection();
        }
        list.SelectionChanged+=(_,_)=>UpdateSelection();
        list.DoubleTapped+=(_,args)=>{if(ItemAt<QueryHistoryEntry>(args.Source)!=null)Open();};
        search.TextChanged+=(_,_)=>Filter();
        window.KeyDown+=(_,args)=>{
            if(args.Key==Key.Enter && (list.IsKeyboardFocusWithin||search.IsKeyboardFocusWithin)){args.Handled=true;Open();}
            else if(search.IsKeyboardFocusWithin && args.Key is Key.Up or Key.Down && list.ItemCount>0){
                args.Handled=true;list.SelectedIndex=Math.Clamp(list.SelectedIndex+(args.Key==Key.Up?-1:1),0,list.ItemCount-1);list.ScrollIntoView(list.SelectedIndex);
            }
        };
        var clear=DialogUi.Danger("清空历史",async()=>{
            if(!await DialogUi.ConfirmAsync(window,"清空全部查询历史？此操作无法撤销。","清空历史"))return;
            await _vm.Guard(async ct=>{await _vm.Store.SaveHistoryAsync([]);_vm.History.Clear();Filter();});
        });
        clear.IsEnabled=_vm.History.Count>0;
        Filter();
        window.Content=DialogUi.Shell("查询历史","最近 200 条成功查询，载入后可编辑并手动执行。",
            new Border{Padding=new Thickness(24,16),Child=grid},DialogUi.Footer(clear,copy,DialogUi.Secondary("关闭",()=>window.Close()),open));
        window.Opened+=(_,_)=>search.Focus();
        await window.ShowDialog(this);
    }
    private async void ShowTemplates(object? sender,RoutedEventArgs e)
    {
        var templates=new Dictionary<string,string>{
            ["基础查询"]="SELECT * FROM table_name WHERE condition;",
            ["分组统计"]="SELECT category, COUNT(*) AS total\nFROM table_name\nGROUP BY category\nORDER BY total DESC;",
            ["执行计划"]=_vm.Connection?.Kind==DatabaseKind.SqlServer ? "SET SHOWPLAN_TEXT ON;\nGO\n-- 请在服务器支持的批处理中运行待分析 SQL" : _vm.Connection?.Kind==DatabaseKind.SQLite ? "EXPLAIN QUERY PLAN "+SqlEditor.Text : "EXPLAIN "+SqlEditor.Text,
            ["TDengine 最近一小时"]="SELECT * FROM database_name.stable_name\nWHERE ts >= NOW - 1h\nORDER BY ts DESC LIMIT 100;",
            ["TDengine 分钟聚合"]="SELECT _wstart, AVG(value) AS average_value\nFROM database_name.stable_name\nWHERE ts >= NOW - 24h\nINTERVAL(1m);",
            ["TDengine 创建超级表"]="CREATE STABLE database_name.meters (ts TIMESTAMP, current FLOAT, voltage INT)\nTAGS (location BINARY(64), group_id INT);",
            ["TDengine 创建子表"]="CREATE TABLE database_name.meter_001 USING database_name.meters TAGS ('Shanghai', 1);"
        };
        List<SqlTemplate> custom;
        try{custom=await _vm.Store.LoadTemplatesAsync();}catch(Exception ex){_vm.Log("模板读取失败："+ex.Message);return;}
        var builtin=templates.Keys.ToHashSet();foreach(var t in custom)if(!builtin.Contains(t.Name))templates[t.Name]=t.Sql;
        var window=DialogUi.Dialog("SQL 模板",820,640);
        var grid=new Grid{RowDefinitions=new RowDefinitions("Auto,*")};
        var picker=new ComboBox{ItemsSource=templates.Keys,HorizontalAlignment=HorizontalAlignment.Stretch};var text=new TextBox{AcceptsReturn=true,TextWrapping=Avalonia.Media.TextWrapping.Wrap,FontFamily=new Avalonia.Media.FontFamily("Cascadia Code,Consolas,monospace"),Margin=new Thickness(0,12,0,0)};Grid.SetRow(text,1);
        picker.SelectionChanged+=(_,_)=>{if(picker.SelectedItem is string key && templates.TryGetValue(key,out var template))text.Text=template;};picker.SelectedIndex=0;
        var name=new TextBox{Watermark="自定义模板名称",Width=260};var status=DialogUi.Status();
        var save=DialogUi.Secondary("保存模板",async()=>{try{var key=name.Text?.Trim();if(string.IsNullOrEmpty(key)||builtin.Contains(key))throw new ArgumentException("请使用新的自定义名称，内置模板不能覆盖。");var item=new SqlTemplate(key,text.Text??"");var next=custom.Where(t=>t.Name!=key).Append(item).ToList();await _vm.Store.SaveTemplatesAsync(next);custom=next;templates[key]=item.Sql;picker.ItemsSource=templates.Keys.ToArray();picker.SelectedItem=key;DialogUi.Info(status,"自定义模板已加密保存。");}catch(Exception ex){DialogUi.Error(status,ex.Message);}});
        var delete=DialogUi.Danger("删除自定义模板",async()=>{try{var key=picker.SelectedItem?.ToString();if(key is null||builtin.Contains(key) || !await DialogUi.ConfirmAsync(window,$"删除自定义模板“{key}”？","删除模板"))return;var next=custom.Where(t=>t.Name!=key).ToList();await _vm.Store.SaveTemplatesAsync(next);custom=next;templates.Remove(key);picker.ItemsSource=templates.Keys.ToArray();picker.SelectedIndex=0;DialogUi.Info(status,"自定义模板已删除。");}catch(Exception ex){DialogUi.Error(status,ex.Message);}});
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};actions.Children.Add(name);actions.Children.Add(save);actions.Children.Add(delete);
        var head=new StackPanel{Spacing=10};head.Children.Add(picker);head.Children.Add(actions);
        void SyncDelete(){delete.IsEnabled=picker.SelectedItem is string key&&!builtin.Contains(key);}
        picker.SelectionChanged+=(_,_)=>name.Text=picker.SelectedItem?.ToString();
        picker.SelectionChanged+=(_,_)=>SyncDelete();SyncDelete();
        var body=new Border{Padding=new Thickness(24,16),Child=grid};
        grid.Children.Add(head);grid.Children.Add(text);
        var open=DialogUi.Primary("在新查询页中打开",()=>{_vm.NewQuery(text.Text);window.Close();},120);
        window.Content=DialogUi.Shell("SQL 模板","内置模板与加密保存的自定义模板",body,DialogUi.Footer(status,DialogUi.Secondary("关闭",()=>window.Close(),88),open));
        await window.ShowDialog(this);
    }
}