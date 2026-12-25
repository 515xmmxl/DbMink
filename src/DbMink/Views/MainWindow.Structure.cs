using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private sealed class StructureTabData
    {
        public IReadOnlyList<ColumnInfo>? Columns;
        public IReadOnlyList<IndexInfo>? Indexes;
        public string? Ddl;
        public string? Error;
        public bool Loading;
        public CancellationTokenSource? Cancellation;
        public Task? LoadTask;
        public int Version;
    }

    private readonly ConditionalWeakTable<QueryTab, StructureTabData> _structureData = new();

    private sealed record StructureColumnRow(int Ordinal, string Name, string Type, string Nullable, string PrimaryKey, string Default, string Attributes, string Comment);
    private sealed record StructureIndexRow(string Name, string Kind, string Columns);

    private static string DescribeColumnAttributes(ColumnInfo c)
    {
        var tags = new List<string>();
        if (c.IsIdentity) tags.Add("自增");
        if (c.IsGenerated) tags.Add(c.Stored ? "生成列（存储）" : "生成列（虚拟）");
        if (c.IsTag) tags.Add("标签");
        if (!string.IsNullOrWhiteSpace(c.Extra) && !c.Extra.Equals("auto_increment", StringComparison.OrdinalIgnoreCase)) tags.Add(c.Extra);
        return string.Join("、", tags);
    }

    private QueryTab? FindStructureTab(ConnectionProfile profile, DbObject obj)
        => _vm.Tabs.FirstOrDefault(t => t.IsStructureTab && t.Connection?.Id == profile.Id && t.StructureObject is { } so
            && so.Database == obj.Database && so.Schema == obj.Schema && so.Name == obj.Name);

    private async Task OpenStructureTabAsync(ConnectionProfile profile, DbObject obj)
    {
        if (string.IsNullOrWhiteSpace(obj.Database) && string.IsNullOrWhiteSpace(profile.Database)) return;
        var database = string.IsNullOrWhiteSpace(obj.Database) ? profile.Database : obj.Database;
        obj = obj with { Database = database };
        if (_vm.IsClosed(profile)) { _vm.Log("请先打开连接再查看表结构。", "Warn"); return; }
        if (!FlushGridEdits()) return;

        var existing = FindStructureTab(profile, obj);
        if (existing is null)
        {
            var tab = new QueryTab
            {
                Title = "表结构 · " + obj.Name,
                Connection = MainViewModel.CloneForDatabase(profile, database),
                StructureObject = obj
            };
            _vm.Tabs.Add(tab);
            existing = tab;
        }
        _vm.Tab = existing;
        UpdateWorkspaceState();
        await LoadStructureAsync(existing, forceReload: false);
    }

    private Task LoadStructureAsync(QueryTab tab, bool forceReload)
    {
        if (!tab.IsStructureTab || tab.StructureObject is not { } obj || tab.Connection is not { } profile) return Task.CompletedTask;
        var data = _structureData.GetOrCreateValue(tab);
        if (data.LoadTask is { IsCompleted: false } running) return running;
        if (!forceReload && data.Columns is not null && data.Error is null)
        {
            if (ReferenceEquals(_vm.Tab, tab)) ApplyStructureTabToPanel(tab);
            return Task.CompletedTask;
        }
        data.LoadTask = RunStructureLoadAsync(tab, data, obj, profile);
        return data.LoadTask;
    }

    private async Task RunStructureLoadAsync(QueryTab tab, StructureTabData data, DbObject obj, ConnectionProfile profile)
    {

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var previous = data.Cancellation;
        data.Cancellation = cts;
        previous?.Cancel();
        var ct = cts.Token;
        int version = ++data.Version;
        data.Loading = true;
        data.Error = null;
        if (ReferenceEquals(_vm.Tab, tab)) ApplyStructureTabToPanel(tab);

        IReadOnlyList<ColumnInfo>? columns = data.Columns;
        IReadOnlyList<IndexInfo>? indexes = data.Indexes;
        string? ddl = data.Ddl;
        string? error = null;
        async Task<T?> ReadPart<T>(string section, Func<Task<T>> read)
        {
            try { return await read(); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { error ??= $"{section}读取失败：{ex.Message}"; return default; }
        }

        try
        {
            await using var provider = _vm.CreateProvider(MainViewModel.CloneForDatabase(profile, obj.Database));
            columns = await ReadPart("字段", () => provider.ColumnsAsync(obj, ct)) ?? columns;
            indexes = await ReadPart("索引", () => provider.IndexesAsync(obj, ct)) ?? indexes;
            string? rawDdl = await ReadPart("定义", async () => SqlTools.FormatDdl(await provider.DefinitionAsync(obj, ct)));
            if (rawDdl is not null) ddl = rawDdl;

            if (version != data.Version || ct.IsCancellationRequested) return;
            data.Columns = columns;
            data.Indexes = indexes;
            data.Ddl = ddl;
            data.Error = error;
        }
        catch (OperationCanceledException)
        {
            if (version != data.Version) return;
            data.Error = "读取表结构超时，请点击刷新重试。";
        }
        catch (Exception ex)
        {
            if (version != data.Version) return;
            data.Error = "读取表结构失败：" + ex.Message;
        }
        finally
        {
            if (version == data.Version)
            {
                data.Loading = false;
                if (ReferenceEquals(data.Cancellation, cts)) data.Cancellation = null;
                if (ReferenceEquals(_vm.Tab, tab)) ApplyStructureTabToPanel(tab);
            }
            cts.Dispose();
        }
    }

    private void ApplyStructureTabToPanel(QueryTab tab)
    {
        if (!tab.IsStructureTab || tab.StructureObject is not { } obj || tab.Connection is not { } profile) return;
        _structureData.TryGetValue(tab, out var data);
        StructureTitle.Text = "表结构 · " + obj.Name;
        string path = string.IsNullOrWhiteSpace(obj.Schema) ? obj.Database + "." + obj.Name : obj.Database + "." + obj.Schema + "." + obj.Name;
        string status = data?.Loading == true ? " · 正在读取…" : data?.Error is { } err ? " · " + err : "";
        StructureSubtitle.Text = $"{profile.Name} / {path} · {obj.Kind}{status}";
        StructureRefreshButton.IsEnabled = data?.Loading != true;
        StructureDesignButton.IsEnabled = IsTableObject(obj) && !_vm.IsClosed(profile);
        StructureCopyDdlButton.IsEnabled = data?.Ddl is { Length: > 0 };

        StructureColumnsTab.Header = data?.Columns is { } cols ? $"字段 ({cols.Count})" : "字段";
        StructureIndexesTab.Header = data?.Indexes is { } idx ? $"索引 ({idx.Count})" : "索引";
        StructureDdlTab.Header = obj.Kind == "视图" ? "视图定义" : "建表语句";

        StructureColumnsGrid.ItemsSource = data?.Columns?.Select((c, i) => new StructureColumnRow(
            i + 1, c.Name, c.Type, c.Nullable ? "是" : "否", c.PrimaryKey ? "是" : "—",
            c.Default.Length > 0 ? c.Default : c.HasDefault ? "''" : "—",
            DescribeColumnAttributes(c), c.Comment)).ToArray();

        IEnumerable<IndexInfo>? grouped = data?.Indexes;
        if (grouped is not null && profile.Kind != DatabaseKind.PostgreSQL)
            grouped = grouped.GroupBy(i => (i.Name, i.Kind))
                .Select(g => new IndexInfo(g.Key.Name, string.Join(", ", g.Select(x => x.Columns).Distinct()), g.Key.Kind)).ToArray();
        StructureIndexesGrid.ItemsSource = grouped?.Select(i => new StructureIndexRow(i.Name, i.Kind, i.Columns)).ToArray();

        StructureDdlEditor.FontFamily = new FontFamily(_vm.Settings.FontFamily);
        SqlHighlighting.Apply(StructureDdlEditor, profile.Kind, _vm.Settings.Dark, false);
        StructureDdlEditor.Text = data?.Ddl ?? (data?.Loading == true ? "正在读取定义…" : "");
    }

    private async void ReloadStructureTab(object? sender, RoutedEventArgs e)
    {
        if (_vm.Tab is { IsStructureTab: true } tab) await LoadStructureAsync(tab, forceReload: true);
    }

    private async void CopyStructureDdl(object? sender, RoutedEventArgs e)
    {
        if (StructureDdlEditor.Text is not { Length: > 0 } ddl || Clipboard is null) return;
        await Clipboard.SetTextAsync(ddl);
        _vm.Log("已复制 DDL 到剪贴板。");
    }

    private async void DesignStructureTabTable(object? sender, RoutedEventArgs e)
    {
        if (_vm.Tab is not { IsStructureTab: true, StructureObject: { } obj, Connection: { } profile }) return;
        if (!IsTableObject(obj)) { _vm.Log("视图或函数请在 SQL 编辑器中修改定义。", "Warn"); return; }
        await OpenDesigner(profile, obj);
    }

    private async Task RefreshStructureTabsForTableAsync(ConnectionProfile profile, DbObject table)
    {
        foreach (var tab in _vm.Tabs.Where(t => t.IsStructureTab && t.Connection?.Id == profile.Id && t.StructureObject is { } so
                     && so.Database == table.Database && so.Schema == table.Schema && so.Name == table.Name).ToArray())
            await LoadStructureAsync(tab, forceReload: true);
        await RefreshTableDrawerForTableAsync(profile, table);
    }

    private void ReleaseStructureTab(QueryTab tab)
    {
        if (!_structureData.TryGetValue(tab, out var data)) return;
        data.Version++;
        data.Cancellation?.Cancel();
        data.Cancellation = null;
        data.LoadTask = null;
        _structureData.Remove(tab);
    }
}