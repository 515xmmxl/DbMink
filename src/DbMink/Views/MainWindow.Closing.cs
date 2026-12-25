using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using DbMink.Models;
using DbMink.Services;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private bool HasRedisDraft(QueryTab tab)
        => tab.IsRedisBrowserTab && (tab.IsAuxDirty || _vm.GetRedisBrowser(tab).IsDirtyDraft);

    private bool HasUnsavedChanges(QueryTab tab)
    {
        if (tab.IsDirty) return true;
        if (tab.Edits is { } edits && (edits.PendingCount > 0 || edits.CommitUncertain)) return true;
        return HasRedisDraft(tab);
    }

    private string DescribeTabUnsaved(QueryTab tab, bool savedQueryGone)
    {
        var reasons = new List<string>();
        if (tab.IsDirty)
            reasons.Add(savedQueryGone && tab.SavedQueryId is not null
                ? "未保存的 SQL（已保存查询记录将随连接移除，保存时另存为 .sql 文件）"
                : "未保存的 SQL");
        if (tab.Edits is { CommitUncertain: true }) reasons.Add("数据提交结果未知（需核对数据库）");
        else if (tab.Edits is { PendingCount: > 0 } edits) reasons.Add($"未提交的数据改动 {edits.PendingCount} 行");
        if (HasRedisDraft(tab)) reasons.Add("未保存的 Redis 字符串草稿");
        return string.Join("；", reasons);
    }

    private string BuildUnsavedMessage(IReadOnlyList<QueryTab> dirty, string actionLabel, bool savedQueryGone, out bool canSave)
    {
        bool uncertain = dirty.Any(t => t.Edits is { CommitUncertain: true });
        canSave = !uncertain;
        var message = new StringBuilder();
        if (dirty.Count == 1 && actionLabel == "关闭标签页")
            message.Append($"“{dirty[0].Title}”有未保存的修改。");
        else
        {
            message.Append($"以下 {dirty.Count} 个标签有未保存的修改：");
            foreach (var tab in dirty.Take(8))
                message.Append($"\n· {tab.Title}：{DescribeTabUnsaved(tab, savedQueryGone)}");
            if (dirty.Count > 8) message.Append($"\n… 等共 {dirty.Count} 个标签");
        }
        message.Append($"\n\n{actionLabel}前如何处理？");
        if (dirty.Any(t => t.Edits is { PendingCount: > 0 } or { CommitUncertain: true }))
            message.Append("\n选择“保存”会保存 SQL、写入 Redis 草稿，并把表数据改动提交到数据库；选择“不保存”会放弃本地改动。");
        if (savedQueryGone)
            message.Append("\n连接删除后，已保存查询记录也会一并移除；其 SQL 标签保存时将另存为 .sql 文件。");
        if (uncertain)
            message.Append("\n存在提交结果未知的事务，无法自动保存；请选择“取消”后先核对数据库，或选择“不保存”丢弃本地状态。");
        return message.ToString();
    }

    // 返回 false 表示用户取消或保存失败，调用方必须中止关闭流程。
    private async Task<bool> ResolveUnsavedTabsAsync(IReadOnlyList<QueryTab> tabs, string actionLabel, bool savedQueryGone = false, Window? owner = null)
    {
        var dirty = tabs.Where(HasUnsavedChanges).ToList();
        if (dirty.Count == 0) return true;
        string message = BuildUnsavedMessage(dirty, actionLabel, savedQueryGone, out bool canSave);
        var choice = await DialogUi.ConfirmUnsavedAsync(owner ?? this, message, canSave);
        if (choice == UnsavedDraftChoice.Cancel) return false;
        if (choice == UnsavedDraftChoice.Discard) return true;
        if (!canSave) return false;
        foreach (var tab in dirty)
        {
            if (HasRedisDraft(tab))
            {
                if (!await SaveRedisDraftTabAsync(tab)) return false;
                continue;
            }
            if (tab.IsDirty && !await SaveQueryTabSqlAsync(tab, savedQueryGone)) return false;
            if (tab.Edits is { CommitUncertain: true }) return false;
            if (tab.Edits is { PendingCount: > 0 })
            {
                await _vm.CommitEditsAsync(tab);
                if (tab.Edits is { } edits && (edits.PendingCount > 0 || edits.CommitUncertain)) return false;
            }
        }
        return !dirty.Any(HasUnsavedChanges);
    }

    private async Task<bool> SaveQueryTabSqlAsync(QueryTab tab, bool savedQueryGone)
    {
        if (!savedQueryGone && tab.SavedQueryId is not null)
        {
            await SaveSavedQueryTabAsync(tab);
            if (!tab.IsDirty) return true;
            _vm.Log("保存已保存查询失败，已取消关闭。", "Error");
            return false;
        }
        var sql = tab.Sql;
        string? path = tab.FilePath;
        IStorageFile? picked = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            string raw = tab.IsTableTab ? tab.Table?.Name ?? "query" : tab.Title;
            string cleaned = new string(raw.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray()).Trim();
            if (cleaned.Length == 0) cleaned = "query";
            string suggested = Path.GetFileName(tab.FilePath ?? "") is { Length: > 0 } existing ? existing : cleaned + ".sql";
            picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "保存 SQL 脚本",
                SuggestedFileName = suggested,
                DefaultExtension = "sql",
                FileTypeChoices = [new FilePickerFileType("SQL") { Patterns = ["*.sql"] }]
            });
            if (picked is null) return false;
            path = picked.TryGetLocalPath();
        }
        try
        {
            async Task Write(Stream stream)
            {
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                await writer.WriteAsync(sql.AsMemory());
                await writer.FlushAsync();
            }
            if (!string.IsNullOrWhiteSpace(path)) await AtomicFile.WriteAsync(path, Write, CancellationToken.None);
            else
            {
                if (picked is null) return false;
                await using var stream = await picked.OpenWriteAsync();
                stream.SetLength(0);
                await Write(stream);
            }
            string name = !string.IsNullOrWhiteSpace(path) ? Path.GetFileName(path) : picked?.Name ?? "query.sql";
            if (tab.IsQueryTab)
            {
                tab.FilePath = string.IsNullOrWhiteSpace(path) ? null : path;
                if (!string.IsNullOrWhiteSpace(name)) tab.Title = name;
            }
            tab.SavedSql = sql;
            _vm.Log("脚本已保存 · " + name);
            return true;
        }
        catch (Exception ex)
        {
            _vm.Log("保存脚本失败：" + ex.Message, "Error");
            return false;
        }
    }

    private void RemoveTabs(IReadOnlyList<QueryTab> targets)
    {
        if (targets.Count == 0) return;
        var active = _vm.Tab;
        int activeIndex = active is null ? 0 : Math.Max(0, _vm.Tabs.IndexOf(active));
        bool activeClosing = active is not null && targets.Contains(active);
        foreach (var tab in targets.Distinct().ToArray())
        {
            if (!_vm.Tabs.Contains(tab)) continue;
            _vm.Tabs.Remove(tab);
            ReleaseCatalogTab(tab);
            ReleaseStructureTab(tab);
            ReleaseTableDrawerTab(tab);
            _vm.ReleaseRedisBrowser(tab);
        }
        if (activeClosing) _vm.Tab = _vm.Tabs.Count == 0 ? null : _vm.Tabs[Math.Min(activeIndex, _vm.Tabs.Count - 1)];
        UpdateWorkspaceState();
    }

    private async Task<bool> CloseConnectionAsync(ConnectionProfile profile, bool deletingConnection = false)
    {
        if (_vm.Busy) { _vm.Log("请先等待当前任务完成或终止查询。"); return false; }
        var targets = _vm.Tabs.Where(t => t.Connection?.Id == profile.Id).ToArray();
        if (targets.Length > 0)
        {
            if (!FlushGridEdits()) return false;
            if (!await ResolveUnsavedTabsAsync(targets, deletingConnection ? "删除连接" : "关闭连接", deletingConnection))
                return false;
            RemoveTabs(targets);
        }
        if (_vm.Connection?.Id == profile.Id) { _databaseRequest?.Cancel(); CancelCompletion(); }
        if (_vm.IsOpen(profile) || targets.Length > 0 || _vm.IsClosed(profile) && _vm.Connection?.Id == profile.Id)
            await _vm.DisconnectProfileAsync(profile);
        UpdateConnectionControls();
        UpdateWorkspaceState();
        return true;
    }
}
