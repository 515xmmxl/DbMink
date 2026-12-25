using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private QueryTab? _shownRedisBrowserTab;
    private bool _renderingRedisBrowser;
    private bool _redisContextFromPointer;
    private readonly HashSet<RedisBrowserState> _subscribedRedisStates = new();
    private byte[]? _redisContextKey;

    private void InitRedisHost()
    {
        _vm.RedisConfirm = msg => DialogUi.ConfirmAsync(this, msg, "确认");
        _vm.RedisDraftConfirm = item => DialogUi.ConfirmDraftAsync(this, item);
        RedisKeyList.AddHandler(PointerPressedEvent, RedisKeyListPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        RedisKeyList.ContextMenu!.Opening += (_, _) => BuildRedisKeyContextMenu(RedisKeyList);
    }

    private void ShowRedisBrowserTab(QueryTab tab)
    {
        if (RedisBrowserPanel is null || !tab.IsRedisBrowserTab) return;
        _shownRedisBrowserTab = tab;
        var state = _vm.GetRedisBrowser(tab);
        if (_subscribedRedisStates.Add(state))
            state.Changed += () =>
            {
                if (ReferenceEquals(_shownRedisBrowserTab, tab) && RedisBrowserPanel.IsVisible)
                    RenderRedisBrowser(tab);
            };
        RenderRedisBrowser(tab);
    }

    private static string RedisLabelOf(byte[] bytes) => RedisValueCodec.DecodeText(bytes).Text;

    private void RenderRedisBrowser(QueryTab tab)
    {
        if (_renderingRedisBrowser || tab.Connection is null) return;
        _renderingRedisBrowser = true;
        try
        {
            var state = _vm.GetRedisBrowser(tab);
            RedisBrowserTitle.Text = tab.Title;
            RedisBrowserSubtitle.Text = tab.Connection.Name + $" / db{tab.RedisDbIndex}";

            if (!RedisKeyPatternBox.IsKeyboardFocusWithin && RedisKeyPatternBox.Text != state.Pattern)
                RedisKeyPatternBox.Text = state.Pattern;
            int typeIndex = state.TypeFilter switch
            {
                RedisKeyKind.String => 1, RedisKeyKind.Hash => 2, RedisKeyKind.List => 3,
                RedisKeyKind.Set => 4, RedisKeyKind.SortedSet => 5, _ => 0
            };
            if (RedisKeyTypeFilter.SelectedIndex != typeIndex) RedisKeyTypeFilter.SelectedIndex = typeIndex;
            if (RedisGroupCheck.IsChecked != state.GroupByDelimiter) RedisGroupCheck.IsChecked = state.GroupByDelimiter;
            RedisKeyCountText.Text = state.KeyCountText + (state.LoadingKeys ? " · 正在扫描…" : "");
            RedisLoadMoreKeysButton.IsEnabled = state.HasMore && !state.LoadingKeys;

            if (!ReferenceEquals(RedisKeyList.ItemsSource, state.KeyItems)) RedisKeyList.ItemsSource = state.KeyItems;
            if (state.SelectedKey is { } sel)
            {
                var match = state.KeyItems.FirstOrDefault(i => !i.IsGroup && i.Entry is { } e && e.KeyBytes.AsSpan().SequenceEqual(sel.KeyBytes));
                if (!ReferenceEquals(RedisKeyList.SelectedItem, match)) RedisKeyList.SelectedItem = match;
            }
            else if (RedisKeyList.SelectedItem is not null) RedisKeyList.SelectedItem = null;

            RedisDetailTitle.Text = state.SelectedKey is { } selected ? RedisLabelOf(selected.KeyBytes) : "未选择 Key";
            ToolTip.SetTip(RedisDetailTitle, state.SelectedKey is { } s2 ? RedisLabelOf(s2.KeyBytes) : "");
            RedisDetailType.Text = state.Meta?.RawTypeName ?? "";
            RedisDetailLength.Text = state.Meta?.Length is { } length ? $"共 {length} 个" : "";
            RedisTtlText.Text = state.TtlText;
            if (!RedisTtlInput.IsKeyboardFocusWithin && RedisTtlInput.Text != state.TtlInput)
                RedisTtlInput.Text = state.TtlInput;
            RedisDetailStatus.Text = state.StatusMessage;

            bool hasSelected = state.SelectedKey is not null;
            RedisCopyKeyButton.IsEnabled = hasSelected;
            RedisDetailConsoleButton.IsEnabled = hasSelected;
            RedisRefreshDetailButton.IsEnabled = hasSelected;
            RedisRenameDetailButton.IsEnabled = hasSelected;
            RedisDeleteDetailButton.IsEnabled = hasSelected;
            RedisApplyTtlButton.IsEnabled = hasSelected && !state.IsMissing;
            RedisPersistTtlButton.IsEnabled = hasSelected && !state.IsMissing;

            var kind = hasSelected && !state.IsMissing ? state.Meta?.Kind : null;
            RedisStringPane.IsVisible = kind == RedisKeyKind.String;
            RedisHashPane.IsVisible = kind == RedisKeyKind.Hash;
            RedisListPane.IsVisible = kind == RedisKeyKind.List;
            RedisSetPane.IsVisible = kind == RedisKeyKind.Set;
            RedisZSetPane.IsVisible = kind == RedisKeyKind.SortedSet;
            RedisUnsupportedPane.IsVisible = kind is RedisKeyKind.Stream or RedisKeyKind.Other;

            if (RedisStringPane.IsVisible)
            {
                int modeIndex = state.ViewMode switch { "JsonPreview" => 1, "Hex" => 2, _ => 0 };
                if (RedisViewModeCombo.SelectedIndex != modeIndex) RedisViewModeCombo.SelectedIndex = modeIndex;
                RedisPreviewHint.Text = state.PreviewMessage.Length > 0
                    ? state.PreviewMessage
                    : (state.IsValueBinary ? "含二进制字节，文本已转义，HEX 为原始字节" : "");
                RedisStringEditor.IsReadOnly = state.EditorReadOnly;
                string desired = state.ViewMode == "Text" ? state.EditText : state.DisplayValueText;
                if (RedisStringEditor.Text != desired) RedisStringEditor.Text = desired;
                RedisSaveStringButton.IsEnabled = state.SaveStringEnabled;
            }

            if (RedisHashPane.IsVisible)
            {
                if (!ReferenceEquals(RedisHashGrid.ItemsSource, state.HashRows)) RedisHashGrid.ItemsSource = state.HashRows;
                if (!RedisHashFilterBox.IsKeyboardFocusWithin && RedisHashFilterBox.Text != state.FieldFilter)
                    RedisHashFilterBox.Text = state.FieldFilter;
                if (!RedisHashFieldBox.IsKeyboardFocusWithin && RedisHashFieldBox.Text != state.FieldInput)
                    RedisHashFieldBox.Text = state.FieldInput;
                if (!RedisHashValueBox.IsKeyboardFocusWithin && RedisHashValueBox.Text != state.ValueInput)
                    RedisHashValueBox.Text = state.ValueInput;
                RedisHashNextButton.IsEnabled = state.HashHasMore;
                RedisHashPrevButton.IsEnabled = state.HashHistory.Count > 0;
                RedisHashPageLabel.Text = $"当前页 {state.HashRows.Count} 条" + (state.HashHasMore ? " · 还有下一页" : " · 已到末页");
            }

            if (RedisListPane.IsVisible)
            {
                if (!ReferenceEquals(RedisListGrid.ItemsSource, state.ListRows)) RedisListGrid.ItemsSource = state.ListRows;
                if (!RedisListIndexBox.IsKeyboardFocusWithin && RedisListIndexBox.Text != state.IndexInput) RedisListIndexBox.Text = state.IndexInput;
                if (!RedisListValueBox.IsKeyboardFocusWithin && RedisListValueBox.Text != state.ValueInput) RedisListValueBox.Text = state.ValueInput;
                RedisListNextButton.IsEnabled = state.ListHasNext;
                RedisListPrevButton.IsEnabled = state.ListOffset > 0;
                long endIndex = state.ListOffset + state.ListRows.Count;
                RedisListPageLabel.Text = state.ListRows.Count == 0 ? $"共 {state.ListTotal} 条" : $"第 {state.ListOffset + 1}–{endIndex} 条 · 共 {state.ListTotal} 条";
            }

            if (RedisSetPane.IsVisible)
            {
                if (!ReferenceEquals(RedisSetList.ItemsSource, state.SetRows)) RedisSetList.ItemsSource = state.SetRows;
                if (!RedisSetMemberBox.IsKeyboardFocusWithin) RedisSetMemberBox.Text = state.MemberInput;
                RedisSetMoreButton.IsEnabled = state.SetHasMore;
            }

            if (RedisZSetPane.IsVisible)
            {
                if (!ReferenceEquals(RedisZSetGrid.ItemsSource, state.ZRows)) RedisZSetGrid.ItemsSource = state.ZRows;
                if (!RedisZMemberBox.IsKeyboardFocusWithin && RedisZMemberBox.Text != state.ZMemberInput) RedisZMemberBox.Text = state.ZMemberInput;
                if (!RedisZScoreBox.IsKeyboardFocusWithin && RedisZScoreBox.Text != state.ZScoreInput) RedisZScoreBox.Text = state.ZScoreInput;
                RedisZNextButton.IsEnabled = state.ZHasNext;
                RedisZPrevButton.IsEnabled = state.ZOffset > 0;
                long endIndex = state.ZOffset + state.ZRows.Count;
                RedisZPageLabel.Text = state.ZRows.Count == 0 ? $"共 {state.ZTotal} 条" : $"第 {state.ZOffset + 1}–{endIndex} 条 · 共 {state.ZTotal} 条";
            }

            if (RedisUnsupportedPane.IsVisible)
                RedisUnsupportedText.Text = $"类型 {state.Meta?.RawTypeName} 暂不支持可视化编辑";
        }
        finally { _renderingRedisBrowser = false; }
    }

    private async Task<bool> SaveRedisDraftTabAsync(QueryTab tab)
    {
        if (!tab.IsRedisBrowserTab) return true;
        var state = _vm.GetRedisBrowser(tab);
        if (!state.IsDirtyDraft) { tab.IsAuxDirty = false; return true; }
        bool saved = await _vm.SaveRedisStringAsync(tab);
        return saved && !state.IsDirtyDraft;
    }

    private async Task<bool> HandleRedisDraftBeforeLeaveAsync(QueryTab tab, string itemLabel)
    {
        if (!tab.IsAuxDirty && !(_vm.GetRedisBrowser(tab).IsDirtyDraft)) return true;
        var choice = await DialogUi.ConfirmDraftAsync(this, itemLabel);
        if (choice == UnsavedDraftChoice.Cancel) return false;
        if (choice == UnsavedDraftChoice.Save) return await SaveRedisDraftTabAsync(tab);
        tab.IsAuxDirty = false;
        var state = _vm.GetRedisBrowser(tab);
        state.SuppressDirtySync = true;
        state.EditText = state.OriginalText;
        state.SuppressDirtySync = false;
        state.Notify();
        return true;
    }

    private async Task<bool> HandleDirtyRedisTabsAsync(IEnumerable<QueryTab> tabs)
    {
        foreach (var tab in tabs.Where(t => t.IsRedisBrowserTab).ToList())
            if (!await HandleRedisDraftBeforeLeaveAsync(tab, tab.Title)) return false;
        return true;
    }

    // ---------- 树与右键菜单集成 ----------
    private async Task OpenRedisTreeNodeAsync(ObjectNode node)
    {
        if (!node.IsDatabase && node.Database is null)
        {
            if (!_vm.IsOpen(node.Profile) && !await _vm.ConnectRedisAsync(node.Profile)) return;
            if (!node.Loaded) await _vm.ExpandAsync(node);
            node.IsExpanded = true;
            await ExpandTreeNodeAsync(node);
            return;
        }
        if (node.Database is { } d && int.TryParse(d, out int db))
            await OpenRedisBrowserFlowAsync(node.Profile, db);
    }

    private async Task OpenRedisBrowserFlowAsync(ConnectionProfile profile, int db)
    {
        var tab = await _vm.OpenRedisBrowserAsync(profile, db);
        if (tab is not null)
        {
            UpdateWorkspaceState();
            ShowRedisBrowserTab(tab);
            _ = RefreshDatabasePicker();
        }
    }

    private void OpenConsoleFlow(ConnectionProfile profile, int db, string? prefill = null)
    {
        _vm.OpenRedisConsole(profile, db, prefill);
        UpdateWorkspaceState();
        _ = RefreshDatabasePicker();
    }

    private void BuildRedisTreeContextMenu(ObjectNode node)
    {
        var items = new List<Control>();
        void Add(string text, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += async (_, _) => { if (TryBeginTreeAction()) await action(); };
            items.Add(item);
        }
        bool idle = !_vm.Busy;
        bool open = _vm.IsOpen(node.Profile);
        int defaultDb = int.TryParse(node.Profile.Database, out int d0) && d0 >= 0 ? d0 : 0;

        if (node.IsConnection || (node.Database is null && !node.IsDatabase))
        {
            Add(open ? "关闭连接" : "打开连接", async () =>
            {
                if (open) { await _vm.DisconnectRedisAsync(node.Profile); UpdateConnectionControls(); UpdateWorkspaceState(); }
                else
                {
                    if (await _vm.ConnectRedisAsync(node.Profile)) await _vm.ExpandAsync(node);
                    UpdateConnectionControls();
                }
            }, idle);
            Add("打开默认库 Key 浏览", () => OpenRedisBrowserFlowAsync(node.Profile, defaultDb), open);
            Add("新建命令行", async () => { OpenConsoleFlow(node.Profile, defaultDb); await Task.CompletedTask; }, open);
            items.Add(new Separator());
            Add("编辑连接", async () => { _vm.Connection = _vm.Connections.FirstOrDefault(c => c.Id == node.Profile.Id); EditConnection(this, new RoutedEventArgs()); await Task.CompletedTask; }, idle);
            Add("新建连接", async () => { NewConnection(this, new RoutedEventArgs()); await Task.CompletedTask; }, idle);
            Add("删除连接", async () => { _vm.Connection = _vm.Connections.FirstOrDefault(c => c.Id == node.Profile.Id); DeleteConnection(this, new RoutedEventArgs()); await Task.CompletedTask; }, idle);
            Add("复制连接", async () => { _vm.Connection = _vm.Connections.FirstOrDefault(c => c.Id == node.Profile.Id); CopyConnection(this, new RoutedEventArgs()); await Task.CompletedTask; }, idle);
            items.Add(new Separator());
            items.Add(BuildColorMenu(node));
            items.Add(BuildGroupMenu(node));
            Add("连接信息", () => ShowConnectionInfoAsync(node), true);
            Add("刷新", async () =>
            {
                var parent = FindRedisParentConnection(node) ?? node;
                parent.Loaded = false;
                await _vm.ExpandAsync(parent);
            }, idle && open);
        }
        else
        {
            int db = int.TryParse(node.Database, out var parsed) ? parsed : 0;
            Add("打开 Key 浏览", () => OpenRedisBrowserFlowAsync(node.Profile, db), true);
            Add("新建 Key", async () =>
            {
                await OpenRedisBrowserFlowAsync(node.Profile, db);
                await ShowNewRedisKeyDialogAsync(db);
            }, idle);
            Add("新建命令行", async () => { OpenConsoleFlow(node.Profile, db); await Task.CompletedTask; }, open);
            items.Add(new Separator());
            Add("刷新逻辑库列表", async () =>
            {
                _redisDatabaseLists.Remove(node.Profile.Id);
                var parent = FindRedisParentConnection(node);
                if (parent is not null) { parent.Loaded = false; await _vm.ExpandAsync(parent); }
                if (_vm.Connection?.Id == node.Profile.Id) await RefreshDatabasePicker(true);
            }, idle && open);
            Add("复制库编号", async () =>
            {
                if (Clipboard is not null) await Clipboard.SetTextAsync(db.ToString());
            }, true);
        }
        ObjectTree.ContextMenu!.ItemsSource = items;
    }

    private ObjectNode? FindRedisParentConnection(ObjectNode child)
    {
        foreach (var root in _vm.Nodes)
        {
            if (root.Children.Contains(child)) return root;
            foreach (var sub in root.Children) if (sub.Children.Contains(child)) return sub;
        }
        return null;
    }

    // ---------- Key 列表交互 ----------
    private void RedisKeyListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(RedisKeyList).Properties.IsRightButtonPressed) return;
        _redisContextFromPointer = true;
        if (ItemAt<RedisKeyListItem>(e.Source) is { Entry: { } entry } item)
        {
            RedisKeyList.SelectedItem = item;
            _redisContextKey = entry.KeyBytes;
        }
        else _redisContextKey = null;
    }

    private async void RedisKeyListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_renderingRedisBrowser) return;
        var tab = _shownRedisBrowserTab ?? (_vm.Tab is { IsRedisBrowserTab: true } t ? t : null);
        if (tab is null || RedisKeyList.SelectedItem is not RedisKeyListItem item) return;
        var state = _vm.GetRedisBrowser(tab);
        if (item.IsGroup)
        {
            // 在 SelectionChanged 内同步清空并重建 ItemsSource 会打断 Avalonia SelectionModel 的选中提交，
            // 导致 SelectedItems 枚举越界崩溃；因此把分组切换延迟到当前选中变更完成之后。
            string groupName = item.GroupName;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_shownRedisBrowserTab, tab)) return;
                _vm.ToggleRedisGroup(tab, groupName);
                _renderingRedisBrowser = true;
                try { RedisKeyList.SelectedItem = FindItemForKey(state); } finally { _renderingRedisBrowser = false; }
                if (state.KeyItems.FirstOrDefault(i => i.IsGroup && i.GroupName == groupName) is { } groupHeader)
                    RedisKeyList.ScrollIntoView(groupHeader);
            });
            return;
        }
        if (item.Entry is not { } entry) return;
        bool changed = await _vm.SelectRedisKeyAsync(tab, entry);
        if (!changed)
        {
            _renderingRedisBrowser = true;
            try { RedisKeyList.SelectedItem = FindItemForKey(state); } finally { _renderingRedisBrowser = false; }
        }
    }

    private static RedisKeyListItem? FindItemForKey(RedisBrowserState state)
        => state.SelectedKey is { } key
            ? state.KeyItems.FirstOrDefault(i => !i.IsGroup && i.Entry is { } e && e.KeyBytes.AsSpan().SequenceEqual(key.KeyBytes))
            : null;

    private void BuildRedisKeyContextMenu(ListBox list)
    {
        var tab = _shownRedisBrowserTab ?? _vm.Tab;
        var menu = list.ContextMenu!;
        var items = new List<Control>();
        if (tab is not { IsRedisBrowserTab: true }) { menu.ItemsSource = items; return; }
        var state = _vm.GetRedisBrowser(tab);
        byte[]? key = _redisContextFromPointer ? _redisContextKey : state.SelectedKey?.KeyBytes;
        _redisContextFromPointer = false;
        _redisContextKey = null;
        bool hasKey = key is not null;

        void Add(string text, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += async (_, _) => { await action(); state.Notify(); };
            items.Add(item);
        }

        Add("打开", async () =>
        {
            if (key is not null)
            {
                var session = _vm.RedisSessions.GetSharedSession(tab.Connection!);
                var meta = await session.GetKeyMetaAsync(tab.RedisDbIndex, key, CancellationToken.None);
                if (meta is not null) await _vm.SelectRedisKeyAsync(tab, new RedisKeyEntry(key, RedisLabelOf(key), meta.Kind, meta.RawTypeName));
            }
        }, hasKey);
        Add("新建 Key", () => ShowNewRedisKeyDialogAsync(), true);
        Add("重命名", () => ShowRenameRedisKeyDialogAsync(key), hasKey);
        Add("复制 Key 名称", async () =>
        {
            if (key is not null && Clipboard is not null)
            {
                await Clipboard.SetTextAsync(RedisLabelOf(key));
                _vm.Log("已复制 Key 名称");
            }
        }, hasKey);
        Add("在命令行中查看", async () =>
        {
            if (key is not null && tab.Connection is not null) OpenConsoleFlow(tab.Connection, tab.RedisDbIndex, "TYPE " + QuoteRedisArgForConsole(key));
            await Task.CompletedTask;
        }, hasKey);
        items.Add(new Separator());
        Add("删除 Key", async () => { await DeleteRedisKeyFromBrowserAsync(key); }, hasKey);
        menu.ItemsSource = items;
    }

    private bool RejectSqlOnRedisTab()
    {
        if (_vm.Tab is { IsRedisBrowserTab: true })
        {
            ReportSqlProblem("当前是 Redis Key 浏览标签页，不支持执行 SQL；请打开命令行标签执行 Redis 命令。");
            return true;
        }
        if (_vm.Tab is { IsRedisConsoleTab: true })
        {
            ReportSqlProblem("当前是 Redis 命令行标签页，请直接输入 Redis 命令并执行。");
            return true;
        }
        return false;
    }

    private static string QuoteRedisArgForConsole(byte[] key)
    {
        bool plain = key.Length > 0 && key.All(b => b > 0x20 && b < 0x7F && b != (byte)'"' && b != (byte)'\\');
        if (plain) return Encoding.ASCII.GetString(key);
        var sb = new StringBuilder("\"");
        foreach (var b in key)
        {
            if (b == '"') sb.Append("\\\"");
            else if (b == '\\') sb.Append("\\\\");
            else if (b >= 0x20 && b < 0x7F) sb.Append((char)b);
            else sb.Append("\\x").Append(b.ToString("X2"));
        }
        return sb.Append('"').ToString();
    }

    private async Task DeleteRedisKeyFromBrowserAsync(byte[]? key)
    {
        var tab = _shownRedisBrowserTab ?? _vm.Tab;
        if (tab is not { IsRedisBrowserTab: true, Connection: { } profile } || key is null) return;
        bool ok = await _vm.DeleteRedisKeyByNameAsync(profile, tab.RedisDbIndex, key);
        var state = _vm.GetRedisBrowser(tab);
        if (ok && state.SelectedKey is { } sel && sel.KeyBytes.AsSpan().SequenceEqual(key))
        {
            state.SelectedKey = null; state.Meta = null;
            state.SuppressDirtySync = true; state.EditText = ""; state.OriginalText = ""; state.SuppressDirtySync = false;
            tab.IsAuxDirty = false;
        }
        state.Notify();
    }

    // ---------- 工具栏与按钮事件 ----------
    private async void RedisNewKeyClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) await ShowNewRedisKeyDialogAsync(tab.RedisDbIndex);
    }
    private async void RedisRefreshKeysClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) await _vm.LoadRedisKeysAsync(tab, reset: true);
    }
    private void RedisBrowserConsoleClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { Connection: { } p } tab) OpenConsoleFlow(p, tab.RedisDbIndex);
    }
    private async void RedisKeyPatternKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await SearchRedisKeysNowAsync(); }
    }
    private async void RedisKeySearchClick(object? sender, RoutedEventArgs e) => await SearchRedisKeysNowAsync();

    private async Task SearchRedisKeysNowAsync()
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        state.Pattern = string.IsNullOrWhiteSpace(RedisKeyPatternBox.Text) ? "*" : RedisKeyPatternBox.Text.Trim();
        await _vm.LoadRedisKeysAsync(tab, reset: true);
    }

    private async void RedisKeyTypeFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_renderingRedisBrowser || RedisKeyTypeFilter is null || _shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        state.TypeFilter = RedisKeyTypeFilter.SelectedIndex switch
        {
            1 => RedisKeyKind.String, 2 => RedisKeyKind.Hash, 3 => RedisKeyKind.List,
            4 => RedisKeyKind.Set, 5 => RedisKeyKind.SortedSet, _ => null
        };
        await _vm.LoadRedisKeysAsync(tab, reset: true);
    }

    private void RedisGroupCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_renderingRedisBrowser || _shownRedisBrowserTab is not { } tab || RedisGroupCheck is null) return;
        var state = _vm.GetRedisBrowser(tab);
        state.GroupByDelimiter = RedisGroupCheck.IsChecked == true;
        _vm.RebuildRedisKeyItems(tab);
        RenderRedisBrowser(tab);
    }

    private async void RedisLoadMoreKeysClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) await _vm.LoadRedisKeysAsync(tab, reset: false);
    }

    private async void RedisCopyKeyClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var key = _vm.GetRedisBrowser(tab).SelectedKey?.KeyBytes;
        if (key is not null && Clipboard is not null) { await Clipboard.SetTextAsync(RedisLabelOf(key)); _vm.Log("已复制 Key 名称"); }
    }

    private void RedisDetailConsoleClick(object? sender, RoutedEventArgs e)
    {
        var tab = _shownRedisBrowserTab ?? _vm.Tab;
        if (tab is not { Connection: { } p }) return;
        var key = _vm.GetRedisBrowser(tab).SelectedKey?.KeyBytes;
        string prefill = key is not null ? "TYPE " + QuoteRedisArgForConsole(key) : "PING";
        OpenConsoleFlow(p, tab.RedisDbIndex, prefill);
    }

    private async void RedisRefreshDetailClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) await _vm.RefreshRedisDetailAsync(tab);
    }

    private async void RedisRenameKeyClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) await ShowRenameRedisKeyDialogAsync(_vm.GetRedisBrowser(tab).SelectedKey?.KeyBytes);
    }

    private async void RedisDeleteDetailClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        await DeleteRedisKeyFromBrowserAsync(_vm.GetRedisBrowser(tab).SelectedKey?.KeyBytes);
    }

    private async void RedisApplyTtlClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        _vm.GetRedisBrowser(tab).TtlInput = RedisTtlInput.Text ?? "";
        await _vm.ApplyRedisTtlAsync(tab, persist: false);
    }

    private async void RedisPersistTtlClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) await _vm.ApplyRedisTtlAsync(tab, persist: true);
    }

    // ---------- String ----------
    private void RedisViewModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_renderingRedisBrowser || RedisViewModeCombo is null || _shownRedisBrowserTab is not { } tab) return;
        string mode = RedisViewModeCombo.SelectedIndex switch { 1 => "JsonPreview", 2 => "Hex", _ => "Text" };
        _vm.SetRedisViewMode(tab, mode);
    }

    private void RedisStringEditorTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_renderingRedisBrowser || _shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        if (state.ViewMode != "Text") return;
        state.EditText = RedisStringEditor.Text ?? "";
        tab.IsAuxDirty = state.IsDirtyDraft;
        RedisSaveStringButton.IsEnabled = state.SaveStringEnabled;
    }

    private async void RedisSaveStringClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        if (!state.EditorReadOnly) state.EditText = RedisStringEditor.Text ?? "";
        state.TtlInput = RedisTtlInput.Text ?? "";
        await _vm.SaveRedisStringAsync(tab);
    }

    // ---------- Hash ----------
    private void RedisHashGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_renderingRedisBrowser || _shownRedisBrowserTab is not { } tab || RedisHashGrid.SelectedItem is not RedisHashRow row) return;
        var state = _vm.GetRedisBrowser(tab);
        state.SelectedHashRow = row;
        state.FieldInput = row.Field;
        state.ValueInput = row.Value;
        RedisHashFieldBox.Text = row.Field;
        RedisHashValueBox.Text = row.Value;
    }
    private async void RedisHashFilterKeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await ApplyHashFilterNowAsync(); } }
    private async void RedisHashFilterClick(object? sender, RoutedEventArgs e) => await ApplyHashFilterNowAsync();
    private async Task ApplyHashFilterNowAsync()
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        _vm.GetRedisBrowser(tab).FieldFilter = RedisHashFilterBox.Text ?? "";
        await _vm.ApplyHashFilterAsync(tab);
    }
    private void RedisHashNewClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        state.SelectedHashRow = null;
        state.FieldInput = ""; state.ValueInput = "";
        RedisHashFieldBox.Text = ""; RedisHashValueBox.Text = "";
        RedisHashFieldBox.Focus();
    }
    private async void RedisHashSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        state.FieldInput = RedisHashFieldBox.Text ?? "";
        state.ValueInput = RedisHashValueBox.Text ?? "";
        bool isNew = state.SelectedHashRow is null || !state.SelectedHashRow.Field.Equals(state.FieldInput, StringComparison.Ordinal);
        await _vm.SaveHashFieldAsync(tab, isNew);
    }
    private async void RedisHashDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        _vm.GetRedisBrowser(tab).FieldInput = RedisHashFieldBox.Text ?? "";
        await _vm.DeleteHashFieldAsync(tab);
    }
    private async void RedisHashPrevClick(object? sender, RoutedEventArgs e)
    { if (_shownRedisBrowserTab is { } tab) await _vm.LoadHashPageAsync(tab, "prev"); }
    private async void RedisHashNextClick(object? sender, RoutedEventArgs e)
    { if (_shownRedisBrowserTab is { } tab) await _vm.LoadHashPageAsync(tab, "next"); }

    // ---------- List ----------
    private void RedisListGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_renderingRedisBrowser || _shownRedisBrowserTab is not { } tab || RedisListGrid.SelectedItem is not RedisListRow row) return;
        var state = _vm.GetRedisBrowser(tab);
        state.SelectedListRow = row;
        state.IndexInput = row.Index.ToString();
        state.ValueInput = row.Value;
        RedisListIndexBox.Text = state.IndexInput;
        RedisListValueBox.Text = row.Value;
    }
    private async void RedisListSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        state.IndexInput = RedisListIndexBox.Text ?? ""; state.ValueInput = RedisListValueBox.Text ?? "";
        await _vm.SaveListValueAsync(tab);
    }
    private async void RedisListInsertClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        state.IndexInput = RedisListIndexBox.Text ?? ""; state.ValueInput = RedisListValueBox.Text ?? "";
        await _vm.InsertListValueAsync(tab, append: false);
    }
    private async void RedisListAppendClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) { _vm.GetRedisBrowser(tab).ValueInput = RedisListValueBox.Text ?? ""; await _vm.InsertListValueAsync(tab, append: true); }
    }
    private async void RedisListDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) { _vm.GetRedisBrowser(tab).IndexInput = RedisListIndexBox.Text ?? ""; await _vm.DeleteListValueAsync(tab); }
    }
    private async void RedisListPrevClick(object? sender, RoutedEventArgs e) { if (_shownRedisBrowserTab is { } tab) await _vm.LoadListPageAsync(tab, false); }
    private async void RedisListNextClick(object? sender, RoutedEventArgs e) { if (_shownRedisBrowserTab is { } tab) await _vm.LoadListPageAsync(tab, true); }

    // ---------- Set ----------
    private void RedisSetListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_renderingRedisBrowser || _shownRedisBrowserTab is not { } tab || RedisSetList.SelectedItem is not RedisSetRow row) return;
        var state = _vm.GetRedisBrowser(tab);
        state.SelectedSetRow = row;
        state.MemberInput = row.Member;
        if (RedisSetMemberBox is not null) RedisSetMemberBox.Text = row.Member;
    }
    private async void RedisSetAddClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) { _vm.GetRedisBrowser(tab).MemberInput = RedisSetMemberBox.Text ?? ""; await _vm.AddSetMemberAsync(tab); }
    }
    private async void RedisSetDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) { _vm.GetRedisBrowser(tab).MemberInput = RedisSetMemberBox.Text ?? ""; await _vm.DeleteSetMemberAsync(tab); }
    }
    private async void RedisSetMoreClick(object? sender, RoutedEventArgs e) { if (_shownRedisBrowserTab is { } tab) await _vm.LoadMoreSetAsync(tab); }

    // ---------- ZSet ----------
    private void RedisZSetGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_renderingRedisBrowser || _shownRedisBrowserTab is not { } tab || RedisZSetGrid.SelectedItem is not RedisZSetRow row) return;
        var state = _vm.GetRedisBrowser(tab);
        state.SelectedZRow = row;
        state.ZMemberInput = row.Member;
        state.ZScoreInput = row.Score.ToString(CultureInfo.InvariantCulture);
        RedisZMemberBox.Text = state.ZMemberInput;
        RedisZScoreBox.Text = state.ZScoreInput;
    }
    private async void RedisZAddClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        state.ZMemberInput = RedisZMemberBox.Text ?? ""; state.ZScoreInput = RedisZScoreBox.Text ?? "";
        await _vm.SaveZSetMemberAsync(tab, isNew: true);
    }
    private async void RedisZSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is not { } tab) return;
        var state = _vm.GetRedisBrowser(tab);
        state.ZMemberInput = RedisZMemberBox.Text ?? ""; state.ZScoreInput = RedisZScoreBox.Text ?? "";
        await _vm.SaveZSetMemberAsync(tab, isNew: false);
    }
    private async void RedisZDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisBrowserTab is { } tab) { _vm.GetRedisBrowser(tab).ZMemberInput = RedisZMemberBox.Text ?? ""; await _vm.DeleteZSetMemberAsync(tab); }
    }
    private async void RedisZPrevClick(object? sender, RoutedEventArgs e) { if (_shownRedisBrowserTab is { } tab) await _vm.LoadZSetPageAsync(tab, false); }
    private async void RedisZNextClick(object? sender, RoutedEventArgs e) { if (_shownRedisBrowserTab is { } tab) await _vm.LoadZSetPageAsync(tab, true); }

    // ---------- 对话框 ----------
    private async Task ShowNewRedisKeyDialogAsync(int? dbOverride = null)
    {
        var tab = _shownRedisBrowserTab ?? _vm.Tab;
        ConnectionProfile? profile = tab?.Connection;
        int db = dbOverride ?? tab?.RedisDbIndex ?? 0;
        if (profile is null)
        {
            profile = _vm.Connection;
            if (profile is null) { _vm.Log("请先选择 Redis 连接。", "Warn"); return; }
            profile = MainViewModel.CloneForDatabase(profile, db.ToString());
        }
        var dialog = DialogUi.Dialog("新建 Key · db" + db, 560, 540);
        dialog.CanResize = false;
        var kindBox = new ComboBox
        {
            ItemsSource = new[] { "String", "Hash", "List", "Set", "Sorted Set" },
            SelectedIndex = 0
        };
        var nameBox = new TextBox { Watermark = "Key 名称" };
        var contentBox = new TextBox { AcceptsReturn = true, Height = 120, Watermark = "初始值文本" };
        var hint = new TextBlock { Text = "String 初始文本（可为空字符串）", Classes = { "hint" }, TextWrapping = TextWrapping.Wrap };
        var ttlBox = new TextBox { Watermark = "有效期秒数（≥1，可留空表示永久）" };
        var status = DialogUi.Status();

        void UpdateHint()
        {
            hint.Text = kindBox.SelectedIndex switch
            {
                1 => "Hash 每行一个 字段=值（至少一行）",
                2 => "List 每行一个元素（至少一行）",
                3 => "Set 每行一个成员（至少一行）",
                4 => "Sorted Set 每行一个 成员=分数（至少一行，分数支持小数）",
                _ => "String 初始文本（可为空字符串）"
            };
        }
        kindBox.SelectionChanged += (_, _) => UpdateHint();

        var create = DialogUi.Primary("创建", () => { }, 88);
        create.Click += async (_, _) =>
        {
            int? ttl = null;
            string ttlRaw = ttlBox.Text?.Trim() ?? "";
            if (ttlRaw.Length > 0)
            {
                if (!int.TryParse(ttlRaw, out int sec) || sec < 1) { status.Text = "请输入大于等于 1 的整数秒数。"; status.Classes.Add("error"); return; }
                ttl = sec;
            }
            var kind = kindBox.SelectedIndex switch
            {
                1 => RedisKeyKind.Hash, 2 => RedisKeyKind.List, 3 => RedisKeyKind.Set, 4 => RedisKeyKind.SortedSet, _ => RedisKeyKind.String
            };
            create.IsEnabled = false;
            try
            {
                bool ok = await _vm.CreateRedisKeyAsync(profile, db, kind, nameBox.Text?.Trim() ?? "", contentBox.Text ?? "", ttl);
                if (ok) dialog.Close(true);
                else { status.Text = _vm.Status; status.Classes.Add("error"); }
            }
            catch (Exception ex) { status.Text = ex.Message; status.Classes.Add("error"); }
            finally { create.IsEnabled = true; }
        };

        var body = new StackPanel { Margin = new Thickness(24, 18), Spacing = 4 };
        body.Children.Add(DialogUi.Field("数据类型", kindBox));
        body.Children.Add(DialogUi.Field("Key 名称", nameBox));
        body.Children.Add(hint);
        body.Children.Add(DialogUi.Field("初始内容", contentBox));
        body.Children.Add(DialogUi.Field("有效期 TTL", ttlBox));
        dialog.Content = DialogUi.Shell("新建 Key", $"{profile.Name} / db{db}", body, DialogUi.Footer(status, DialogUi.Secondary("取消", () => dialog.Close(false), 88), create));
        await dialog.ShowDialog<bool>(this);
        if (_shownRedisBrowserTab is { } current) RenderRedisBrowser(current);
    }

    private async Task ShowRenameRedisKeyDialogAsync(byte[]? keyBytes)
    {
        var tab = _shownRedisBrowserTab ?? _vm.Tab;
        if (keyBytes is null || tab?.Connection is not { } profile) return;
        var dialog = DialogUi.Dialog("重命名 Key", 520, 360);
        dialog.CanResize = false;
        var nameBox = new TextBox { Text = RedisLabelOf(keyBytes) };
        var overwriteBox = new CheckBox { Content = "若目标名称已存在则覆盖原 Key（危险操作）", IsChecked = false };
        var status = DialogUi.Status();
        var okButton = DialogUi.Primary("确定", () => { }, 88);
        okButton.Click += async (_, _) =>
        {
            string newName = nameBox.Text?.Trim() ?? "";
            bool overwrite = overwriteBox.IsChecked == true;
            okButton.IsEnabled = false;
            try
            {
                if (string.Equals(newName, RedisLabelOf(keyBytes), StringComparison.Ordinal))
                {
                    status.Text = "新名称与原名称相同";
                    return;
                }
                if (!overwrite && await KeyExistsOnServerAsync(profile, tab.RedisDbIndex, newName))
                {
                    if (!await DialogUi.ConfirmAsync(this, $"目标 Key “{newName}”已存在。要覆盖它吗？覆盖将删除目标原有数据。", "覆盖目标 Key")) { status.Text = "已取消重命名"; return; }
                    overwrite = true;
                }
                bool ok = await _vm.RenameRedisKeyAsync(profile, tab.RedisDbIndex, keyBytes, newName, overwrite);
                if (ok) { dialog.Close(true); }
                else { status.Text = _vm.Status; status.Classes.Add("error"); }
            }
            catch (Exception ex) { status.Text = ex.Message; status.Classes.Add("error"); }
            finally { okButton.IsEnabled = true; }
        };
        var body = new StackPanel { Margin = new Thickness(24, 18) };
        body.Children.Add(DialogUi.Field("新 Key 名称", nameBox));
        body.Children.Add(overwriteBox);
        dialog.Content = DialogUi.Shell("重命名 Key", $"{profile.Name} / db{tab.RedisDbIndex}", body, DialogUi.Footer(status, DialogUi.Secondary("取消", () => dialog.Close(false), 88), okButton));
        await dialog.ShowDialog<bool>(this);
        if (_shownRedisBrowserTab is { } current) RenderRedisBrowser(current);
    }

    private async Task<bool> KeyExistsOnServerAsync(ConnectionProfile profile, int db, string keyName)
    {
        var session = _vm.RedisSessions.GetSharedSession(profile);
        var meta = await session.GetKeyMetaAsync(db, Encoding.UTF8.GetBytes(keyName), CancellationToken.None);
        return meta is not null;
    }
}