using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;
using DbMink.Views;

namespace DbMink.Checks;

internal static class WorkbenchEnhancementChecks
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;

    public static async Task RunPureAsync(Action<bool, string> check)
    {
        check(TableInfoFormat.Bytes(16384) == "16.00 KB (16,384)", "table info formats byte size like Navicat");
        check(TableInfoFormat.Bytes(0) == "0 bytes (0)" && TableInfoFormat.Bytes((object?)null) == "—", "table info formats zero and missing byte sizes");
        check(TableInfoFormat.Bytes(1024L * 1024) == "1.00 MB (1,048,576)", "table info scales byte units");
        check(TableInfoFormat.Time(new DateTime(2026, 12, 23, 14, 59, 16)) == "2026-12-23 14:59:16", "table info formats timestamps");
        check(TableInfoFormat.Count(1234UL) == "1,234", "table info formats counts with separators");

        var query = new QueryTab();
        check(query.TypeLabel == "查询" && !query.IsRedisTab && !query.IsSavedQueryTab, "query tab exposes query type label");
        query.SavedQueryId = Guid.NewGuid();
        check(query.TypeLabel == "已保存查询" && query.IsSavedQueryTab, "saved query tab exposes saved-query type label");
        var table = new QueryTab { Table = new DbObject("shop", "", "orders", "表") };
        check(table.TypeLabel == "表数据", "table data tab exposes table type label");
        var structure = new QueryTab { StructureObject = new DbObject("shop", "", "orders", "表") };
        check(structure.TypeLabel == "表结构", "structure tab exposes structure type label");
        var catalog = new QueryTab { IsCatalogTab = true };
        check(catalog.TypeLabel == "表列表", "catalog tab exposes list type label");
        var redis = new QueryTab { IsRedisBrowserTab = true };
        var console = new QueryTab { IsRedisConsoleTab = true };
        check(redis.IsRedisTab && redis.TypeLabel == "Key 浏览" && console.TypeLabel == "命令行", "redis tabs expose type labels and redis flag");

        var previousDir = Environment.GetEnvironmentVariable("DBMINK_DATA_DIR");
        Environment.SetEnvironmentVariable("DBMINK_DATA_DIR", Path.Combine(Path.GetTempPath(), "DbMink-pure-" + Guid.NewGuid().ToString("N")));
        try
        {
            var vm = new MainViewModel { Settings = { PersistLogs = false } };
            var profile = new ConnectionProfile { Name = "delete-probe", Kind = DatabaseKind.MySQL, Database = "shop" };
            vm.Connections.Add(profile);
            var tab = new QueryTab { Title = "orders", Connection = profile, Table = new DbObject("shop", "", "orders", "表") };
            vm.Tabs.Add(tab); vm.Tab = tab;
            await vm.DeleteProfileAsync(profile);
            check(!vm.Tabs.Contains(tab) && vm.Tab is null && !vm.Connections.Contains(profile), "deleting a profile also removes tabs that belonged to it");
        }
        finally { Environment.SetEnvironmentVariable("DBMINK_DATA_DIR", previousDir); }
    }

    public static async Task RunUiAsync(MainWindow window, MainViewModel vm, Action<bool, string> check)
    {
        var factoryField = typeof(MainViewModel).GetField("_createProvider", Flags)!;
        var originalFactory = factoryField.GetValue(vm);
        var connected = (HashSet<Guid>)typeof(MainViewModel).GetField("_connected", Flags)!.GetValue(vm)!;
        var disconnected = (HashSet<Guid>)typeof(MainViewModel).GetField("_disconnected", Flags)!.GetValue(vm)!;
        var previousTabs = vm.Tabs.ToArray();
        var previousTab = vm.Tab;
        var previousConnection = vm.Connection;
        var persistLogs = vm.Settings.PersistLogs;
        vm.Settings.PersistLogs = false;
        bool drawerOpen = vm.Settings.TableDrawerOpen;
        double drawerWidth = vm.Settings.TableDrawerWidth;
        int drawerTabIndex = vm.Settings.TableDrawerTab;
        var extraProfiles = new List<ConnectionProfile>();
        var extraSavedQueries = new List<SavedQuery>();
        var tempFiles = new List<string>();
        void Pump() => Dispatcher.UIThread.RunJobs();
        void Render() { window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Pump(); }
        bool WaitUntil(Func<bool> predicate, int timeout = 5000)
        {
            var start = Environment.TickCount64;
            while (Environment.TickCount64 - start < timeout)
            {
                Pump();
                if (predicate()) return true;
                Thread.Sleep(10);
            }
            Pump();
            return predicate();
        }
        void Wait(Task task)
        {
            WaitUntil(() => task.IsCompleted, 8000);
            if (!task.IsCompleted) throw new TimeoutException("task did not finish: " + vm.Status);
            task.GetAwaiter().GetResult();
            Pump();
        }
        T WaitResult<T>(Task<T> task) { Wait((Task)task); return task.Result; }
        void Click(Control control) { control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Render(); }
        Window? WaitDialog(string title)
        {
            WaitUntil(() => window.OwnedWindows.Any(w => w.IsVisible && w.Title == title), 4000);
            return window.OwnedWindows.LastOrDefault(w => w.IsVisible && w.Title == title);
        }
        void ClickDialogButton(Window dialog, string content)
        {
            var button = dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content?.ToString() == content)
                ?? throw new InvalidOperationException("missing dialog button " + content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        Button DialogButton(Window dialog, string content)
            => dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content?.ToString() == content)
                ?? throw new InvalidOperationException("missing dialog button " + content);
        static IEnumerable<TextBlock> LogicalTexts(Control control)
        {
            switch (control)
            {
                case TextBlock text: yield return text; break;
                case Panel panel:
                    foreach (var child in panel.Children.OfType<Control>())
                        foreach (var text in LogicalTexts(child)) yield return text;
                    break;
                case ContentControl { Content: Control inner }:
                    foreach (var text in LogicalTexts(inner)) yield return text;
                    break;
                case Decorator { Child: Control child }:
                    foreach (var text in LogicalTexts(child)) yield return text;
                    break;
            }
        }
        bool HasText(Control control, string text) => LogicalTexts(control).Any(t => t.Text?.Contains(text, StringComparison.Ordinal) == true);
        Task<bool> StartCloseConnection(ConnectionProfile profile, bool deleting)
            => (Task<bool>)typeof(MainWindow).GetMethod("CloseConnectionAsync", Flags)!.Invoke(window, [profile, deleting])!;

        try
        {
            vm.Settings.TableDrawerOpen = false;
            vm.Settings.TableDrawerWidth = 0;
            vm.Settings.TableDrawerTab = 0;
            var provider = new DrawerProvider();
            factoryField.SetValue(vm, new Func<ConnectionProfile, IDbProvider>(_ => provider));
            var profile = new ConnectionProfile { Name = "drawer-probe", Kind = DatabaseKind.MySQL, Database = "shop" };
            extraProfiles.Add(profile);
            vm.Connections.Add(profile);
            connected.Add(profile.Id);
            vm.Connection = profile;
            var table = new DbObject("shop", "", "orders", "表");
            var node = new ObjectNode { Profile = profile, Database = "shop", Object = table, Kind = ObjectNodeKind.Table };
            Wait(vm.OpenTableAsync(node, 50));
            Pump();
            var tableTab = vm.Tab!;
            check(tableTab.IsTableTab && tableTab.TableColumns is { Count: 2 }, "table data tab opens through provider fake");
            var drawer = window.FindControl<Border>("TableDrawer")!;
            var infoContent = window.FindControl<StackPanel>("TableDrawerInfoContent")!;
            var fieldsContent = window.FindControl<StackPanel>("TableDrawerFieldsContent")!;
            var ddlEditor = window.FindControl<TextEditor>("TableDrawerDdlEditor")!;
            var infoPane = window.FindControl<Grid>("TableDrawerInfoPane")!;
            var fieldsPane = window.FindControl<ScrollViewer>("TableDrawerFieldsPane")!;
            var ddlPane = window.FindControl<Grid>("TableDrawerDdlPane")!;
            check(!drawer.IsVisible, "table drawer starts hidden by default");
            Render();
            var infoButton = window.FindControl<Button>("TableInfoButton")!;
            check(infoButton.IsVisible && infoButton.Content is Avalonia.Controls.Shapes.Path
                && infoButton.GetVisualAncestors().OfType<StackPanel>().Any(p => p.Name == "ResultToolsPanel"),
                "table info toggle is an icon-only button placed in right result tools");
            var tableActions = window.FindControl<StackPanel>("TableActions")!;
            var actionNames = tableActions.Children.OfType<Control>().Select(c => c.Name).ToArray();
            check(Array.IndexOf(actionNames, "FilterTableButton") < Array.IndexOf(actionNames, "SortMenuButton")
                && Array.IndexOf(actionNames, "SortMenuButton") < Array.IndexOf(actionNames, "RefreshPageButton"),
                "sort menu moves left after filter button");
            var resultTools = window.FindControl<StackPanel>("ResultToolsPanel")!;
            check(!resultTools.Children.OfType<Button>().Any(b => b.Name == "SortMenuButton"),
                "sort menu is removed from right result tools");
            Click(infoButton);
            check(drawer.IsVisible && vm.Settings.TableDrawerOpen, "table info button opens drawer and remembers preference");
            var resultsArea = window.FindControl<Grid>("ResultsArea")!;
            double expectedDrawerWidth = resultsArea.Bounds.Width > 0
                ? Math.Clamp(Math.Round(resultsArea.Bounds.Width * 0.42), 320, 640)
                : 480;
            check(resultsArea.ColumnDefinitions[2].MinWidth == 320 && resultsArea.ColumnDefinitions[2].Width.Value == expectedDrawerWidth && expectedDrawerWidth > 440,
                "table drawer defaults to a proportional wider width");
            var drawerTaskOrder = window.FindControl<StackPanel>("TableDrawerTabs")!.Children.OfType<Button>().Select(b => b.Name).ToArray();
            check(drawerTaskOrder.SequenceEqual(["TableDrawerInfoTab", "TableDrawerDdlTab", "TableDrawerFieldsTab"]),
                "drawer tab order shows DDL before field info");
            check(WaitUntil(() => ddlEditor.Text?.Contains("CREATE TABLE", StringComparison.Ordinal) == true && HasText(infoContent, "InnoDB")),
                "drawer loads table info, fields and DDL from provider");
            Render();
            check(window.FindControl<TextBlock>("TableDrawerTitle")!.Text == "orders" && HasText(infoContent, "订单表") && HasText(infoContent, "5"),
                "drawer shows table name, comment and estimated rows");
            check(HasText(fieldsContent, "id") && HasText(fieldsContent, "主键") && HasText(fieldsContent, "varchar(64)") && HasText(fieldsContent, "名称"),
                "drawer field info shows types, tags and comments");
            Click(window.FindControl<Button>("TableDrawerFieldsTab")!);
            check(fieldsPane.IsVisible && !infoPane.IsVisible && !ddlPane.IsVisible, "drawer switches to field info tab");
            Click(window.FindControl<Button>("TableDrawerDdlTab")!);
            var copyDdl = window.FindControl<Button>("TableDrawerCopyDdlButton")!;
            check(ddlPane.IsVisible && copyDdl.IsVisible && copyDdl.IsEnabled, "drawer switches to DDL tab with copy action enabled");
            Click(copyDdl);
            var copyLogged = WaitUntil(() => vm.Logs.Any(l => l.Contains("已复制 DDL")), 2000);
            var pumpEnd = Environment.TickCount64 + 180;
            while (Environment.TickCount64 < pumpEnd) { Pump(); Thread.Sleep(3); }
            Pump();
            var copiedText = window.Clipboard!.GetTextAsync().GetAwaiter().GetResult();
            check(copyLogged && copiedText?.Contains("CREATE TABLE", StringComparison.Ordinal) == true,
                "drawer copies DDL to clipboard");
            Click(window.FindControl<Button>("TableDrawerInfoTab")!);
            Click(window.FindControl<Button>("TableDrawerCountButton")!);
            check(WaitUntil(() => window.FindControl<TextBlock>("TableDrawerCountText")!.Text?.Contains("5") == true && !vm.Busy),
                "drawer counts exact rows on demand");
            provider.Info = new TableInfo(provider.Info.Entries, "订单表 v2");
            Click(window.FindControl<Button>("TableDrawerRefreshButton")!);
            check(WaitUntil(() => HasText(infoContent, "订单表 v2")), "drawer refresh reloads table info");
            check(provider.InfoCalls >= 2, "drawer refresh invokes provider again");

            // 关闭脏查询标签：取消保留，不保存关闭
            var dirtyQuery = new QueryTab { Title = "dirty-query", Connection = profile, Sql = "SELECT 2;", SavedSql = "SELECT 1;" };
            vm.Tabs.Add(dirtyQuery); vm.Tab = dirtyQuery; Pump();
            var closeTabMethod = typeof(MainWindow).GetMethod("CloseTabAsync", Flags)!;
            var tabCancelTask = (Task)closeTabMethod.Invoke(window, [dirtyQuery])!;
            var tabCancelDialog = WaitDialog("未保存的修改");
            check(tabCancelDialog is not null, "closing dirty query tab opens three-choice dialog");
            if (tabCancelDialog is not null) ClickDialogButton(tabCancelDialog, "取消");
            Wait(tabCancelTask);
            check(vm.Tabs.Contains(dirtyQuery), "canceling close keeps dirty query tab");
            var tabDiscardTask = (Task)closeTabMethod.Invoke(window, [dirtyQuery])!;
            var tabDiscardDialog = WaitDialog("未保存的修改");
            if (tabDiscardDialog is not null) ClickDialogButton(tabDiscardDialog, "不保存");
            Wait(tabDiscardTask);
            check(!vm.Tabs.Contains(dirtyQuery), "discarding close removes dirty query tab");
            vm.SelectTab(tableTab); Pump(); Render();

            // 标签类型图标：表数据、查询、表结构、表列表、Redis 各显示不同徽标
            vm.NewQuery(profile: profile);
            var createdQuery = vm.Tab!;
            var structureTab = new QueryTab { Title = "表结构 · orders", Connection = profile, StructureObject = table };
            var catalogTab = new QueryTab { Title = "表列表 · shop", Connection = profile, IsCatalogTab = true };
            var redisTab = new QueryTab { Title = "Key 浏览 · db0", Connection = profile, IsRedisBrowserTab = true };
            vm.Tabs.Add(structureTab); vm.Tabs.Add(catalogTab); vm.Tabs.Add(redisTab);
            vm.Tab = createdQuery; Pump(); Render();
            var tabList = window.FindControl<ListBox>("QueryTabs")!;
            bool Badge(QueryTab tab, string name)
            {
                Render();
                var item = tabList.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.DataContext, tab));
                return item is not null && item.GetVisualDescendants().OfType<Border>().Any(b => b.Name == name && b.IsVisible);
            }
            check(Badge(createdQuery, "TabBadgeQuery"), "query tab renders query badge");
            check(Badge(tableTab, "TabBadgeTable"), "table tab renders table badge");
            check(Badge(structureTab, "TabBadgeStructure"), "structure tab renders structure badge");
            check(Badge(catalogTab, "TabBadgeCatalog"), "catalog tab renders list badge");
            check(Badge(redisTab, "TabBadgeRedis"), "redis tab renders redis badge");
            var allTabsButton = window.FindControl<Button>("AllTabsButton")!;
            allTabsButton.Flyout!.ShowAt(allTabsButton); Pump(); Render();
            var flyoutStack = (StackPanel)((Flyout)allTabsButton.Flyout!).Content!;
            var openTabs = flyoutStack.Children.OfType<ListBox>().FirstOrDefault(l => l.Name == "OpenTabsList");
            check(openTabs?.ItemsSource?.Cast<QueryTab>().Any(t => t == redisTab && t.TypeLabel == "Key 浏览") == true,
                "all-tabs list includes typed tabs with readable type labels");
            allTabsButton.Flyout.Hide(); Pump();
            vm.SelectTab(tableTab); Pump(); Render();
            foreach (var temp in new[] { createdQuery, structureTab, catalogTab, redisTab })
            {
                vm.Tabs.Remove(temp);
                typeof(MainWindow).GetMethod("ReleaseCatalogTab", Flags)!.Invoke(window, [temp]);
                typeof(MainWindow).GetMethod("ReleaseStructureTab", Flags)!.Invoke(window, [temp]);
                typeof(MainWindow).GetMethod("ReleaseTableDrawerTab", Flags)!.Invoke(window, [temp]);
            }
            Pump(); Render();

            // 关闭连接：未提交表数据改动可选保存并提交，随后关闭标签与连接
            var connectionNode = new ObjectNode { Label = profile.Name, Profile = profile, IsConnection = true, Kind = ObjectNodeKind.Connection, Loaded = true, IsExpanded = true, IsOpen = true };
            vm.Nodes.Add(connectionNode); Pump(); Render();
            check(tableTab.Edits is not null, "table tab has edit session");
            tableTab.Edits!.Data.Rows[0][1] = "edited";
            Pump();
            check(tableTab.Edits.PendingCount == 1, "staged cell edit is pending before closing connection");
            var closeTask = StartCloseConnection(profile, false);
            var saveDialog = WaitDialog("未保存的修改");
            check(saveDialog is not null, "closing connection with dirty table tab opens three-choice dialog");
            if (saveDialog is not null)
            {
                check(DialogButton(saveDialog, "保存") is not null && DialogButton(saveDialog, "不保存") is not null && DialogButton(saveDialog, "取消") is not null,
                    "unsaved dialog offers save, discard and cancel");
                check(saveDialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("未提交的数据改动", StringComparison.Ordinal) == true),
                    "unsaved dialog lists dirty tab details");
                ClickDialogButton(saveDialog, "保存");
            }
            check(WaitResult(closeTask), "save choice completes closing connection");
            check(provider.ApplyCount == 1 && !vm.Tabs.Contains(tableTab) && !connected.Contains(profile.Id) && disconnected.Contains(profile.Id),
                "save choice commits table edits, removes connection tabs and disconnects");
            check(!drawer.IsVisible && window.FindControl<TextBlock>("TableDrawerTitle") is not null
                && resultsArea.ColumnDefinitions[2].Width.Value == 0 && resultsArea.ColumnDefinitions[2].MinWidth == 0,
                "closing connection hides the table drawer and gives the grid full width");
            Render();
            var connectionItem = window.FindControl<TreeView>("ObjectTree")!.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(i => ReferenceEquals(i.DataContext, connectionNode));
            check(!connectionNode.IsExpanded && !connectionNode.IsOpen && connectionNode.Children.All(c => c.IsHint) && (connectionItem is null || !connectionItem.IsExpanded),
                "closing connection collapses the object tree chevron");

            // 已保存查询标签：取消 / 保存
            var savedProfile = new ConnectionProfile { Name = "close-probe", Kind = DatabaseKind.MySQL, Database = "shop" };
            extraProfiles.Add(savedProfile);
            vm.Connections.Add(savedProfile); connected.Add(savedProfile.Id); vm.Connection = savedProfile;
            var savedId = Guid.NewGuid();
            var saved = new SavedQuery(savedId, savedProfile.Id, "shop", "报表查询", "SELECT 1;", DateTimeOffset.Now);
            vm.SavedQueries.Add(saved); extraSavedQueries.Add(saved);
            var savedTab = new QueryTab { Title = "报表查询", Connection = savedProfile, SavedQueryId = savedId, Sql = "SELECT 2;", SavedSql = "SELECT 1;" };
            vm.Tabs.Add(savedTab); vm.Tab = savedTab; Pump();
            var cancelTask = StartCloseConnection(savedProfile, false);
            var cancelDialog = WaitDialog("未保存的修改");
            check(cancelDialog is not null, "closing connection with dirty SQL tab opens unsaved dialog");
            if (cancelDialog is not null) ClickDialogButton(cancelDialog, "取消");
            check(!WaitResult(cancelTask) && vm.Tabs.Contains(savedTab) && connected.Contains(savedProfile.Id) && vm.SavedQueries.Single(q => q.Id == savedId).Sql == "SELECT 1;",
                "cancel keeps tab, connection and stored query untouched");
            var saveQueryTask = StartCloseConnection(savedProfile, false);
            var saveQueryDialog = WaitDialog("未保存的修改");
            if (saveQueryDialog is not null) ClickDialogButton(saveQueryDialog, "保存");
            check(WaitResult(saveQueryTask) && vm.SavedQueries.Single(q => q.Id == savedId).Sql == "SELECT 2;" && !vm.Tabs.Contains(savedTab) && disconnected.Contains(savedProfile.Id),
                "save writes dirty saved query, removes tab and disconnects");
            var discardTask = StartCloseConnection(savedProfile, false);
            check(WaitResult(discardTask), "closing already closed connection without tabs succeeds without prompting");

            // 文件脚本标签：不保存 / 另存文件
            var fileProfile = new ConnectionProfile { Name = "file-probe", Kind = DatabaseKind.MySQL, Database = "shop" };
            extraProfiles.Add(fileProfile);
            vm.Connections.Add(fileProfile); connected.Add(fileProfile.Id); vm.Connection = fileProfile;
            var tempFile = Path.Combine(Path.GetTempPath(), "DbMink-close-" + Guid.NewGuid().ToString("N") + ".sql");
            tempFiles.Add(tempFile);
            var fileTab = new QueryTab { Title = "script.sql", FilePath = tempFile, Connection = fileProfile, Sql = "SELECT 42;", SavedSql = "SELECT 1;" };
            vm.Tabs.Add(fileTab); vm.Tab = fileTab; Pump();
            var fileTask = StartCloseConnection(fileProfile, false);
            var fileDialog = WaitDialog("未保存的修改");
            if (fileDialog is not null) ClickDialogButton(fileDialog, "保存");
            check(WaitResult(fileTask) && File.Exists(tempFile) && File.ReadAllText(tempFile) == "SELECT 42;" && !vm.Tabs.Contains(fileTab) && disconnected.Contains(fileProfile.Id),
                "save writes script tab back to its file before closing connection");

            // 未提交表数据改动 + 结果未知：禁止自动保存
            var uncertainProfile = new ConnectionProfile { Name = "uncertain-probe", Kind = DatabaseKind.MySQL, Database = "shop" };
            extraProfiles.Add(uncertainProfile);
            vm.Connections.Add(uncertainProfile); connected.Add(uncertainProfile.Id); vm.Connection = uncertainProfile;
            var uncertainResult = new QueryResult(["id", "name"], [[1, "a"]], 0, false, [typeof(int), typeof(string)]);
            var uncertainColumns = new ColumnInfo[] { new("id", "int", false, true, "", ""), new("name", "varchar(16)", true, false, "", "") };
            var uncertainTab = new QueryTab { Title = "uncertain", Connection = uncertainProfile, Table = new DbObject("shop", "", "uncertain", "表"), TableColumns = uncertainColumns };
            var session = new TableEditSession(uncertainResult, uncertainColumns);
            session.Data.Rows[0][1] = "changed";
            session.CommitUncertain = true;
            uncertainTab.Edits = session;
            vm.Tabs.Add(uncertainTab); vm.Tab = uncertainTab; Pump();
            var uncertainTask = StartCloseConnection(uncertainProfile, false);
            var uncertainDialog = WaitDialog("未保存的修改");
            check(uncertainDialog is not null, "uncertain transaction closes connection with warning dialog");
            if (uncertainDialog is not null)
            {
                check(!DialogButton(uncertainDialog, "保存").IsEnabled, "uncertain transaction disables automatic save");
                check(uncertainDialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("结果未知", StringComparison.Ordinal) == true),
                    "uncertain transaction dialog explains manual verification");
                ClickDialogButton(uncertainDialog, "取消");
            }
            check(!WaitResult(uncertainTask) && vm.Tabs.Contains(uncertainTab) && connected.Contains(uncertainProfile.Id),
                "cancel leaves uncertain transaction tab and connection open");
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.Where(w => w.IsVisible).ToList()) dialog.Close();
            Pump();
            foreach (var tab in vm.Tabs.Where(t => !previousTabs.Contains(t)).ToArray())
            {
                vm.Tabs.Remove(tab);
                ReleaseTab(window, tab);
            }
            if (previousTab is not null && vm.Tabs.Contains(previousTab)) { vm.SelectTab(previousTab); }
            else if (previousTabs.Length > 0) vm.SelectTab(previousTabs[^1]);
            vm.Connection = previousConnection;
            foreach (var profile in extraProfiles) { vm.Connections.Remove(profile); connected.Remove(profile.Id); disconnected.Remove(profile.Id); }
            foreach (var node in vm.Nodes.Where(n => n.IsConnection && n.Profile.Kind == DatabaseKind.MySQL && n.Label.StartsWith("drawer-probe", StringComparison.Ordinal)).ToArray()) vm.Nodes.Remove(node);
            foreach (var saved in extraSavedQueries) vm.SavedQueries.Remove(saved);
            factoryField.SetValue(vm, originalFactory);
            vm.Settings.TableDrawerOpen = drawerOpen;
            vm.Settings.TableDrawerWidth = drawerWidth;
            vm.Settings.TableDrawerTab = drawerTabIndex;
            vm.Settings.PersistLogs = persistLogs;
            foreach (var file in tempFiles) try { File.Delete(file); } catch { }
            Pump();
        }
    }

    private static void ReleaseTab(MainWindow window, QueryTab tab)
    {
        foreach (var name in new[] { "ReleaseCatalogTab", "ReleaseStructureTab", "ReleaseTableDrawerTab" })
            typeof(MainWindow).GetMethod(name, Flags)?.Invoke(window, [tab]);
    }

    private sealed class DrawerProvider : IDbProvider, IEditableDbProvider
    {
        public int ApplyCount;
        public int InfoCalls;
        public int QueryCount;
        public TableInfo Info = new([new("行数（估算）", "5"), new("引擎", "InnoDB")], "订单表");
        public IReadOnlyList<ColumnInfo> Columns =
        [
            new ColumnInfo("id", "int", false, true, "", "主键标识", IsIdentity: true),
            new ColumnInfo("name", "varchar(64)", true, false, "", "名称") { HasDefault = true }
        ];
        public Task TestAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> DatabasesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(["shop"]);
        public Task<IReadOnlyList<DbObject>> ObjectsAsync(string database, CancellationToken ct) => Task.FromResult<IReadOnlyList<DbObject>>([]);
        public Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(DbObject table, CancellationToken ct) => Task.FromResult(Columns);
        public Task<IReadOnlyList<IndexInfo>> IndexesAsync(DbObject table, CancellationToken ct) => Task.FromResult<IReadOnlyList<IndexInfo>>([]);
        public Task<QueryResult> QueryAsync(string sql, int limit, CancellationToken ct)
        {
            QueryCount++;
            if (sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new QueryResult(["COUNT(*)"], [[5L]], 0, false, [typeof(long)]));
            return Task.FromResult(new QueryResult(["id", "name"], [[1, "alpha"], [2, "beta"]], 0, false, [typeof(int), typeof(string)]));
        }
        public string Quote(string name) => "`" + name.Replace("`", "``") + "`";
        public string Qualified(DbObject table) => $"{Quote(table.Database)}.{Quote(table.Name)}";
        public string PageSql(DbObject table, string filter, int page, int size) => "SELECT id, name FROM " + Qualified(table);
        public Task<string> DefinitionAsync(DbObject obj, CancellationToken ct)
            => Task.FromResult("CREATE TABLE `orders` (\n  `id` int NOT NULL,\n  `name` varchar(64) DEFAULT NULL\n);");
        public Task<TableInfo> TableInfoAsync(DbObject table, CancellationToken ct)
        {
            InfoCalls++;
            return Task.FromResult(Info);
        }
        public Task<int> ApplyChangesAsync(DbObject table, IReadOnlyList<RowChange> changes, CancellationToken ct)
        {
            ApplyCount++;
            return Task.FromResult(changes.Count);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
