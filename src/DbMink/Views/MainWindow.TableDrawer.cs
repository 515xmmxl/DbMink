using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DbMink.Models;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private sealed class TableDrawerData
    {
        public IReadOnlyList<ColumnInfo>? Columns;
        public string? Ddl;
        public TableInfo? Info;
        public string? FieldsError;
        public string? DdlError;
        public string? InfoError;
        public bool Loading;
        public bool Loaded;
        public int Version;
        public CancellationTokenSource? Cancellation;
        public Task? LoadTask;
        public long? ExactRowCount;
        public bool Counting;
    }

    private const double TableDrawerMinWidth = 320;
    private const double TableDrawerMaxWidth = 640;
    private const double TableDrawerDefaultRatio = 0.42;
    private const double TableDrawerFallbackWidth = 480;
    private readonly ConditionalWeakTable<QueryTab, TableDrawerData> _tableDrawerData = new();
    // 0 表示按结果区宽度比例自动计算，非 0 为用户拖拽后的固定宽度
    private double _tableDrawerWidth;
    private double _tableDrawerWidthAtOpen;

    private static bool IsDrawerTableTab(QueryTab? tab) => tab is { IsTableTab: true, Table: not null, Connection: not null };

    private void ApplyTableDrawerSettings()
    {
        _tableDrawerWidth = _vm.Settings.TableDrawerWidth > 0
            ? Math.Clamp(_vm.Settings.TableDrawerWidth, TableDrawerMinWidth, TableDrawerMaxWidth)
            : 0;
        if (TableDrawer.IsVisible && ResultsArea.ColumnDefinitions[2].Width.IsAbsolute)
        {
            double current = Math.Clamp(ResultsArea.ColumnDefinitions[2].Width.Value, TableDrawerMinWidth, TableDrawerMaxWidth);
            ResultsArea.ColumnDefinitions[2].Width = new GridLength(current);
        }
        ApplyTableDrawerTabs();
        if (TableDrawerDdlEditor is not null)
        {
            TableDrawerDdlEditor.FontFamily = new FontFamily(_vm.Settings.FontFamily);
            if (_vm.Tab is { IsTableTab: true, Connection: { } profile })
                SqlHighlighting.Apply(TableDrawerDdlEditor, profile.Kind, _vm.Settings.Dark, false);
        }
    }

    private void UpdateTableDrawerVisibility()
    {
        bool show = _vm.Settings.TableDrawerOpen && IsDrawerTableTab(_vm.Tab);
        if (show)
        {
            if (!TableDrawer.IsVisible)
            {
                TableDrawer.IsVisible = true;
                TableDrawerSplitter.IsVisible = true;
                ResultsArea.ColumnDefinitions[1].Width = new GridLength(4);
                ResultsArea.ColumnDefinitions[2].MinWidth = TableDrawerMinWidth;
                _tableDrawerWidthAtOpen = ResolveTableDrawerWidth();
                ResultsArea.ColumnDefinitions[2].Width = new GridLength(_tableDrawerWidthAtOpen);
            }
            TableInfoButton.Classes.Set("active", true);
            ApplyTableDrawerToPanel(_vm.Tab!);
            _ = LoadTableDrawerAsync(_vm.Tab!, forceReload: false);
        }
        else
        {
            // 只有用户拖拽改变过的宽度才保存为固定宽度，未拖拽时保持按比例自动
            if (TableDrawer.IsVisible && ResultsArea.ColumnDefinitions[2].Width.IsAbsolute
                && Math.Abs(ResultsArea.ColumnDefinitions[2].Width.Value - _tableDrawerWidthAtOpen) > 0.5)
            {
                _tableDrawerWidth = Math.Clamp(ResultsArea.ColumnDefinitions[2].Width.Value, TableDrawerMinWidth, TableDrawerMaxWidth);
                _vm.Settings.TableDrawerWidth = _tableDrawerWidth;
            }
            _tableDrawerWidthAtOpen = 0;
            TableDrawer.IsVisible = false;
            TableDrawerSplitter.IsVisible = false;
            ResultsArea.ColumnDefinitions[1].Width = new GridLength(0);
            ResultsArea.ColumnDefinitions[2].MinWidth = 0;
            ResultsArea.ColumnDefinitions[2].Width = new GridLength(0);
            TableInfoButton.Classes.Set("active", false);
        }
    }

    private double ResolveTableDrawerWidth()
    {
        if (_tableDrawerWidth > 0) return _tableDrawerWidth;
        double available = ResultsArea.Bounds.Width;
        if (available <= 0) return TableDrawerFallbackWidth;
        return Math.Clamp(Math.Round(available * TableDrawerDefaultRatio), TableDrawerMinWidth, TableDrawerMaxWidth);
    }

    private void CaptureTableDrawerWidth()
    {
        if (TableDrawer.IsVisible && ResultsArea.ColumnDefinitions[2].Width.IsAbsolute
            && Math.Abs(ResultsArea.ColumnDefinitions[2].Width.Value - _tableDrawerWidthAtOpen) > 0.5)
        {
            _tableDrawerWidth = Math.Clamp(ResultsArea.ColumnDefinitions[2].Width.Value, TableDrawerMinWidth, TableDrawerMaxWidth);
        }
        _vm.Settings.TableDrawerWidth = _tableDrawerWidth > 0 ? _tableDrawerWidth : 0;
    }

    private void ToggleTableInfoDrawer(object? sender, RoutedEventArgs e)
    {
        if (!IsDrawerTableTab(_vm.Tab)) return;
        _vm.Settings.TableDrawerOpen = !_vm.Settings.TableDrawerOpen;
        UpdateTableDrawerVisibility();
    }

    private void CloseTableDrawer(object? sender, RoutedEventArgs e)
    {
        _vm.Settings.TableDrawerOpen = false;
        UpdateTableDrawerVisibility();
    }

    private void SelectTableDrawerInfo(object? sender, RoutedEventArgs e) => SelectTableDrawerTab(0);
    private void SelectTableDrawerDdl(object? sender, RoutedEventArgs e) => SelectTableDrawerTab(1);
    private void SelectTableDrawerFields(object? sender, RoutedEventArgs e) => SelectTableDrawerTab(2);

    private void SelectTableDrawerTab(int index)
    {
        _vm.Settings.TableDrawerTab = Math.Clamp(index, 0, 2);
        ApplyTableDrawerTabs();
    }

    private void ApplyTableDrawerTabs()
    {
        int tab = Math.Clamp(_vm.Settings.TableDrawerTab, 0, 2);
        if (TableDrawerInfoPane is null) return;
        TableDrawerInfoPane.IsVisible = tab == 0;
        TableDrawerDdlPane.IsVisible = tab == 1;
        TableDrawerFieldsPane.IsVisible = tab == 2;
        TableDrawerInfoTab.Classes.Set("active", tab == 0);
        TableDrawerDdlTab.Classes.Set("active", tab == 1);
        TableDrawerFieldsTab.Classes.Set("active", tab == 2);
        TableDrawerCopyDdlButton.IsVisible = tab == 1;
    }

    private async void RefreshTableDrawer(object? sender, RoutedEventArgs e)
    {
        if (_vm.Tab is not { } tab || !IsDrawerTableTab(tab)) return;
        await LoadTableDrawerAsync(tab, forceReload: true);
    }

    private async void CopyTableDrawerDdl(object? sender, RoutedEventArgs e)
    {
        if (TableDrawerDdlEditor.Text is not { Length: > 0 } ddl || Clipboard is null) return;
        await Clipboard.SetTextAsync(ddl);
        _vm.Log("已复制 DDL 到剪贴板。");
    }

    private async void CountTableRows(object? sender, RoutedEventArgs e)
    {
        if (_vm.Tab is not { IsTableTab: true, Table: { } table, Connection: { } profile } tab || _vm.Busy) return;
        if (_vm.IsClosed(profile))
        {
            _vm.Log("该连接已断开，请先打开连接。", "Warn");
            return;
        }
        var data = _tableDrawerData.GetOrCreateValue(tab);
        if (data.Counting) return;
        data.Counting = true;
        RefreshTableDrawerActionState();
        try
        {
            await _vm.Guard(async ct =>
            {
                await using var provider = _vm.CreateProvider(MainViewModel.CloneForDatabase(profile, table.Database));
                var result = await provider.QueryAsync("SELECT COUNT(*) FROM " + provider.Qualified(table), 1, ct);
                if (result.Rows.Count > 0 && result.Rows[0].Length > 0)
                    data.ExactRowCount = result.Rows[0][0] is null or DBNull ? 0 : Convert.ToInt64(result.Rows[0][0], CultureInfo.InvariantCulture);
                _vm.Log($"表 {table.Name} 行数统计完成 · {data.ExactRowCount?.ToString("N0", CultureInfo.InvariantCulture) ?? "—"} 行");
            });
        }
        finally
        {
            data.Counting = false;
            if (ReferenceEquals(_vm.Tab, tab))
            {
                ApplyTableDrawerToPanel(tab);
                RefreshTableDrawerActionState();
            }
        }
    }

    private Task LoadTableDrawerAsync(QueryTab tab, bool forceReload)
    {
        if (!IsDrawerTableTab(tab)) return Task.CompletedTask;
        var table = tab.Table!;
        var profile = tab.Connection!;
        var data = _tableDrawerData.GetOrCreateValue(tab);
        data.Columns ??= tab.TableColumns;
        if (!forceReload)
        {
            if (data.LoadTask is { IsCompleted: false } running) return running;
            if (data.Loaded && !data.Loading) return Task.CompletedTask;
        }
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var previous = data.Cancellation;
        data.Cancellation = cts;
        previous?.Cancel();
        int version = ++data.Version;
        data.Loading = true;
        data.Loaded = false;
        if (forceReload) data.ExactRowCount = null;
        data.LoadTask = RunTableDrawerLoadAsync(tab, data, profile, table, cts, version);
        if (ReferenceEquals(_vm.Tab, tab)) ApplyTableDrawerToPanel(tab);
        return data.LoadTask;
    }

    private async Task RunTableDrawerLoadAsync(QueryTab tab, TableDrawerData data, ConnectionProfile profile, DbObject table, CancellationTokenSource cts, int version)
    {
        var ct = cts.Token;
        IReadOnlyList<ColumnInfo>? columns = data.Columns;
        string? ddl = data.Ddl;
        TableInfo? info = data.Info;
        string? fieldsError = null, ddlError = null, infoError = null;

        try
        {
            await using var provider = _vm.CreateProvider(MainViewModel.CloneForDatabase(profile, table.Database));
            try { columns = await provider.ColumnsAsync(table, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { fieldsError = "读取字段信息失败：" + ex.Message; }
            try { ddl = SqlTools.FormatDdl(await provider.DefinitionAsync(table, ct)); }
            catch (OperationCanceledException) { throw; }
            catch (NotSupportedException ex) { ddlError = ex.Message; }
            catch (Exception ex) { ddlError = "读取 DDL 失败：" + ex.Message; }
            try { info = await provider.TableInfoAsync(table, ct); }
            catch (OperationCanceledException) { throw; }
            catch (NotSupportedException ex) { infoError = ex.Message; }
            catch (Exception ex) { infoError = "读取表详情失败：" + ex.Message; }

            if (version != data.Version || ct.IsCancellationRequested) return;
            data.Columns = columns ?? data.Columns ?? tab.TableColumns;
            data.Ddl = ddl;
            data.Info = info;
            data.FieldsError = fieldsError;
            data.DdlError = ddlError;
            data.InfoError = infoError;
            data.Loaded = true;
        }
        catch (OperationCanceledException)
        {
            if (version != data.Version) return;
            data.InfoError ??= "读取表详情超时，请点击刷新重试。";
            data.DdlError ??= "读取 DDL 超时，请点击刷新重试。";
            if (data.Columns is null) data.FieldsError ??= "读取字段信息超时，请点击刷新重试。";
            data.Loaded = true;
        }
        catch (Exception ex)
        {
            if (version != data.Version) return;
            data.InfoError ??= "读取表详情失败：" + ex.Message;
            data.DdlError ??= "读取 DDL 失败：" + ex.Message;
            data.Loaded = true;
        }
        finally
        {
            if (version == data.Version)
            {
                data.Loading = false;
                if (ReferenceEquals(data.Cancellation, cts)) data.Cancellation = null;
                if (ReferenceEquals(_vm.Tab, tab))
                {
                    ApplyTableDrawerToPanel(tab);
                    RefreshTableDrawerActionState();
                }
            }
            cts.Dispose();
        }
    }

    private void RefreshTableDrawerActionState()
    {
        if (TableDrawerRefreshButton is null) return;
        if (_vm.Tab is not { IsTableTab: true } tab) return;
        _tableDrawerData.TryGetValue(tab, out var data);
        bool available = tab.Connection is { } profile && !_vm.IsClosed(profile);
        TableDrawerRefreshButton.IsEnabled = !_vm.Busy && data?.Loading != true;
        TableDrawerCountButton.IsEnabled = !_vm.Busy && available && data?.Counting != true;
        TableDrawerCopyDdlButton.IsEnabled = data?.Ddl is { Length: > 0 };
        TableDrawerCountText.Text = data?.Counting == true
            ? "正在统计…"
            : data?.ExactRowCount is { } count ? $"精确行数：{count.ToString("N0", CultureInfo.InvariantCulture)} 行" : "";
    }

    private void ApplyTableDrawerToPanel(QueryTab tab)
    {
        if (!IsDrawerTableTab(tab)) return;
        var table = tab.Table!;
        var profile = tab.Connection!;
        var data = _tableDrawerData.GetOrCreateValue(tab);
        data.Columns ??= tab.TableColumns;

        ApplyTableDrawerTabs();
        TableDrawerTitle.Text = table.Name;
        string path = string.IsNullOrWhiteSpace(table.Schema) ? table.Database + "." + table.Name : table.Database + "." + table.Schema + "." + table.Name;
        string status = data.Loading ? " · 正在读取…" : "";
        TableDrawerSubtitle.Text = $"{profile.Name} / {path} · {table.Kind}{status}";

        // 表详情
        TableDrawerInfoContent.Children.Clear();
        if (data.Info is { } info)
        {
            if (!string.IsNullOrWhiteSpace(info.Comment))
            {
                var comment = new TextBlock { Text = info.Comment.Trim(), FontStyle = FontStyle.Italic };
                comment.Classes.Add("drawerValue");
                TableDrawerInfoContent.Children.Add(comment);
            }
            foreach (var entry in info.Entries)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("96,*") };
                var label = new TextBlock { Text = entry.Label };
                label.Classes.Add("drawerLabel");
                row.Children.Add(label);
                var value = new TextBlock { Text = entry.Value };
                value.Classes.Add("drawerValue");
                Grid.SetColumn(value, 1);
                row.Children.Add(value);
                TableDrawerInfoContent.Children.Add(row);
            }
            if (info.Entries.Count == 0 && string.IsNullOrWhiteSpace(info.Comment))
                TableDrawerInfoContent.Children.Add(HintBlock("当前数据库未返回表详情信息。"));
        }
        else if (data.Loading)
        {
            TableDrawerInfoContent.Children.Add(HintBlock("正在读取表详情…"));
        }
        else if (!string.IsNullOrWhiteSpace(data.InfoError))
        {
            TableDrawerInfoContent.Children.Add(HintBlock(data.InfoError));
        }
        if (data.Info is not null && !string.IsNullOrWhiteSpace(data.InfoError))
            TableDrawerInfoContent.Children.Add(HintBlock("刷新失败：" + data.InfoError));

        // 字段信息
        TableDrawerFieldsContent.Children.Clear();
        var columns = data.Columns ?? tab.TableColumns;
        if (columns is { Count: > 0 })
        {
            foreach (var column in columns)
                TableDrawerFieldsContent.Children.Add(BuildFieldCard(column));
        }
        else if (data.Loading)
        {
            TableDrawerFieldsContent.Children.Add(HintBlock("正在读取字段信息…"));
        }
        else
        {
            TableDrawerFieldsContent.Children.Add(HintBlock(!string.IsNullOrWhiteSpace(data.FieldsError) ? data.FieldsError : "没有字段信息。"));
        }
        if (columns is { Count: > 0 } && !string.IsNullOrWhiteSpace(data.FieldsError))
            TableDrawerFieldsContent.Children.Add(HintBlock(data.FieldsError));

        // DDL
        TableDrawerDdlEditor.FontFamily = new FontFamily(_vm.Settings.FontFamily);
        SqlHighlighting.Apply(TableDrawerDdlEditor, profile.Kind, _vm.Settings.Dark, false);
        TableDrawerDdlEditor.Text = data.Ddl ?? "";
        TableDrawerDdlStatus.Text = data.Loading && data.Ddl is null
            ? "正在读取 DDL…"
            : data.DdlError ?? (data.Ddl is { Length: > 0 } ? "" : data.Loading ? "" : "暂无可显示的 DDL。");
        TableDrawerDdlStatus.Classes.Set("error", data.DdlError is not null);

        RefreshTableDrawerActionState();
    }

    private static TextBlock HintBlock(string text)
    {
        var block = new TextBlock { Text = text };
        block.Classes.Add("hint");
        return block;
    }

    private static Control BuildFieldCard(ColumnInfo column)
    {
        var card = new Border();
        card.Classes.Add("drawerField");
        var stack = new StackPanel { Spacing = 2 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var name = new TextBlock { Text = column.Name };
        name.Classes.Add("drawerFieldName");
        head.Children.Add(name);
        var tags = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tags, 1);
        head.Children.Add(tags);
        void AddTag(string text)
        {
            var tag = new Border();
            tag.Classes.Add("drawerTag");
            tag.Child = new TextBlock { Text = text };
            tags.Children.Add(tag);
        }
        if (column.PrimaryKey) AddTag("主键");
        if (!column.Nullable) AddTag("非空");
        if (column.IsIdentity) AddTag("自增");
        if (column.IsGenerated) AddTag(column.Stored ? "生成列（存储）" : "生成列");
        if (column.IsTag) AddTag("标签");
        stack.Children.Add(head);
        var type = new TextBlock { Text = column.Type };
        type.Classes.Add("drawerFieldMeta");
        stack.Children.Add(type);
        var details = new List<string>();
        if (column.Default.Length > 0) details.Add("默认 " + column.Default);
        else if (column.HasDefault) details.Add("默认 ''");
        if (column.Comment.Length > 0) details.Add("注释 " + column.Comment);
        if (column.IsGenerated && column.GenerationExpression.Length > 0) details.Add("生成表达式 " + column.GenerationExpression);
        if (column.Extra.Length > 0 && !column.Extra.Equals("auto_increment", StringComparison.OrdinalIgnoreCase)) details.Add(column.Extra);
        if (column.Collation.Length > 0) details.Add("排序规则 " + column.Collation);
        if (details.Count > 0)
        {
            var meta = new TextBlock { Text = string.Join(" · ", details) };
            meta.Classes.Add("drawerFieldMeta");
            stack.Children.Add(meta);
        }
        card.Child = stack;
        return card;
    }

    private void ReleaseTableDrawerTab(QueryTab tab)
    {
        if (!_tableDrawerData.TryGetValue(tab, out var data)) return;
        data.Version++;
        data.Cancellation?.Cancel();
        data.Cancellation = null;
        data.LoadTask = null;
        _tableDrawerData.Remove(tab);
    }

    private async Task RefreshTableDrawerForTableAsync(ConnectionProfile profile, DbObject table)
    {
        foreach (var tab in _vm.Tabs.Where(t => t.IsTableTab && t.Connection?.Id == profile.Id && t.Table is { } tb
                     && tb.Database == table.Database && tb.Schema == table.Schema && tb.Name == table.Name).ToArray())
            if (_tableDrawerData.TryGetValue(tab, out var data) && data.Loaded)
                await LoadTableDrawerAsync(tab, forceReload: true);
    }
}
