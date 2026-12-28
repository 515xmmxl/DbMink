using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private sealed class CatalogEntry
    {
        public IReadOnlyList<DbObject> Tables = [];
        public string Filter = "";
        public ConnectionProfile? Profile;
        public bool HasLoaded;
        public bool Loading;
        public string? Error;
        public int Version;
        public CancellationTokenSource? Cancellation;
        public Task? LoadTask;
    }

    private readonly ConditionalWeakTable<QueryTab, CatalogEntry> _catalogEntries = new();
    private QueryTab? _catalogShownTab;
    private bool _restoringCatalogFilter;

    private IReadOnlyList<DbObject> _catalogTables = [];
    private ConnectionProfile? _catalogProfile;
    private bool _catalogLoading;
    private string? _catalogError;
    private bool _catalogHasLoaded;

    private CatalogEntry GetCatalogEntry(QueryTab tab)
    {
        var entry = _catalogEntries.GetOrCreateValue(tab);
        entry.Profile ??= tab.Connection;
        return entry;
    }

    private void ApplyCatalogTabToPanel(QueryTab tab, bool force = false)
    {
        if (!tab.IsCatalogTab) return;
        var entry = GetCatalogEntry(tab);
        if (_catalogShownTab != tab || force)
        {
            _catalogShownTab = tab;
            _catalogTables = entry.Tables;
            _catalogProfile = tab.Connection ?? entry.Profile;
            _catalogHasLoaded = entry.HasLoaded;
            _catalogLoading = entry.Loading;
            _catalogError = entry.Error;
            _restoringCatalogFilter = true;
            try { TableCatalogFilter.Text = entry.Filter; }
            finally { _restoringCatalogFilter = false; }
            if (tab.Connection is { } p) TableCatalogTitle.Text = $"{p.Name} / {p.Database}";
        }
        else
        {
            _catalogProfile = tab.Connection ?? entry.Profile;
            _catalogLoading = entry.Loading;
            _catalogError = entry.Error;
            _catalogHasLoaded = entry.HasLoaded;
            _catalogTables = entry.Tables;
        }
        ApplyCatalogFilter();
        if (!entry.HasLoaded && !entry.Loading && entry.Error is null) _ = EnsureCatalogLoadedAsync(tab);
    }

    private void ReleaseCatalogTab(QueryTab tab)
    {
        if (_catalogShownTab == tab) _catalogShownTab = null;
        if (!_catalogEntries.TryGetValue(tab, out var entry)) return;
        entry.Version++;
        entry.Cancellation?.Cancel();
        entry.Cancellation = null;
        entry.LoadTask = null;
        _catalogEntries.Remove(tab);
    }

    private static bool IsCatalogObject(DbObject obj) => obj.Kind is "表" or "视图" or "普通表" or "子表" or "超级表";

    // 双击数据库节点时对象树已加载完整对象列表，直接复用可避免再查一次元数据
    private static IReadOnlyList<DbObject> LoadedTreeObjects(ObjectNode node)
        => node.Children.SelectMany(category => category.Children)
            .Select(item => item.Object)
            .Where(obj => obj is not null && IsCatalogObject(obj))
            .Cast<DbObject>()
            .DistinctBy(obj => (obj.Schema, obj.Name, obj.Kind))
            .ToArray();

    private Task EnsureCatalogLoadedAsync(QueryTab tab, bool forceReload = false)
    {
        if (!tab.IsCatalogTab || tab.Connection is not { } profile) return Task.CompletedTask;
        var entry = GetCatalogEntry(tab);
        if (entry.LoadTask is { IsCompleted: false } running) return running;
        if (!forceReload && entry.HasLoaded && entry.Error is null)
        {
            if (ReferenceEquals(_vm.Tab, tab)) ApplyCatalogTabToPanel(tab, force: true);
            return Task.CompletedTask;
        }
        entry.LoadTask = RunCatalogLoadAsync(tab, entry, profile);
        return entry.LoadTask;
    }

    private async Task RunCatalogLoadAsync(QueryTab tab, CatalogEntry entry, ConnectionProfile profile)
    {

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var previous = entry.Cancellation;
        entry.Cancellation = cts;
        previous?.Cancel();
        var ct = cts.Token;
        int version = ++entry.Version;
        entry.Loading = true;
        entry.Error = null;
        entry.Profile = profile;
        if (ReferenceEquals(_vm.Tab, tab)) ApplyCatalogTabToPanel(tab, force: true);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await using var provider = _vm.CreateProvider(profile);
            var objects = await provider.ObjectsLiteAsync(profile.Database, ct);
            if (version != entry.Version || ct.IsCancellationRequested) return;
            entry.Tables = objects.Where(IsCatalogObject)
                .OrderBy(o => o.Schema).ThenBy(o => o.Name).ToArray();
            entry.HasLoaded = true;
            _vm.Log($"表列表已加载 · {entry.Tables.Count} 个表与视图 · {watch.ElapsedMilliseconds} ms");
        }
        catch (OperationCanceledException)
        {
            if (version != entry.Version) return;
            entry.Error = "加载超时，请点击刷新重试。";
            _vm.Log("表列表" + entry.Error, "Warn");
        }
        catch (Exception ex)
        {
            if (version != entry.Version) return;
            entry.Error = "表列表加载失败，请点击刷新重试：" + ex.Message;
            _vm.Log("表列表加载失败：" + ex.Message, "Warn");
        }
        finally
        {
            if (version == entry.Version)
            {
                entry.Loading = false;
                if (ReferenceEquals(entry.Cancellation, cts)) entry.Cancellation = null;
                if (ReferenceEquals(_vm.Tab, tab)) ApplyCatalogTabToPanel(tab, force: true);
            }
            cts.Dispose();
        }
    }

    private Task ShowTableCatalog() => ShowTableCatalogAsync(_vm.CurrentProfile, forceReload: true);

    private async Task ShowTableCatalogAsync(ConnectionProfile? profile, bool retargetCurrent = false, bool forceReload = false, IReadOnlyList<DbObject>? preloaded = null)
    {
        if (profile is null || string.IsNullOrWhiteSpace(profile.Database))
        {
            _vm.Log("请先打开连接并选择数据库。");
            return;
        }
        if (_vm.IsClosed(profile)) { _vm.Log("请先打开连接再查看表列表。", "Warn"); return; }
        if (!FlushGridEdits()) return;

        var target = MainViewModel.CloneForDatabase(profile, profile.Database);
        QueryTab? tab;
        bool dbChanged = false;
        if (retargetCurrent && _vm.Tab is { IsCatalogTab: true } current)
        {
            dbChanged = current.Connection?.Database != target.Database;
            tab = current;
            tab.Connection = target;
            tab.Title = "表列表 · " + target.Database;
            var entry = GetCatalogEntry(tab);
            entry.Cancellation?.Cancel();
            entry.Version++;
            entry.LoadTask = null;
            entry.Tables = [];
            entry.Filter = "";
            entry.HasLoaded = false;
            entry.Error = null;
            if (_catalogShownTab == tab) { _catalogTables = []; _catalogHasLoaded = false; _catalogError = null; }
        }
        else
        {
            tab = _vm.Tabs.FirstOrDefault(t => t.IsCatalogTab && t.Connection?.Id == target.Id && t.Connection.Database == target.Database);
            if (tab is null)
            {
                tab = new QueryTab { Title = "表列表 · " + target.Database, Connection = target, IsCatalogTab = true };
                _vm.Tabs.Add(tab);
            }
        }

        if (!ReferenceEquals(_vm.Tab, tab))
        {
            _vm.Tab = tab;
            if (!ReferenceEquals(_vm.Tab, tab)) _vm.SelectTab(tab);
        }
        if (preloaded is not null)
        {
            var entry = GetCatalogEntry(tab);
            entry.Cancellation?.Cancel();
            entry.Version++;
            entry.LoadTask = null;
            entry.Loading = false;
            entry.Error = null;
            entry.Tables = preloaded.Where(IsCatalogObject).OrderBy(o => o.Schema).ThenBy(o => o.Name).ToArray();
            entry.HasLoaded = true;
        }
        ApplyCatalogTabToPanel(tab, force: true);
        await EnsureCatalogLoadedAsync(tab, forceReload: forceReload || dbChanged);
    }

    private void CloseCatalog()
    {
        if (_vm.Tab is { IsCatalogTab: true } tab) _ = CloseTabAsync(tab);
        else { _catalogShownTab = null; UpdateWorkspaceState(); }
    }

    private void UpdateCatalogSummary()
    {
        var count = TableCatalogGrid.ItemsSource?.Cast<DbObject>().Count() ?? 0;
        var hint = _catalogProfile?.Kind == DatabaseKind.TDengine ? " · TDengine 子表请在对象树中按超级表查看" : "";
        TableCatalogSummary.Text = (_catalogError ?? (_catalogLoading ? "正在加载表列表…" : _catalogTables.Count == 0 ? "此数据库暂无表或视图。" : count == 0 ? "没有匹配的表，请修改或清空筛选条件。" : $"显示 {count} / {_catalogTables.Count} 个表与视图 · 双击或按 Enter 打开，右键查看属性")) + hint;
    }

    private void ApplyCatalogFilter()
    {
        var text = TableCatalogFilter.Text?.Trim() ?? "";
        TableCatalogGrid.ItemsSource = _catalogTables.Where(o => $"{o.Name} {o.Schema} {o.Kind}".Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        UpdateCatalogSummary();
        if (_catalogShownTab is { } shown) GetCatalogEntry(shown).Filter = TableCatalogFilter.Text ?? "";
    }

    private void FilterTableCatalog(object? sender, TextChangedEventArgs e)
    {
        if (_restoringCatalogFilter || TableCatalogGrid is null || TableCatalogSummary is null) return;
        ApplyCatalogFilter();
    }

    private async void ReloadTableCatalog(object? sender, RoutedEventArgs e)
    {
        if (_vm.Tab is { IsCatalogTab: true } tab) await EnsureCatalogLoadedAsync(tab, forceReload: true);
        else await ShowTableCatalogAsync(_vm.CurrentProfile, forceReload: true);
    }

    private void HideTableCatalog(object? sender, RoutedEventArgs e) => CloseCatalog();
    private async void ShowCatalog(object? sender, RoutedEventArgs e) => await ShowTableCatalog();
    private void ClearCatalogFilter(object? sender, RoutedEventArgs e) { TableCatalogFilter.Text = ""; TableCatalogFilter.Focus(); }

    private async void CatalogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; HideTableCatalog(sender, new RoutedEventArgs()); }
        else if (e.Key == Key.Enter && sender == TableCatalogGrid) { e.Handled = true; await OpenCatalogSelection(); }
        else if (e.Key == Key.F5) { e.Handled = true; ReloadTableCatalog(sender, e); }
    }

    private async void OpenCatalogTable(object? sender, TappedEventArgs e) => await OpenCatalogSelection();
    private async void OpenCatalogSelection(object? sender, RoutedEventArgs e) => await OpenCatalogSelection();

    private DbObject? _catalogPointerTarget;
    private void CatalogPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(TableCatalogGrid).Properties.IsRightButtonPressed) return;
        _catalogPointerTarget = ItemAt<DbObject>(e.Source);
        if (_catalogPointerTarget is { } table) TableCatalogGrid.SelectedItem = table;
    }

    private void CatalogContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        var table = e.TryGetPosition(TableCatalogGrid, out _) ? _catalogPointerTarget : TableCatalogGrid.SelectedItem as DbObject;
        if (table is null || _catalogProfile is null || _catalogLoading) return;
        TableCatalogGrid.SelectedItem = table;
        var profile = _catalogProfile;
        bool available = !_vm.Busy && !_vm.IsClosed(profile);
        bool isTable = IsTableObject(table);
        bool truncatable = available && profile.Kind != DatabaseKind.TDengine && isTable;
        var node = new ObjectNode { Profile = profile, Database = table.Database, Object = table, Label = table.Name, Loaded = true, Kind = table.Kind == "视图" ? ObjectNodeKind.View : ObjectNodeKind.Table };
        var open = new MenuItem { Header = isTable ? "打开表" : "打开视图", IsEnabled = available };
        open.Click += async (_, _) => { if (_vm.Busy || _vm.IsClosed(profile)) return; await _vm.OpenTableAsync(node, Size); };
        var properties = new MenuItem { Header = "表结构", IsEnabled = available };
        properties.Click += async (_, _) => await OpenStructureTabAsync(profile, table);
        var design = new MenuItem { Header = "设计表", IsEnabled = available && isTable };
        design.Click += async (_, _) => await OpenDesigner(profile, table);
        var newTable = new MenuItem { Header = "新建表", IsEnabled = available };
        newTable.Click += async (_, _) => await CreateTableForContextAsync(node);
        var rename = new MenuItem { Header = "重命名", IsEnabled = available && profile.Kind != DatabaseKind.TDengine && isTable };
        rename.Click += async (_, _) => await RenameTableAsync(profile, table);
        var delete = new MenuItem { Header = isTable ? "删除表" : "删除视图", IsEnabled = available && isTable };
        delete.Click += async (_, _) => await DropTableAsync(profile, table);
        var clear = new MenuItem { Header = "清空表", IsEnabled = truncatable };
        clear.Click += async (_, _) => await ClearTableAsync(node, false);
        var truncate = new MenuItem { Header = "截断表", IsEnabled = truncatable };
        truncate.Click += async (_, _) => await ClearTableAsync(node, true);
        var copyTable = BuildCopyTableMenu(node, truncatable);
        var permissions = new MenuItem { Header = "设置权限", IsEnabled = truncatable };
        permissions.Click += async (_, _) => await SetPermissionsAsync(node);
        var import = new MenuItem { Header = "导入向导…", IsEnabled = available && isTable };
        import.Click += async (_, _) => await OpenDatabaseToolsTab(6, node);
        var export = new MenuItem { Header = "导出向导…", IsEnabled = available && isTable };
        export.Click += async (_, _) => await OpenDatabaseToolsTab(5, node);
        var dump = BuildDumpMenu(node, available && isTable && profile.Kind != DatabaseKind.TDengine);
        var maintenance = BuildMaintenanceMenu(node, table, available && isTable);
        var copy = new MenuItem { Header = "复制表名" };
        copy.Click += async (_, _) => { if (Clipboard is not null) await Clipboard.SetTextAsync(table.ToString()); };
        var refresh = new MenuItem { Header = "刷新", IsEnabled = available };
        refresh.Click += (_, _) => ReloadTableCatalog(null, new RoutedEventArgs());
        var menu = TableCatalogGrid.ContextMenu!;
        var commands = new List<Control> { open, design, newTable, properties, rename, delete, new Separator(), clear, truncate, copyTable, permissions, new Separator(), import, export, dump };
        if (maintenance is not null) commands.Add(maintenance);
        commands.Add(new Separator()); commands.Add(copy); commands.Add(refresh);
        menu.ItemsSource = commands;
        menu.Open(TableCatalogGrid);
    }

    private async void OpenCatalogDesign(object? sender, RoutedEventArgs e)
    {
        if (TableCatalogGrid.SelectedItem is not DbObject table || _catalogProfile is null) { _vm.Log("请先选择数据表。"); return; }
        if (_vm.Busy || _vm.IsClosed(_catalogProfile)) { _vm.Log("请先打开连接并等待当前任务完成。", "Warn"); return; }
        await OpenDesigner(_catalogProfile, table);
    }

    private async Task OpenDesigner(ConnectionProfile profile, DbObject table)
    {
        if (!IsTableObject(table)) { _vm.Log("请选择数据表。"); return; }
        try
        {
            if (!FlushGridEdits()) return;
            _vm.EnsureObjectHasNoDrafts(profile, table);
            await using var provider = DbProviderFactory.Create(profile);
            await new ObjectDesignerWindow(provider, profile.Kind, table.Database, table, async sql =>
            {
                if (!await _vm.ExecuteDdlAsync(profile, sql)) return false;
                _vm.InvalidateObject(profile, table);
                await RefreshObjects(profile, table.Database);
                if (TableCatalogPanel.IsVisible) await ShowTableCatalog();
                await RefreshStructureTabsForTableAsync(profile, table);
                return true;
            }).ShowDialog<string?>(this);
        }
        catch (Exception ex) { _vm.Log(ex.Message); }
    }

    private async void DropCatalogSelection(object? sender, RoutedEventArgs e)
    {
        if (TableCatalogGrid.SelectedItem is not DbObject table || _catalogProfile is null) { _vm.Log("请先选择数据表。"); return; }
        var profile = _catalogProfile;
        if (_vm.Busy || _vm.IsClosed(profile)) { _vm.Log("请先打开连接并等待当前任务完成。", "Warn"); return; }
        if (!FlushGridEdits()) return;
        try
        {
            _vm.EnsureObjectHasNoDrafts(profile, table);
            if (!await Confirm($"永久删除 {table.Database}.{table.Schema}.{table.Name} 及其全部数据？此操作不可撤销。", "永久删除")) return;
            await using var provider = DbProviderFactory.Create(profile);
            if (await _vm.ExecuteDdlAsync(profile, DatabaseDdl.DropTable(provider, table)))
            {
                _vm.InvalidateObject(profile, table);
                await RefreshObjects(profile, table.Database);
                if (TableCatalogPanel.IsVisible) await ShowTableCatalog();
            }
        }
        catch (Exception ex) { _vm.Log(ex.Message); }
    }

    private async void OpenCatalogImport(object? sender, RoutedEventArgs e) => await OpenDatabaseToolsTab(6);
    private async void OpenCatalogExport(object? sender, RoutedEventArgs e) => await OpenDatabaseToolsTab(5);
    private async Task OpenDatabaseToolsTab(int index)
    {
        if (_vm.Busy) return;
        await new DatabaseToolsWindow(_vm.Connections, _vm.CurrentProfile ?? _vm.Connection, (sql, profile) => _vm.NewQuery(sql, profile), index, TableCatalogGrid.SelectedItem as DbObject).ShowDialog(this);
    }
    private async Task OpenDatabaseToolsTab(int index, ObjectNode node)
    {
        if (_vm.Busy) return;
        await new DatabaseToolsWindow(_vm.Connections, MenuProfile(node), (sql, profile) => _vm.NewQuery(sql, profile), index, node.Object).ShowDialog(this);
    }

    private async Task OpenCatalogSelection()
    {
        if (_vm.Busy || _catalogLoading || TableCatalogGrid.SelectedItem is not DbObject table || _catalogProfile is null) return;
        if (_vm.IsClosed(_catalogProfile)) { _vm.Log("请先打开连接。"); return; }
        if (!FlushGridEdits()) return;
        await _vm.OpenTableAsync(new ObjectNode { Profile = _catalogProfile, Database = table.Database, Object = table, Label = table.Name }, Size);
    }
}