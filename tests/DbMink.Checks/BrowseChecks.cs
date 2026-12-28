using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using AvaloniaEdit;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;
using DbMink.Views;

namespace DbMink.Checks;

internal static class BrowseChecks
{
    private static readonly ColumnInfo[] Columns=[
        new("tenant","int",false,true,"",""),new("id","int",false,true,"",""),
        new("name","varchar(128)",true,false,"",""),new("computed","int",false,false,"","",IsGenerated:true)];
    private static readonly DbObject Table=new("shop","public","orders","表");

    public static async Task Run(Action<bool,string> check)
    {
        const string statement=@"SELECT 'it\'s; ok';";
        check(SqlTools.StatementAt(statement+" SELECT 2;",14,DatabaseKind.MySQL,out _,out _)==statement,
            "current statement ignores semicolons after escaped quotes");
        foreach(var kind in DatabaseKindExtensions.SqlKinds){
            await using var provider=DbProviderFactory.Create(new(){Kind=kind,Database="shop"});
            FilterChecks.CheckDialect(provider,kind,check);
            var query=provider.BuildBrowse(Table,Columns,"tenant = 3",2,500,new("name",true),probeNext:true);
            check(query.Sql.Contains("OFFSET 1000") && (query.Sql.Contains("LIMIT 501") || query.Sql.Contains("FETCH NEXT 501 ROWS")),
                kind+" reads one extra row without changing offsets");
            check(query.Sql.Contains(provider.Quote("name")+" DESC") && query.Sql.Contains("WHERE tenant = 3 ORDER BY"),
                kind+" sorts by a quoted column before pagination");
            if(kind!=DatabaseKind.TDengine){
                var keys=provider.Quote("tenant")+", "+provider.Quote("id");
                check(query.Sql.Contains("DESC, "+keys) && provider.BuildBrowse(Table,Columns,"",0,20).Sql.Contains("ORDER BY "+keys),
                    kind+" uses every primary key as a stable tie breaker");
            }
            bool rejected=false;
            try{provider.BuildBrowse(Table,Columns,"",0,20,new("missing",false));}catch(ArgumentException){rejected=true;}
            check(rejected,kind+" refuses unknown sort columns");
        }
        var profile=new ConnectionProfile {Database="shop",Kind=DatabaseKind.PostgreSQL};
        var probe=new PageProvider(profile);
        var vm=new MainViewModel(_=>probe);
        vm.Settings.PersistLogs=false;
        vm.Connections.Add(profile);
        vm.NewQuery(profile:profile);
        var first=vm.Tab;
        var node=new ObjectNode{Profile=profile,Database=profile.Database,Object=Table};
        probe.Fail=true;
        await vm.OpenTableAsync(node,20);
        check(ReferenceEquals(first,vm.Tab) && vm.Tabs.Count==1,"failed open leaves the active tab intact");
        probe.Fail=false;
        await vm.OpenTableAsync(node,20);
        var tab=vm.Tab!;
        check(tab.HasNextPage && tab.Result is {Truncated:false,Rows.Count:20} && tab.PageSize==20 && tab.Sql.Contains("FETCH NEXT 20 ROWS"),
            "page probe is hidden from display and export");
        await vm.SortTableAsync(new("name",true));
        await vm.BrowseAsync("tenant = 3",1,20);
        check(!tab.HasNextPage && tab.Result!.Rows.Count==20 && tab.Page==1 && tab.Sql.Contains("DESC") && tab.Filter=="tenant = 3",
            "exactly full final page disables next and retains the sort");
        var snapshot=(tab.Page,tab.PageSize,tab.Sql,tab.Filter,tab.Edits,tab.Result,tab.Sort);
        probe.Fail=true;
        await vm.BrowseAsync("invalid",0,50);
        await vm.SortTableAsync(null);
        check(snapshot==(tab.Page,tab.PageSize,tab.Sql,tab.Filter,tab.Edits,tab.Result,tab.Sort),"failed page and sort leave the entire session intact");
        probe.Fail=false;
        probe.Delay=true;
        var pending=vm.BrowseAsync("",0,100);
        vm.Cancel();await pending;
        check(!vm.Busy && !vm.PageLoading && snapshot==(tab.Page,tab.PageSize,tab.Sql,tab.Filter,tab.Edits,tab.Result,tab.Sort),"cancelled page retains the current session");
        probe.Delay=false;
        tab.Edits!.Data.Rows[0][2]="draft";
        await vm.SortTableAsync(null);
        check(tab.Edits.PendingCount==1 && tab.Sort is not null,"sorting cannot overwrite drafts");
        var updated=RowSql.Create(probe,tab,[4,44,"new",5],[3,20,"old",4],true);
        check(updated.Contains("WHERE \"tenant\" = 3 AND \"id\" = 20") && !updated.Contains("computed") && updated.Contains("\"public\".\"orders\""),
            "copy UPDATE uses original composite key and omits generated columns");
        bool blocked=false;
        try{RowSql.Create(probe,new(){Result=tab.Result},[1,2,"name",0],[1,2,"name",0],true);}catch(InvalidOperationException){blocked=true;}
        check(blocked,"copy UPDATE never guesses a primary key for query results");
        vm.RevertEdits();
        vm.SelectDatabase("another");
        check(vm.Tab!=tab && tab.Table==Table && tab.Connection?.Database=="shop" && tab.Page==1 && vm.Tab?.Connection?.Database=="another",
            "database navigation does not repurpose a table tab");
    }

    public static void RunUi(MainWindow window,MainViewModel vm,Action<bool,string> check)
    {
        var editor=window.FindControl<TextEditor>("SqlEditor")!;
        var tab=vm.Tab!;
        var sql=editor.Text;
        editor.Document.Insert(sql.Length," -- test");
        editor.Select(0,6);
        var search=window.FindControl<TextBox>("ResultSearch")!;
        search.Text="Zebra";
        var grid=window.FindControl<DataGrid>("Results")!;
        grid.Columns[1].Width=new DataGridLength(235);
        Dispatcher.UIThread.RunJobs();
        vm.NewQuery();
        var other=vm.Tab!;
        Dispatcher.UIThread.RunJobs();
        check(search.Text=="" && !editor.Document.UndoStack.CanUndo,"new query has independent search and undo state");
        var chooser=window.FindControl<Button>("AllTabsButton")!;
        chooser.Flyout!.ShowAt(chooser);
        Dispatcher.UIThread.RunJobs();
        var tabSearch=window.FindControl<TextBox>("TabSearch")!;
        tabSearch.Text=tab.Title;
        Dispatcher.UIThread.RunJobs();
        var filtered=window.FindControl<ListBox>("OpenTabsList")!;
        check(filtered.ItemCount==1 && filtered.SelectedItem==tab,"open tab search selects the matching tab");
        tabSearch.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Enter});
        Dispatcher.UIThread.RunJobs();
        check(vm.Tab==tab && !chooser.Flyout.IsOpen,"Enter activates a filtered tab and closes the chooser");
        check(editor.SelectionStart==0 && editor.SelectionLength==6 && editor.Document.UndoStack.CanUndo,"switching tabs restores editor selection and history");
        check(search.Text=="Zebra" && ((ResultRows)grid.ItemsSource!).Count==1 && grid.Columns[1].Width.Value==235,
            "switching tabs restores the visible filter and grid widths");
        editor.Document.UndoStack.Undo();
        check(editor.Text==sql && tab.Sql==sql,"undo after a tab switch only affects its own document");
        search.Text="";
        vm.Tabs.Remove(other);
        Dispatcher.UIThread.RunJobs();
        var profile=new ConnectionProfile{Name="PostgreSQL",Kind=DatabaseKind.PostgreSQL,Database="shop"};
        var factory=typeof(MainViewModel).GetField("_createProvider",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
        var original=factory.GetValue(vm);
        var previous=vm.Connection;
        var persist=vm.Settings.PersistLogs;
        void Pump(){
            var deadline=Environment.TickCount64+5000;
            do{Dispatcher.UIThread.RunJobs();if(!vm.Busy&&!vm.PageLoading)return;Thread.Sleep(5);}while(Environment.TickCount64<deadline);
            throw new TimeoutException(vm.Status);
        }
        void Click(string control){
            window.FindControl<Button>(control)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        try{
            vm.Settings.PersistLogs=false;
            var pageProbe=new PageProvider(profile);
            factory.SetValue(vm,new Func<ConnectionProfile,IDbProvider>(_=>pageProbe));
            vm.Connections.Add(profile);vm.RebuildTree();
            var connection=vm.Nodes.Single(n=>n.Profile.Id==profile.Id);
            connection.Children.Clear();connection.Loaded=true;
            var database=new ObjectNode{Profile=profile,Database="shop",Label="shop",Kind=ObjectNodeKind.Database,Loaded=true};
            connection.Children.Add(database);
            var group=new ObjectNode{Profile=profile,Database="shop",Label="public / 表",Kind=ObjectNodeKind.Category,Loaded=true};
            database.Children.Add(group);
            foreach(var name in new[]{"customers","orders","order_items","products","suppliers"})
                group.Children.Add(new(){Profile=profile,Database="shop",Object=Table with{Name=name},Label=name,Kind=ObjectNodeKind.Table,Loaded=true});
            var filter=window.FindControl<TextBox>("ObjectFilter")!;
            var find=ShortcutCatalog.EffectiveGesture(vm.Settings,"view.findObject")!;
            Click("FocusModeButton");
            window.KeyPress(find.Key,(RawInputModifiers)find.KeyModifiers,PhysicalKey.None,null);Pump();
            check(window.FindControl<Border>("EditorPane")!.IsVisible && window.FindControl<Expander>("TaskLogPanel")!.IsVisible,
                "finding an object exits focus mode and restores the query and log panels");
            check(filter.IsKeyboardFocusWithin,"find object shortcut focuses the sidebar");
            filter.Text="shop ord";Pump();
            var matches=window.FindControl<ListBox>("ObjectMatches")!;
            check(matches.ItemCount==2 && vm.Tab==tab,"search across the loaded tree matches database and table terms without navigating");
            window.UpdateLayout();Pump();
            check(matches.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="表")&&matches.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains("›")==true),
                "object search result rows render type tag and breadcrumb path");
            filter.Text="not-here";Pump();
            check(matches.ItemCount==0 && window.FindControl<TextBlock>("ObjectMatchCount")!.Text!.Contains("没有匹配"),"empty search explains that only loaded objects are searched");
            filter.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Escape});Pump();
            check(window.FindControl<TreeView>("ObjectTree")!.IsVisible && filter.Text=="","escape restores the tree");
            var opening=vm.OpenTableAsync(new(){Profile=profile,Database=profile.Database,Object=Table},20);
            Pump();opening.GetAwaiter().GetResult();
            var page=vm.Tab!;
            var size=window.FindControl<ComboBox>("PageSize")!;
            check(window.FindControl<Grid>("BrowseBar")!.IsVisible && size.SelectedIndex==0 && !window.FindControl<Border>("EditorPane")!.IsVisible,
                "table mode shows the correct page size and hides the editor");
            check(window.FindControl<StackPanel>("TableActions")!.IsVisible && !window.FindControl<StackPanel>("QueryActions")!.IsVisible,
                "table toolbar replaces query commands when the editor is hidden");
            pageProbe.Delay=true;
            window.FindControl<Button>("RefreshPageButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            check(vm.PageLoading&&window.FindControl<ListBox>("QueryTabs")!.IsEnabled&&window.FindControl<Grid>("BrowseBar")!.IsEnabled
                &&window.FindControl<DataGrid>("Results")!.IsEnabled,"page loading keeps workspace controls enabled instead of graying them out");
            vm.CancelPageLoad();pageProbe.Delay=false;Pump();
            Click("EditorToggleButton");
            check(window.FindControl<StackPanel>("QueryActions")!.IsVisible,"expanding the table SQL exposes query commands");
            Click("EditorToggleButton");
            FilterChecks.RunUi(window,vm,tab,check,Click,Pump);
            Click("NextPageButton");
            check(page.Page==1 && !window.FindControl<Button>("NextPageButton")!.IsEnabled,"table controls stop at an exact last page");
            size.SelectedIndex=1;Pump();
            check(page.Page==0 && page.PageSize==50 && page.Result!.Rows.Count==50,"changing page size reloads from the first page");
            window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Pump();
            var header=grid.GetVisualDescendants().OfType<DataGridColumnHeader>().Single(c=>c.Content?.ToString()=="name");
            var point=header.TranslatePoint(new Point(30,12),window)!.Value;
            window.MouseDown(point,MouseButton.Left);window.MouseUp(point,MouseButton.Left);Pump();
            check(page.Sort==new BrowseSort("name",false) && page.Sql.Contains("ASC") && grid.Columns[2].Header?.ToString()=="name ↑",
                "header click requests server order and shows the direction");
            var rows=(ResultRows)grid.ItemsSource!;
            window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Pump();
            var cell=grid.GetVisualDescendants().OfType<TextBlock>().First(t=>t.Text=="row 3");
            var target=cell.TranslatePoint(new Point(12,6),window)!.Value;
            window.MouseDown(target,MouseButton.Right);window.MouseUp(target,MouseButton.Right);Pump();
            check(ReferenceEquals(grid.SelectedItem,rows[3]) && grid.CurrentColumn==grid.Columns[2] && grid.ContextMenu!.IsOpen,
                "right click targets the clicked cell before opening its menu");
            var addFilter=window.FindControl<MenuItem>("AddCellFilterMenu")!;
            addFilter.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Pump();
            var cellFilter=window.FindControl<StackPanel>("FilterRows")!.Children.OfType<FilterRow>().Single();
            check(cellFilter.Clause==new FilterClause("name",FilterOp.Equal,"row 3") && page.Filter.Length==0 && page.Result!.Rows.Count==50,
                "right-click builds a draft with the original field name and clicked cell without running a query");
            grid.ContextMenu!.Close();
            Click("ClearFilterButton");
            grid.SelectedItem=rows[3];grid.SelectedItems.Add(rows[1]);Pump();
            var copy=window.FindControl<MenuItem>("CopyMenu")!.Items.OfType<MenuItem>().Single(i=>i.Header?.ToString()?.Contains("含列名")==true);
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Pump();
            var copied=window.Clipboard!.GetTextAsync().GetAwaiter().GetResult();
            check(copied==string.Join(Environment.NewLine,"tenant\tid\tname\tcomputed","3\t1\trow 1\t0","3\t3\trow 3\t0"),"copy with headers follows visible order across multiple selected rows");
            Click("DeleteRowButton");
            var dialog=window.OwnedWindows.Single(w=>w.IsVisible);
            dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content?.ToString()=="标记删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            check(page.Edits?.PendingCount==2 && page.DisplayTitle.EndsWith(" •") && rows.Count==48,"batch deletion is staged and marked in the tab");
            Click("RevertEditsButton");
            check(page.Edits?.PendingCount==0 && rows.Count==50 && page.Title==page.DisplayTitle,"revert restores the entire selected batch");
            Click("ColumnSizeButton");
            check(grid.Columns[0].Width.Value<150 && grid.Columns.All(c=>c.Width.Value>=108),"fit columns measures the visible cells and enforces minimum widths");
            filter.Text="shop orders";Pump();
            filter.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Enter});
            for(int i=0;i<10;i++){Pump();window.UpdateLayout();}
            check(window.FindControl<TreeView>("ObjectTree")!.SelectedItem is ObjectNode{Label:"orders"} && vm.Tab==page,"opening a search hit reveals its path and reuses its existing table");
            page.Edits!.Data.Rows[1][2]="changed";
            Click("ColumnSizeButton");
            Pump();window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Pump();
            check(grid.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="changed" && t.Tag?.ToString()=="changed"),"a modified cell is visually marked");
            if(Environment.GetEnvironmentVariable("DBMINK_TABLE_PREVIEW") is {Length:>0} path){
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();Pump();
                using var frame=window.CaptureRenderedFrame();frame!.Save(path);
            }
            Click("RevertEditsButton");
            check(!grid.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Tag?.ToString()=="changed" || t.Text=="changed"),"revert clears modified-cell markers and edited text");
            var side=window.FindControl<Grid>("WorkspaceGrid")!.ColumnDefinitions[0];
            var originalSide=side.Width;
            var originalWidth=window.Width;
            void Render(){Pump();window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Pump();}
            window.Width=window.MinWidth;
            side.Width=new GridLength(500);
            Render();
            check(search.Bounds.Width>=120 && window.FindControl<StackPanel>("FilterRows")!.GetVisualDescendants().OfType<TextBox>().Any(t=>t.Name=="FilterValue" && t.Bounds.Width>=120),
                "both filters remain usable at minimum window width with a wide sidebar");
            vm.Tab=tab;Render();
            var conn=window.FindControl<Button>("ConnectionPicker")!;
            var db=window.FindControl<ComboBox>("DatabasePicker")!;
            if(Environment.GetEnvironmentVariable("DBMINK_COMPACT_PREVIEW") is {Length:>0} compactPath){
                using var frame=window.CaptureRenderedFrame();frame!.Save(compactPath);
            }
            check(conn.Bounds.Width>=100 && db.Bounds.Width>=100 && search.Bounds.Width>=120,
                "compact query bar leaves room for connection, database and search");
            side.Width=originalSide;window.Width=originalWidth;Render();
            check(window.FindControl<Border>("EditorPane")!.IsVisible,"collapsing the table SQL keeps the query editor visible on return");
            vm.Tab=page;Pump();
            check(size.SelectedIndex==1 && page.Sort?.Column=="name" && grid.Columns[2].Header?.ToString()=="name ↑","tab switch restores server sort and size");
            vm.Tab=tab;vm.Tabs.Remove(page);
        }finally{
            vm.Connection=previous;vm.Connections.Remove(profile);vm.RebuildTree();
            factory.SetValue(vm,original);vm.Settings.PersistLogs=persist;
            Pump();
        }
    }

    private sealed class PageProvider(ConnectionProfile profile):IDbProvider,IEditableDbProvider
    {
        private readonly RelationalProvider _sql=new(profile);
        public bool Fail,Delay;
        public async Task<QueryResult> QueryAsync(string sql,int limit,CancellationToken ct)
        {
            if(Fail)throw new IOException("read failed");
            if(Delay)await Task.Delay(Timeout.Infinite,ct);
            var rows=Enumerable.Range(0,limit).Select(i=>new object?[]{3,i,"row "+i,0}).ToArray();
            return new(Columns.Select(c=>c.Name).ToArray(),rows,0,sql.Contains("OFFSET 0 ROWS"));
        }
        public Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(DbObject table,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ColumnInfo>>(Columns);
        public BrowseQuery BuildBrowse(DbObject table,IReadOnlyList<ColumnInfo> columns,string filter,int page,int size,BrowseSort? sort=null,bool probeNext=false)
            =>_sql.BuildBrowse(table,columns,filter,page,size,sort,probeNext);
        public string Quote(string name)=>_sql.Quote(name);
        public string Qualified(DbObject table)=>_sql.Qualified(table);
        public string PageSql(DbObject table,string filter,int page,int size)=>_sql.PageSql(table,filter,page,size);
        public Task<int> ApplyChangesAsync(DbObject table,IReadOnlyList<RowChange> changes,CancellationToken ct)=>throw new NotSupportedException();
        public Task TestAsync(CancellationToken ct)=>Task.CompletedTask;
        public Task<IReadOnlyList<string>> DatabasesAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<string>>([profile.Database]);
        public Task<IReadOnlyList<DbObject>> ObjectsAsync(string db,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<IndexInfo>> IndexesAsync(DbObject table,CancellationToken ct)=>throw new NotSupportedException();
        public ValueTask DisposeAsync()=>_sql.DisposeAsync();
    }
}