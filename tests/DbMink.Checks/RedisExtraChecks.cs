using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.Views;
using DbMink.ViewModels;

namespace DbMink.Checks;

internal static class RedisExtraChecks
{
    public static async Task RunPureExtraAsync(Action<bool, string> check)
    {
        // 中文 JSON 美化保留中文原字可读性（AC-027）
        bool okJson = RedisValueCodec.TryFormatJson("{\"name\":\"张三\"}", out var pretty, out _);
        check(okJson && pretty.Contains("张三") && pretty.Contains("\n"), "JSON pretty preview keeps Chinese characters readable instead of unicode escapes");

        // ACL 用户名+密码认证流程（AC-001、AC-002）
        {
            var aclServer = new FakeRedisServer { ExpectedUser = "acluser", ExpectedPassword = "aclpass" };
            var aclProfile = new ConnectionProfile { Kind = DatabaseKind.Redis, Username = "acluser", Password = "aclpass" };
            var cs = new FakeRedisConsoleSession(aclServer, aclProfile);
            var rWrong = cs.ExecuteAsync(RedisCommandParser.ParseBatch("AUTH acluser wrong").First(), CancellationToken.None).GetAwaiter().GetResult();
            var rNoAuth = cs.ExecuteAsync(new[] { Encoding.ASCII.GetBytes("GET"), Encoding.ASCII.GetBytes("k") }, CancellationToken.None).GetAwaiter().GetResult();
            var rRight = cs.ExecuteAsync(RedisCommandParser.ParseBatch("AUTH acluser aclpass").First(), CancellationToken.None).GetAwaiter().GetResult();
            check(rWrong.Kind == RedisReplyKind.Error && rNoAuth.Kind == RedisReplyKind.Error && rRight.Text == "OK" && cs.Authenticated,
                "ACL username password auth rejects wrong credentials and accepts correct pair");
        }

        // AC-036 凭据本地落盘与备份加密
        string dir = Path.Combine(Path.GetTempPath(), "dbmink-redis-crypto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new WorkspaceStore(dir);
            var profile = new ConnectionProfile
            {
                Kind = DatabaseKind.Redis,
                Name = "加密Redis",
                Username = "acluser",
                Password = "redis-secret-pw-123",
                Database = "5",
                Ssh = new SshOptions { Enabled = true, Host = "jump", Username = "sshuser", Password = "ssh-pw-456", Passphrase = "key-pass-789" }
            };
            await store.SaveConnectionsAsync([profile]);
            string diskText = await File.ReadAllTextAsync(Path.Combine(dir, "connections.json"));
            var loaded = (await store.LoadConnectionsAsync()).Single();
            check(!diskText.Contains("redis-secret-pw-123") && !diskText.Contains("ssh-pw-456") && !diskText.Contains("key-pass-789")
                && loaded.Kind == DatabaseKind.Redis && loaded.Password == "redis-secret-pw-123" && loaded.Username == "acluser" && loaded.Database == "5"
                && loaded.Ssh.Password == "ssh-pw-456" && loaded.Ssh.Passphrase == "key-pass-789",
                "Redis and SSH passwords are AES encrypted on disk and roundtrip cleanly");

            var bytes = PortableWorkspace.Encrypt(new WorkspaceBackup([profile], ["缓存组"], []), "backup-password-123");
            string rawBackup = Encoding.UTF8.GetString(bytes);
            var restored = PortableWorkspace.Decrypt(bytes, "backup-password-123");
            check(!rawBackup.Contains("redis-secret-pw-123") && restored.Connections.Single().Kind == DatabaseKind.Redis
                && restored.Connections.Single().Password == "redis-secret-pw-123" && restored.Connections.Single().Database == "5",
                "encrypted workspace backup roundtrips Redis connection without exposing password");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    public static void RunUiExtra(MainWindow window, Action<bool, string> check)
    {
        var vm = (MainViewModel)window.DataContext!;
        var factory = new FakeRedisSessionFactory();
        var server = factory.Server;
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        vm.Settings.PersistLogs = false;
        vm.SetRedisSessionFactory(factory);

        var profile = new ConnectionProfile { Name = "扩展UI-Redis", Kind = DatabaseKind.Redis, Database = "1" };
        vm.Connections.Add(profile);
        vm.RebuildTree();
        var browserTask = vm.OpenRedisBrowserAsync(profile, 1);
        RedisBrowserChecks.Wait(browserTask);
        RedisUiChecks.Pump(120);

        // 新建 Key 对话框（AC-015）
        var tab = browserTask.Result!;
        window.FindControl<Button>("RedisNewKeyButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        RedisUiChecks.Pump(80);
        var newDialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible && (w.Title ?? "").StartsWith("新建 Key"));
        check(newDialog is not null, "New Key toolbar button opens New Key dialog");
        if (newDialog is not null)
        {
            var boxes = newDialog.GetVisualDescendants().OfType<TextBox>().ToList();
            boxes[0].Text = "created-from-ui";
            boxes[1].Text = "from dialog value";
            var createBtn = newDialog.GetVisualDescendants().OfType<Button>().First(b => b.Content?.ToString() == "创建");
            createBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            RedisUiChecks.Pump(200);
            check(server.GetEntry(1, Encoding.UTF8.GetBytes("created-from-ui")) is { } e && Encoding.UTF8.GetString(e.Str!) == "from dialog value"
                && !newDialog.IsVisible,
                "filling New Key dialog and confirming creates key on Redis and closes dialog");
            if (newDialog.IsVisible) newDialog.Close();
        }

        // 重命名对话框（AC-014）
        var list = window.FindControl<ListBox>("RedisKeyList")!;
        var item = list.ItemsSource!.Cast<RedisKeyListItem>().FirstOrDefault(i => i.Entry is { } ke && Encoding.UTF8.GetString(ke.KeyBytes) == "created-from-ui");
        list.SelectedItem = item;
        RedisUiChecks.Pump(150);
        window.FindControl<Button>("RedisRenameDetailButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        RedisUiChecks.Pump(80);
        var renDialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible && (w.Title ?? "").StartsWith("重命名 Key"));
        check(renDialog is not null, "Rename button opens rename Key dialog");
        if (renDialog is not null)
        {
            var nameBox = renDialog.GetVisualDescendants().OfType<TextBox>().First();
            nameBox.Text = "renamed-from-ui";
            var okBtn = renDialog.GetVisualDescendants().OfType<Button>().First(b => b.Content?.ToString() == "确定");
            okBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            RedisUiChecks.Pump(250);
            check(server.GetEntry(1, Encoding.UTF8.GetBytes("renamed-from-ui")) is not null
                && server.GetEntry(1, Encoding.UTF8.GetBytes("created-from-ui")) is null,
                "confirming rename dialog renames key on server");
            if (renDialog.IsVisible) renDialog.Close();
        }

        // 深色主题切换适配（AC-037）
        var applySettings = typeof(MainWindow).GetMethod("ApplySettings", flags)!;
        vm.Settings.Dark = true;
        applySettings.Invoke(window, null);
        RedisUiChecks.Pump(80);
        check(window.RequestedThemeVariant == ThemeVariant.Dark && window.FindControl<Border>("RedisBrowserPanel")!.IsVisible,
            "dark theme applies to Redis browser panel cleanly");
        if (Environment.GetEnvironmentVariable("DBMINK_REDIS_DARK_PREVIEW") is { Length: > 0 } dp)
        {
            var oldW = window.Width; window.Width = 1280; window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); RedisUiChecks.Pump(80);
            using var f = window.CaptureRenderedFrame(); f!.Save(dp);
            window.Width = oldW; window.UpdateLayout();
        }
        vm.Settings.Dark = false;
        applySettings.Invoke(window, null);
        RedisUiChecks.Pump(50);
        check(window.RequestedThemeVariant == ThemeVariant.Light, "switching back restores light theme for subsequent suites");

        foreach (var w in window.OwnedWindows.Where(w => w.IsVisible).ToList()) w.Close();
        typeof(MainWindow).GetMethod("CloseTabAsync", flags)!.Invoke(window, [tab]);
        RedisUiChecks.Pump(80);
        vm.Connections.Remove(profile);
        vm.RebuildTree();
        RedisUiChecks.Pump(50);
    }
}
