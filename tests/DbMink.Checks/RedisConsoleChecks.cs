using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Views;
using DbMink.ViewModels;

namespace DbMink.Checks;

internal static class RedisConsoleChecks
{
    private static void Wait(Task task) => RedisBrowserChecks.Wait(task);
    private static T WaitResult<T>(Task<T> task) { Wait(task); return task.Result; }

    public static void RunVmConsole(Action<bool, string> check)
    {
        var factory = new FakeRedisSessionFactory();
        var server = factory.Server;
        var vm = new MainViewModel(null, factory);
        vm.Settings.PersistLogs = false;
        var profile = new ConnectionProfile { Name = "终端Redis", Kind = DatabaseKind.Redis, Database = "0" };
        vm.Connections.Add(profile);
        server.SeedHash(0, "h", 2);
        server.SeedList(0, "l", "a", "b");

        var tab = vm.OpenRedisConsole(profile, 0)!;
        var st = vm.GetRedisConsole(tab);

        // SELECT 切库与当前库同步（AC-016、AC-019）
        st.Input = "SELECT 3";
        check(WaitResult(vm.ExecuteRedisConsoleAsync(tab)) && st.CurrentDb == 3 && tab.RedisDbIndex == 3 && st.Entries.Last().ResultText == "OK",
            "console SELECT 3 succeeds and syncs CurrentDb and tab RedisDbIndex");
        st.Input = "SET in_db3 hello";
        WaitResult(vm.ExecuteRedisConsoleAsync(tab));
        check(server.GetEntry(3, Encoding.UTF8.GetBytes("in_db3")) is not null && server.GetEntry(0, Encoding.UTF8.GetBytes("in_db3")) is null,
            "command after SELECT runs against selected db3 and not db0");
        check(tab.ContextLabel.Contains("db3"), "console tab ContextLabel reflects switched logical database");

        // 多行执行与单条失败不中断、Nil 与数组格式化（AC-016、AC-018、AC-031）
        server.SeedHash(3, "h", 2);
        st.Input = "PING\nBADCMD\nHGETALL h\nGET missing_key";
        int beforeCount = st.Entries.Count;
        check(WaitResult(vm.ExecuteRedisConsoleAsync(tab)) && st.Entries.Count == beforeCount + 4, "four-line batch appends four entries");
        var r1 = st.Entries[beforeCount];
        var r2 = st.Entries[beforeCount + 1];
        var r3 = st.Entries[beforeCount + 2];
        var r4 = st.Entries[beforeCount + 3];
        check(!r1.IsError && r1.ResultText == "PONG" && r2.IsError && r2.ResultText.Contains("unknown command") && !r3.IsError && r3.ResultText.Contains("1)") && !r4.IsError && r4.ResultText.Contains("空"),
            "batch continues after error entry and formats array and nil replies");
        check(st.LastSummary.Contains("共 4 条") && st.LastSummary.Contains("失败 1") && st.LastSummary.Contains("成功 3"),
            "batch summary shows total success and failure counts");

        // 引号解析错误整批不发送（AC-017）
        int serverCallsBefore = server.ExecutedCommands.Count;
        st.Input = "SET k \"unclosed";
        check(!WaitResult(vm.ExecuteRedisConsoleAsync(tab)) && server.ExecutedCommands.Count == serverCallsBefore && st.LastSummary.Length > 0,
            "unclosed quote rejects whole batch without sending to server");

        // 危险命令确认取消与确认、只读不弹（AC-034）
        server.SeedString(3, "keep", "yes");
        int confirmCalls = 0;
        vm.RedisConfirm = _ => { confirmCalls++; return Task.FromResult(false); };
        st.Input = "DEL keep\nFLUSHALL";
        check(!WaitResult(vm.ExecuteRedisConsoleAsync(tab)) && server.GetEntry(3, Encoding.UTF8.GetBytes("keep")) is not null && !server.ExecutedCommands.Contains("FLUSHALL") && !server.ExecutedCommands.Contains("DEL"),
            "canceled dangerous confirmation blocks entire batch including preceding DEL");

        vm.RedisConfirm = _ => { confirmCalls++; return Task.FromResult(true); };
        st.Input = "DEL keep\nFLUSHDB";
        confirmCalls = 0;
        check(WaitResult(vm.ExecuteRedisConsoleAsync(tab)) && confirmCalls == 1 && server.Db(3).Count == 0,
            "confirmed batch executes dangerous commands with single confirmation prompt");

        confirmCalls = 0;
        st.Input = "PING";
        WaitResult(vm.ExecuteRedisConsoleAsync(tab));
        check(confirmCalls == 0, "non-dangerous commands never ask confirmation");

        // AUTH 脱敏（AC-035）
        st.Input = "AUTH super_secret_999";
        WaitResult(vm.ExecuteRedisConsoleAsync(tab));
        check(st.Entries.Last().CommandText == "AUTH ****" && st.History.All(h => !h.Contains("super_secret_999")) && vm.Logs.All(l => !l.Contains("super_secret_999")),
            "AUTH password masked in entry command, history and application logs");
        int entriesBeforeMaskedReplay = st.Entries.Count;
        st.Input = "AUTH ****";
        check(!WaitResult(vm.ExecuteRedisConsoleAsync(tab)) && st.Entries.Count == entriesBeforeMaskedReplay && st.LastSummary.Contains("脱敏"),
            "replaying masked AUTH history is blocked until actual password is re-entered");

        // 停止长耗时并恢复（AC-030）
        server.CommandDelays["SLOWCMD"] = TimeSpan.FromSeconds(30);
        st.Input = "SLOWCMD";
        var execTask = vm.ExecuteRedisConsoleAsync(tab);
        var pumpDeadline = Environment.TickCount64 + 2000;
        while (!st.Running && Environment.TickCount64 < pumpDeadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        vm.StopRedisConsole(tab);
        Wait(execTask);
        var fakeConsole = factory.Consoles.Last(c => c.SeenCommands.Count >= 0);
        check(!st.Running && factory.Consoles.Any(c => c.ReconnectCount >= 1), "stopping long command resets Running and reconnects dedicated console session");
        st.Input = "PING";
        check(WaitResult(vm.ExecuteRedisConsoleAsync(tab)) && st.Entries.Last().ResultText == "PONG" && !st.Entries.Last().IsError,
            "console continues executing PING after canceled command");
    }

    public static void RunUiConsole(MainWindow window, Action<bool, string> check)
    {
        var vm = (MainViewModel)window.DataContext!;
        var factory = new FakeRedisSessionFactory();
        var server = factory.Server;
        server.SeedString(3, "alive", "yes");
        server.SeedHash(3, "h", 2);
        vm.Settings.PersistLogs = false;
        vm.SetRedisSessionFactory(factory);

        var profile = new ConnectionProfile { Name = "UI终端Redis", Kind = DatabaseKind.Redis, Database = "3" };
        vm.Connections.Add(profile);
        vm.RebuildTree();

        // 通过连接右键菜单打开命令行（AC-004、AC-032）
        var connNode = vm.Nodes.Single(n => n.Profile.Id == profile.Id);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(MainWindow).GetMethod("BuildTreeContextMenu", flags)!.Invoke(window, [connNode]);
        var menu = window.FindControl<TreeView>("ObjectTree")!.ContextMenu!.ItemsSource!.OfType<MenuItem>().ToArray();
        var consoleItem = menu.Single(m => m.Header?.ToString() == "新建命令行");
        consoleItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        RedisUiChecks.Pump(200);

        var panel = window.FindControl<Border>("RedisConsolePanel")!;
        var tab = vm.Tab!;
        check(tab.IsRedisConsoleTab && !tab.IsQueryTab && panel.IsVisible && !window.FindControl<Border>("EditorPane")!.IsVisible && !window.FindControl<Grid>("ResultsPane")!.IsVisible
            && !window.FindControl<MenuItem>("QueryRunMenuItem")!.IsEnabled,
            "tree context menu opens Redis console panel with SQL tools hidden and disabled");

        var input = window.FindControl<TextBox>("RedisConsoleInput")!;
        var runBtn = window.FindControl<Button>("RedisConsoleRunButton")!;
        input.Text = "PING\nBADCMD\nHGETALL h";
        runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RedisUiChecks.Pump(250);
        var summary = window.FindControl<TextBlock>("RedisConsoleSummary")!;
        var outputList = window.FindControl<ListBox>("RedisConsoleOutputList")!;
        var entries = outputList.ItemsSource!.Cast<RedisConsoleEntry>().ToList();
        check(summary.Text!.Contains("共 3 条") && summary.Text.Contains("失败 1") && entries.Count(e => e.IsError) == 1,
            "UI run button executes multiline commands and summarizes success and failure");
        if (Environment.GetEnvironmentVariable("DBMINK_REDIS_CONSOLE_PREVIEW") is { Length: > 0 } cp)
        {
            var oldW = window.Width; window.Width = 1280; window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); RedisUiChecks.Pump(80);
            using var f = window.CaptureRenderedFrame(); f!.Save(cp);
            window.Width = oldW; window.UpdateLayout();
        }

        input.Text = "SELECT 4";
        runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RedisUiChecks.Pump(150);
        check(window.FindControl<TextBlock>("RedisConsoleDbText")!.Text == "db4" && tab.RedisDbIndex == 4,
            "UI SELECT 4 updates header database badge to db4");

        // 危险命令真实弹窗取消与确认（AC-034）
        int flushesBefore = server.ExecutedCommands.Count(c => c == "FLUSHDB");
        input.Text = "FLUSHDB";
        runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RedisUiChecks.Pump(100);
        var dialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible);
        check(dialog is not null && dialog.Title!.Contains("确认"), "typing FLUSHDB opens danger confirmation dialog");
        ClickDialogButton(dialog!, "取消");
        RedisUiChecks.Pump(120);
        check(server.ExecutedCommands.Count(c => c == "FLUSHDB") == flushesBefore, "canceling danger dialog sends no FLUSHDB");

        input.Text = "FLUSHDB";
        runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RedisUiChecks.Pump(100);
        dialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible);
        ClickDialogButton(dialog!, "确认");
        RedisUiChecks.Pump(150);
        check(server.ExecutedCommands.Count(c => c == "FLUSHDB") == flushesBefore + 1, "confirming danger dialog executes FLUSHDB");

        // 补全与历史（AC-016、补全交互）
        input.Focus();
        input.Text = "HGE";
        RedisUiChecks.Pump(60);
        var suggest = window.FindControl<ListBox>("RedisConsoleSuggestList")!;
        check(suggest.IsVisible && suggest.Items.Count > 0, "typing command prefix shows suggestion list");
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
        RedisUiChecks.Pump(40);
        check(input.Text!.StartsWith("HGET", StringComparison.OrdinalIgnoreCase) && !suggest.IsVisible, "Tab accepts suggestion into command input and closes list");

        // Enter 执行与 Up 历史回填
        input.Text = "PING fromHistory";
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        RedisUiChecks.Pump(120);
        input.Text = "";
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
        RedisUiChecks.Pump(40);
        check(input.Text == "PING fromHistory", $"Up arrow recalls last masked history command into input (actual='{input.Text}', running={vm.GetRedisConsole(tab).Running}, summary='{vm.GetRedisConsole(tab).LastSummary}', inputState='{vm.GetRedisConsole(tab).Input}', histCount={vm.GetRedisConsole(tab).History.Count}, last=[{string.Join(" | ", vm.GetRedisConsole(tab).History.TakeLast(4))}])");

        // 清空输出与停止按钮
        ClickButton(window, "RedisConsoleClearButton");
        RedisUiChecks.Pump(40);
        check(outputList.Items.Count == 0, "clear output button empties console results");

        server.CommandDelays["SLOWCMD"] = TimeSpan.FromSeconds(30);
        input.Text = "SLOWCMD";
        runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RedisUiChecks.Pump(80);
        ClickButton(window, "RedisConsoleStopButton");
        RedisUiChecks.Pump(200);
        var st = vm.GetRedisConsole(tab);
        input.Text = "PING";
        runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RedisUiChecks.Pump(150);
        check(!st.Running && st.Entries.Last().ResultText.Contains("PONG"), "UI stop button cancels slow command and next command runs normally");

        // Ctrl+R 快捷键在 Redis 命令行执行命令而不是 SQL（AC-032）
        input.Text = "PING viaShortcut";
        input.Focus();
        window.KeyPress(Key.R, RawInputModifiers.Control, PhysicalKey.None, null);
        RedisUiChecks.Pump(150);
        check(st.Entries.Last().ResultText.Contains("viaShortcut"), "Ctrl+R on Redis console tab executes command input via shortcut");

        // 清理
        foreach (var w in window.OwnedWindows.Where(w => w.IsVisible).ToList()) w.Close();
        typeof(MainWindow).GetMethod("CloseTabAsync", flags)!.Invoke(window, [tab]);
        RedisUiChecks.Pump(100);
        check(!window.FindControl<Border>("RedisConsolePanel")!.IsVisible, "closing Redis console tab hides console panel");
        vm.Connections.Remove(profile);
        vm.RebuildTree();
        RedisUiChecks.Pump(50);
    }

    private static void ClickButton(Window w, string name)
    {
        w.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickDialogButton(Window dialog, string content)
    {
        var btn = dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content?.ToString() == content);
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}