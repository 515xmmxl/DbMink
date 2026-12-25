using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Views;
using DbMink.ViewModels;

namespace DbMink.Checks;

internal static class RedisUiChecks
{
    public static void Pump(int ms = 120)
    {
        long end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(3); }
        Dispatcher.UIThread.RunJobs();
    }

    public static void RunUi(MainWindow window, Action<bool, string> check)
    {
        var vm = (MainViewModel)window.DataContext!;
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var factory = new FakeRedisSessionFactory();
        var server = factory.Server;
        vm.Settings.PersistLogs = false;
        vm.SetRedisSessionFactory(factory);

        var profile = new ConnectionProfile { Name = "UI-Redis", Kind = DatabaseKind.Redis, Host = "127.0.0.1", Port = 6379, Database = "2" };
        server.DatabaseCount = 16;
        server.SeedString(2, "user:1", "{\"name\":\"张三\"}", ttlSeconds: 600);
        server.SeedString(2, "user:2", "plain value", ttlSeconds: 300);
        server.SeedHash(2, "user:hash1", 5);
        server.SeedList(2, "list:a", "l0", "l1", "l2");
        server.SeedSet(2, "set:a", "m1", "m2");
        server.SeedZSet(2, "zset:a", ("za", 1.5), ("zb", 2.5));

        vm.Connections.Add(profile);
        vm.RebuildTree();
        var connNode = vm.Nodes.Single(n => n.Profile.Id == profile.Id);
        RedisBrowserChecks.Wait(vm.ExpandAsync(connNode));
        Dispatcher.UIThread.RunJobs();
        var dbNode = connNode.Children.Single(n => n.Database == "2");

        // 1. 右键菜单隔离（AC-003、AC-032）
        var buildMenu = typeof(MainWindow).GetMethod("BuildTreeContextMenu", flags)!;
        buildMenu.Invoke(window, [dbNode]);
        var menuItems = window.FindControl<TreeView>("ObjectTree")!.ContextMenu!.ItemsSource!.OfType<MenuItem>().ToArray();
        string[] Headers() => menuItems.Select(m => m.Header?.ToString() ?? "").ToArray();
        check(Headers().Contains("打开 Key 浏览") && Headers().Contains("新建 Key") && Headers().Contains("新建命令行")
            && !Headers().Contains("关闭数据库") && !Headers().Contains("新建表") && !Headers().Contains("删除数据库") && !Headers().Contains("运行 SQL 文件"),
            "Redis db context menu shows Redis actions without SQL database actions");

        buildMenu.Invoke(window, [connNode]);
        menuItems = window.FindControl<TreeView>("ObjectTree")!.ContextMenu!.ItemsSource!.OfType<MenuItem>().ToArray();
        check(Headers().Contains("打开连接") || Headers().Contains("关闭连接"), "Redis connection context menu keeps connection open/close toggle");

        // 2. 双击 db2 打开 Key 浏览面板（AC-004、AC-032）
        window.FindControl<TreeView>("ObjectTree")!.SelectedItem = dbNode;
        typeof(MainWindow).GetMethod("OpenSelected", flags)!.Invoke(window, null);
        Pump(200);
        var browserPanel = window.FindControl<Border>("RedisBrowserPanel")!;
        var tab = vm.Tab!;
        check(tab.IsRedisBrowserTab && browserPanel.IsVisible && !window.FindControl<Border>("EditorPane")!.IsVisible
            && !window.FindControl<Grid>("ResultsPane")!.IsVisible && window.FindControl<Grid>("ConnectionBar")!.IsVisible
            && tab.Title == "Key 浏览 · db2",
            "opening Redis db via tree displays RedisBrowserPanel and shared context bar without SQL panes");
        check(!window.FindControl<MenuItem>("ToolsCreateTable")!.IsEnabled && !window.FindControl<MenuItem>("QueryRunMenuItem")!.IsEnabled,
            "SQL menu items disabled on Redis browser tab");

        // 3. 选中 Key 编辑保存、TTL 输入校验与预览切换（AC-008、AC-012、AC-013、AC-026、AC-027、AC-029）
        var list = window.FindControl<ListBox>("RedisKeyList")!;
        var stringItem = FindItemByKey(list, "user:1");
        list.SelectedItem = stringItem;
        Pump(200);
        var editor = window.FindControl<TextBox>("RedisStringEditor")!;
        check(window.FindControl<TextBlock>("RedisDetailTitle")!.Text!.Contains("user:1") && window.FindControl<Grid>("RedisStringPane")!.IsVisible
            && editor.Text == "{\"name\":\"张三\"}",
            "selecting String row in RedisKeyList renders detail title and editor content");
        if (Environment.GetEnvironmentVariable("DBMINK_REDIS_BROWSER_PREVIEW") is { Length: > 0 } sp)
        {
            var oldW = window.Width; window.Width = 1360; window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Pump(100);
            using var f = window.CaptureRenderedFrame(); f!.Save(sp);
            window.Width = oldW; window.UpdateLayout();
        }

        editor.Text = "{\"name\":\"李四\"}";
        Pump(50);
        check(tab.IsAuxDirty && tab.DisplayTitle.Contains("•"), "typing in Redis String editor marks tab dirty");
        Click(window, "RedisSaveStringButton");
        Pump(200);
        check(!tab.IsAuxDirty && Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("user:1"))!.Str!) == "{\"name\":\"李四\"}"
            && server.GetEntry(2, Encoding.UTF8.GetBytes("user:1"))!.ExpireAt - server.NowSeconds == 600,
            "clicking save button writes String immediately and keeps original TTL");

        var ttlBox = window.FindControl<TextBox>("RedisTtlInput")!;
        ttlBox.Text = "0";
        Click(window, "RedisApplyTtlButton");
        Pump(100);
        check(window.FindControl<TextBlock>("RedisDetailStatus")!.Text!.Contains("大于等于 1"),
            "invalid TTL 0 shows inline Chinese validation message");
        ttlBox.Text = "120";
        Click(window, "RedisApplyTtlButton");
        Pump(120);
        check(window.FindControl<TextBlock>("RedisTtlText")!.Text == "120 秒", "applying valid TTL updates displayed TTL label");

        var modeCombo = window.FindControl<ComboBox>("RedisViewModeCombo")!;
        modeCombo.SelectedIndex = 2; // HEX
        Pump(60);
        check(editor.IsReadOnly && editor.Text == RedisHex(server, "user:1"), "selecting HEX preview makes editor read-only and shows exact hex");
        modeCombo.SelectedIndex = 0;
        Pump(60);
        check(!editor.IsReadOnly, "switching back to text preview makes editor editable again");

        // 4. Hash / List / Set / ZSet 面板切换与字段编辑（AC-009、AC-010、AC-011）
        SelectKeyByName(list, "user:hash1"); Pump(200);
        var hashGrid = window.FindControl<DataGrid>("RedisHashGrid")!;
        check(window.FindControl<Grid>("RedisHashPane")!.IsVisible && !window.FindControl<Grid>("RedisStringPane")!.IsVisible
            && hashGrid.ItemsSource!.Cast<object>().Count() == 5,
            "selecting Hash key shows Hash pane with rows");
        if (Environment.GetEnvironmentVariable("DBMINK_REDIS_HASH_PREVIEW") is { Length: > 0 } hp)
        {
            var oldW = window.Width; window.Width = 1360; window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Pump(100);
            using var f = window.CaptureRenderedFrame(); f!.Save(hp);
            window.Width = oldW; window.UpdateLayout();
        }
        hashGrid.SelectedIndex = 0; Pump(40);
        var hashValBox = window.FindControl<TextBox>("RedisHashValueBox")!;
        hashValBox.Text = "updated-v";
        Click(window, "RedisHashSaveButton"); Pump(150);
        check(Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("user:hash1"))!.Hash[0].Value) == "updated-v",
            "editing hash value box and clicking save updates Redis hash");

        SelectKeyByName(list, "list:a"); Pump(200);
        check(window.FindControl<Grid>("RedisListPane")!.IsVisible && window.FindControl<DataGrid>("RedisListGrid")!.ItemsSource!.Cast<object>().Count() == 3,
            "selecting List key shows List pane with elements");
        window.FindControl<DataGrid>("RedisListGrid")!.SelectedIndex = 1; Pump(40);
        window.FindControl<TextBox>("RedisListValueBox")!.Text = "L1-new";
        Click(window, "RedisListSaveButton"); Pump(120);
        check(Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("list:a"))!.List[1]) == "L1-new", "list save button updates selected element");

        SelectKeyByName(list, "set:a"); Pump(200);
        window.FindControl<TextBox>("RedisSetMemberBox")!.Text = "m3";
        Click(window, "RedisSetAddButton"); Pump(120);
        check(server.GetEntry(2, Encoding.UTF8.GetBytes("set:a"))!.Set.Count == 3, "set add button adds member");

        SelectKeyByName(list, "zset:a"); Pump(200);
        check(window.FindControl<Grid>("RedisZSetPane")!.IsVisible, "selecting ZSet key shows ZSet pane");

        // 5. Key 右键菜单复制与真删除确认弹窗（AC-014、AC-033）
        SelectKeyByName(list, "user:2"); Pump(150);
        var keyContextMenu = list.ContextMenu!;
        typeof(MainWindow).GetMethod("BuildRedisKeyContextMenu", flags)!.Invoke(window, new object?[] { list });
        var keyMenuItems = keyContextMenu.ItemsSource!.OfType<MenuItem>().ToArray();
        check(keyMenuItems.Any(m => m.Header?.ToString() == "复制 Key 名称") && keyMenuItems.Any(m => m.Header?.ToString() == "在命令行中查看"),
            "Redis key context menu offers copy name and open in console");
        keyMenuItems.Single(m => m.Header?.ToString() == "复制 Key 名称").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump(80);
        check(window.Clipboard!.GetTextAsync().GetAwaiter().GetResult() == "user:2", "copy key name menu puts full key name on clipboard");

        // 删除确认弹窗：先取消不删，再确认删除
        Click(window, "RedisDeleteDetailButton"); Pump(80);
        var cancelDialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible);
        check(cancelDialog is not null, "clicking delete key opens confirmation dialog");
        ClickDialogButton(cancelDialog!, "取消"); Pump(120);
        check(server.GetEntry(2, Encoding.UTF8.GetBytes("user:2")) is not null, "canceling delete confirmation keeps Redis key");

        Click(window, "RedisDeleteDetailButton"); Pump(80);
        var confirmDialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible);
        ClickDialogButton(confirmDialog!, "确认"); Pump(200);
        check(server.GetEntry(2, Encoding.UTF8.GetBytes("user:2")) is null, "confirming delete removes Redis key from server");

        // 6. 未保存草稿切换时弹出真实三选一对话框（AC-020）
        SelectKeyByName(list, "user:1"); Pump(150);
        editor.Text = "unsaved-abc"; Pump(50);
        // 选择列表另一项触发草稿拦截
        list.SelectedItem = FindItemByKey(list, "user:hash1");
        Pump(80);
        var draftDialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible);
        check(draftDialog is not null && draftDialog.GetVisualDescendants().OfType<Button>().Any(b => b.Content?.ToString() == "放弃修改"),
            "switching key with unsaved draft opens 3-choice dialog including discard");
        ClickDialogButton(draftDialog!, "取消"); Pump(120);
        check(vm.GetRedisBrowser(tab).EditText == "unsaved-abc", "choosing cancel in draft dialog preserves unsaved editor text");
        // 丢弃以清理脏状态
        list.SelectedItem = FindItemByKey(list, "user:hash1"); Pump(80);
        draftDialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible);
        if (draftDialog is not null) { ClickDialogButton(draftDialog, "放弃修改"); Pump(120); }

        // 分组行点击切换展开/收起与手风琴互斥，且不会因同步重建 ItemsSource 触发 SelectionModel 崩溃
        if (vm.GetRedisBrowser(tab).ExpandedGroup == "user") vm.ToggleRedisGroup(tab, "user");
        Pump(50);
        RedisKeyListItem GroupRow(string name) => list.ItemsSource!.Cast<RedisKeyListItem>().First(i => i.IsGroup && i.GroupName == name);
        bool UserKeysVisible() => list.ItemsSource!.Cast<RedisKeyListItem>().Any(i => !i.IsGroup && i.Label.StartsWith("user:"));
        list.SelectedItem = GroupRow("user");
        Pump(300);
        check(vm.GetRedisBrowser(tab).ExpandedGroup == "user" && UserKeysVisible(),
            "selecting a collapsed group row expands its keys without crashing");
        var otherGroupName = list.ItemsSource!.Cast<RedisKeyListItem>().First(i => i.IsGroup && i.GroupName != "user").GroupName;
        list.SelectedItem = GroupRow(otherGroupName);
        Pump(300);
        check(vm.GetRedisBrowser(tab).ExpandedGroup == otherGroupName && !UserKeysVisible(),
            "expanding another group collapses the previously expanded group");
        list.SelectedItem = GroupRow(otherGroupName);
        Pump(300);
        check(vm.GetRedisBrowser(tab).ExpandedGroup is null,
            "selecting the expanded group row again collapses it");

        // 关闭标签清理面板显示
        typeof(MainWindow).GetMethod("CloseTabAsync", flags)!.Invoke(window, [tab]);
        Pump(120);
        check(!browserPanel.IsVisible && !vm.Tabs.Contains(tab), "closing Redis browser tab removes it and hides panel");
        foreach (var w in window.OwnedWindows.Where(w => w.IsVisible).ToList()) w.Close();
        Pump(50);
        // 清理测试连接避免影响后续套件
        vm.Connections.Remove(profile);
        vm.RebuildTree();
    }

    private static string RedisKeyCodecText(RedisKeyEntry k) => k.DisplayKey;
    private static RedisKeyListItem? FindItemByKey(ListBox list, string key)
    {
        var item = list.ItemsSource!.Cast<RedisKeyListItem>().FirstOrDefault(i => i.Entry is { } e && Encoding.UTF8.GetString(e.KeyBytes) == key);
        // 分组默认收起时，测试定位组内子项前先展开其所属前缀组
        int sep = key.IndexOf(':');
        if (item is null && sep > 0 && list.DataContext is MainViewModel vm && vm.Tab is { IsRedisBrowserTab: true } tab
            && vm.GetRedisBrowser(tab).KeyItems.Any(i => i.IsGroup && i.GroupName == key[..sep]))
        {
            vm.ToggleRedisGroup(tab, key[..sep]);
            item = list.ItemsSource!.Cast<RedisKeyListItem>().FirstOrDefault(i => i.Entry is { } e && Encoding.UTF8.GetString(e.KeyBytes) == key);
        }
        return item;
    }

    private static void SelectKeyByName(ListBox list, string name)
    {
        var item = FindItemByKey(list, name);
        list.SelectedItem = item;
        if (item is not null) list.ScrollIntoView(item);
    }

    private static string RedisHex(FakeRedisServer server, string key)
        => Convert.ToHexString(server.GetEntry(2, Encoding.UTF8.GetBytes(key))!.Str!);

    private static void Click(Window window, string name)
    {
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickDialogButton(Window? dialog, string content)
    {
        if (dialog is null) throw new Exception("Dialog not open for button " + content);
        var btn = dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content?.ToString() == content)
            ?? throw new Exception("Dialog button missing: " + content);
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}