using System.Text;
using Avalonia.Threading;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Checks;

internal static class RedisBrowserChecks
{
    public static void Wait(Task task)
    {
        var deadline = Environment.TickCount64 + 8000;
        while (!task.IsCompleted && Environment.TickCount64 < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(2); }
        task.GetAwaiter().GetResult();
    }

    public static void RunVm(Action<bool, string> check)
    {
        var factory = new FakeRedisSessionFactory();
        var server = factory.Server;
        var vm = new MainViewModel(null, factory) { Connection = null };
        vm.Settings.PersistLogs = false;
        var profile = new ConnectionProfile { Name = "本地Redis", Kind = DatabaseKind.Redis, Host = "127.0.0.1", Port = 6379, Database = "1" };
        vm.Connections.Add(profile);
        vm.RebuildTree();

        // 连接失败与重试（AC-021、AC-002）
        server.FailPing = true;
        check(!WaitResult(vm.ConnectRedisAsync(profile)) && vm.Logs.FirstOrDefault()?.Contains("连接失败") == true,
            "failed Redis ping reports Chinese connection failure and returns false");
        server.FailPing = false;
        check(WaitResult(vm.ConnectRedisAsync(profile)) && vm.IsOpen(profile), "successful Redis ping marks connection open");

        // 逻辑库树节点（AC-002、AC-003、AC-022）
        var connNode = vm.Nodes.Single(n => n.Profile.Id == profile.Id);
        server.DatabaseCount = 4;
        server.ConfigAllowed = true;
        Wait(vm.ExpandAsync(connNode));
        check(connNode.Children.Count == 4 && connNode.Children.Select(c => c.Label).SequenceEqual(new[] { "db0", "db1", "db2", "db3" }) && connNode.Children.All(c => c.Database != null && int.TryParse(c.Database, out _)),
            "Redis connection tree lists only logic database nodes without keys");

        var p2 = new ConnectionProfile { Name = "受限Redis", Kind = DatabaseKind.Redis, Database = "0" };
        vm.Connections.Add(p2);
        vm.RebuildTree();
        server.ConfigAllowed = false;
        var connNode2 = vm.Nodes.Single(n => n.Profile.Id == p2.Id);
        Wait(vm.ExpandAsync(connNode2));
        check(connNode2.Children.Count == 16, "CONFIG databases denied falls back to 16 logic databases");
        server.ConfigAllowed = true;
        // 恢复 profile 连接树供后续测试
        vm.Connections.Remove(p2);
        vm.RebuildTree();
        server.DatabaseCount = 16;
        connNode = vm.Nodes.Single(n => n.Profile.Id == profile.Id);
        Wait(vm.ExpandAsync(connNode));

        // 标签去重与类型互斥（AC-004、AC-032）
        var tab1 = WaitResult(vm.OpenRedisBrowserAsync(profile, 2))!;
        var tab2 = WaitResult(vm.OpenRedisBrowserAsync(profile, 2))!;
        check(tab1 != null && ReferenceEquals(tab1, tab2) && tab1.Title == "Key 浏览 · db2" && tab1.IsRedisBrowserTab && !tab1.IsTableTab && !tab1.IsQueryTab && vm.Tabs.Count(t => t.IsRedisBrowserTab) == 1,
            "opening same Redis db browser twice reuses one real workspace tab");
        var consoleTabSmoke = vm.OpenRedisConsole(profile, 2, "TYPE k1");
        check(consoleTabSmoke is { IsRedisConsoleTab: true, IsQueryTab: false } && consoleTabSmoke.Sql.StartsWith("TYPE ") && !consoleTabSmoke.IsDirty,
            "open Redis console tab sets prefill SQL baseline without dirty flag");
        vm.Tabs.Remove(consoleTabSmoke!);

        // 分批扫描、过滤、类型筛选与分组（AC-005、AC-006、AC-007）
        for (int i = 0; i < 100; i++) server.SeedString(2, $"user:{i}", $"v{i}");
        server.SeedHash(2, "user:hash:a", 2);
        for (int i = 0; i < 20; i++) server.SeedHash(2, $"user:h{i}", 2);
        for (int i = 0; i < 30; i++) server.SeedHash(2, $"order:{i}", 2);
        Wait(vm.LoadRedisKeysAsync(tab1!, reset: true));
        var st = vm.GetRedisBrowser(tab1!);
        check(st.LoadedKeys.Count == 100 && st.HasMore && st.KeyCountText.Contains("100") && st.ScanCursor != "0",
            "key browser initially loads one 100-key page with cursor and load-more hint");
        Wait(vm.LoadRedisKeysAsync(tab1!, reset: false));
        check(st.LoadedKeys.Count > 100 && st.LoadedKeys.Select(k => Convert.ToBase64String(k.KeyBytes)).Distinct().Count() == st.LoadedKeys.Count,
            "load more appends more keys without duplicates");

        st.Pattern = "user:*";
        Wait(vm.LoadRedisKeysAsync(tab1!, reset: true));
        check(st.LoadedKeys.Count > 0 && st.LoadedKeys.All(k => RedisValueCodec.DecodeText(k.KeyBytes).Text.StartsWith("user:")),
            "pattern filter restricts scanned keys to glob match");

        st.Pattern = "*"; st.TypeFilter = RedisKeyKind.Hash;
        Wait(vm.LoadRedisKeysAsync(tab1!, reset: true));
        check(st.LoadedKeys.Count > 0 && st.LoadedKeys.All(k => k.Kind == RedisKeyKind.Hash),
            "type filter returns only hash keys");

        st.TypeFilter = null; st.GroupByDelimiter = true;
        Wait(vm.LoadRedisKeysAsync(tab1!, reset: true));
        st.Pattern = "user:*";
        Wait(vm.LoadRedisKeysAsync(tab1!, reset: true));
        vm.RebuildRedisKeyItems(tab1);
        check(st.KeyItems.Any(i => i.IsGroup && i.GroupName == "user") && !st.KeyItems.Any(i => !i.IsGroup && i.Label.StartsWith("user:")),
            "colon delimiter groups start collapsed showing only group headers");
        vm.ToggleRedisGroup(tab1, "user");
        check(st.ExpandedGroup == "user" && st.KeyItems.Any(i => !i.IsGroup && i.Label.StartsWith("user:")), "expanding group shows its child keys");
        vm.ToggleRedisGroup(tab1, "user");
        check(st.ExpandedGroup is null && !st.KeyItems.Any(i => !i.IsGroup && i.Label.StartsWith("user:")), "collapsing group hides its child keys");
        st.GroupByDelimiter = false;
        vm.RebuildRedisKeyItems(tab1);
        check(st.KeyItems.All(i => !i.IsGroup) && st.KeyItems.Any(i => i.Label.StartsWith("user:")), "turning off grouping lists full flat keys");

        // String 保留 TTL、TTL 设置与校验、预览隔离、二进制与草稿（AC-008、AC-012、AC-013、AC-020、AC-023、AC-026、AC-027、AC-029）
        server.SeedString(2, "user:json", "{\"a\":1}", ttlSeconds: 3600);
        var jsonEntry = MakeEntry(2, "user:json", RedisKeyKind.String, "string");
        check(WaitResult(vm.SelectRedisKeyAsync(tab1, jsonEntry)) && st.Meta?.Kind == RedisKeyKind.String && st.EditText.Contains("a") && st.TtlText.Contains("3600"),
            "selecting String key shows text editor and TTL metadata");
        st.EditText = "{\"a\":2}";
        check(tab1.IsAuxDirty && st.IsDirtyDraft && tab1.DisplayTitle.EndsWith("•"), "editing string marks aux dirty and shows tab dirty dot");
        check(WaitResult(vm.SaveRedisStringAsync(tab1)) && Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("user:json"))!.Str!) == "{\"a\":2}"
            && server.GetEntry(2, Encoding.UTF8.GetBytes("user:json"))!.ExpireAt is { } exp && exp - server.NowSeconds == 3600 && !tab1.IsAuxDirty,
            "saving String preserves original TTL by default and clears dirty flag");

        st.TtlInput = "7200";
        check(WaitResult(vm.ApplyRedisTtlAsync(tab1, false)) && st.Meta!.TtlSeconds == 7200, "applying TTL 7200 updates server expiration");
        check(WaitResult(vm.ApplyRedisTtlAsync(tab1, true)) && st.Meta!.TtlSeconds == -1 && st.TtlText == "永久", "persist TTL sets key to permanent");

        foreach (var bad in new[] { "0", "-5", "abc" })
        {
            st.TtlInput = bad;
            check(!WaitResult(vm.ApplyRedisTtlAsync(tab1, false)) && st.Meta!.TtlSeconds == -1 && st.StatusMessage.Contains("大于等于 1"),
                "invalid TTL input " + bad + " rejected without touching server");
        }

        st.EditText = st.OriginalText = "{\"a\":1}";
        vm.SetRedisViewMode(tab1, "JsonPreview");
        check(st.EditorReadOnly && st.DisplayValueText.Contains('\n') && !st.IsDirtyDraft && !tab1.IsAuxDirty,
            "JSON preview formats read-only without dirtying original edit text");
        server.SeedString(2, "plain", "not json");
        var plainEntry = MakeEntry(2, "plain", RedisKeyKind.String, "string");
        vm.SetRedisViewMode(tab1, "Text");
        WaitResult(vm.SelectRedisKeyAsync(tab1, plainEntry));
        st.EditText = "draft text"; // 未保存文本不被预览切换覆盖
        bool dirtyBeforePreview = st.IsDirtyDraft;
        vm.SetRedisViewMode(tab1, "JsonPreview");
        check(st.PreviewMessage.Contains("JSON") && st.EditText == "draft text" && st.IsDirtyDraft == dirtyBeforePreview && !st.SaveStringEnabled,
            "non-JSON preview keeps edit buffer and does not alter dirty state");
        st.EditText = st.OriginalText;
        vm.SetRedisViewMode(tab1, "JsonPreview");
        check(!st.IsDirtyDraft && !tab1.IsAuxDirty, "switching preview on clean buffer stays clean");
        vm.SetRedisViewMode(tab1, "Hex");
        check(st.EditorReadOnly && st.DisplayValueText.Length > 0, "hex preview shows read-only hex representation");

        var binBytes = new byte[] { 0xFF, 0xFE };
        server.PutEntry(2, Encoding.UTF8.GetBytes("binKey"), new FakeRedisEntry { RawType = "string", Str = binBytes });
        var binEntry = MakeEntry(2, "binKey", RedisKeyKind.String, "string");
        vm.SetRedisViewMode(tab1, "Text");
        vm.RedisDraftConfirm = _ => Task.FromResult(UnsavedDraftChoice.Discard);
        WaitResult(vm.SelectRedisKeyAsync(tab1, binEntry));
        check(st.IsValueBinary && !st.IsMissing, "binary String loads with binary flag and no crash");
        vm.SetRedisViewMode(tab1, "Hex");
        check(st.DisplayValueText == "FFFE" && st.EditorReadOnly && !st.SaveStringEnabled, "binary value HEX preview is exact and read-only");
        vm.SetRedisViewMode(tab1, "Text");
        st.EditText = "new text";
        vm.RedisConfirm = _ => Task.FromResult(false);
        check(!WaitResult(vm.SaveRedisStringAsync(tab1)) && server.GetEntry(2, Encoding.UTF8.GetBytes("binKey"))!.Str!.SequenceEqual(binBytes),
            "saving binary value in text mode asks overwrite confirmation and respects cancel");
        vm.RedisConfirm = _ => Task.FromResult(true);
        check(WaitResult(vm.SaveRedisStringAsync(tab1)) && Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("binKey"))!.Str!) == "new text",
            "confirmed text overwrite of binary value saves UTF-8 bytes");

        // 外部删除与保存防复活（AC-023）
        server.SeedString(2, "ephemeral", "hello");
        var ephEntry = MakeEntry(2, "ephemeral", RedisKeyKind.String, "string");
        WaitResult(vm.SelectRedisKeyAsync(tab1, ephEntry));
        server.Db(2).Remove(FakeRedisServer.KeyId(Encoding.UTF8.GetBytes("ephemeral")));
        Wait(vm.RefreshRedisDetailAsync(tab1));
        check(st.IsMissing && st.StatusMessage.Contains("已不存在"), "external delete detected on refresh marks missing state");
        st.EditText = "should not revive";
        check(!WaitResult(vm.SaveRedisStringAsync(tab1)) && server.GetEntry(2, Encoding.UTF8.GetBytes("ephemeral")) is null,
            "saving after external deletion does not revive deleted key");

        // 未保存草稿切换三选一（AC-020）
        server.SeedString(2, "draftA", "A0"); server.SeedString(2, "draftB", "B0");
        var draftA = MakeEntry(2, "draftA", RedisKeyKind.String, "string");
        var draftB = MakeEntry(2, "draftB", RedisKeyKind.String, "string");
        WaitResult(vm.SelectRedisKeyAsync(tab1, draftA));
        st.EditText = "A-edited";
        vm.RedisDraftConfirm = _ => Task.FromResult(UnsavedDraftChoice.Cancel);
        check(!WaitResult(vm.SelectRedisKeyAsync(tab1, draftB)) && Encoding.UTF8.GetString(st.SelectedKey!.KeyBytes) == "draftA" && st.EditText == "A-edited",
            "cancel on dirty draft preserves selection and edit text");
        vm.RedisDraftConfirm = _ => Task.FromResult(UnsavedDraftChoice.Save);
        check(WaitResult(vm.SelectRedisKeyAsync(tab1, draftB)) && Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("draftA"))!.Str!) == "A-edited",
            "save choice writes draft before switching key");
        st.EditText = "B-unsaved";
        vm.RedisDraftConfirm = _ => Task.FromResult(UnsavedDraftChoice.Discard);
        check(WaitResult(vm.SelectRedisKeyAsync(tab1, draftA)) && Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("draftB"))!.Str!) == "B0",
            "discard choice switches without writing unconfirmed draft to server");

        // Hash 分页、过滤、增改删与外部改类型（AC-009、AC-024、AC-028、AC-033）
        server.SeedHash(2, "h1", 150);
        var hEntry = MakeEntry(2, "h1", RedisKeyKind.Hash, "hash");
        vm.RedisDraftConfirm = _ => Task.FromResult(UnsavedDraftChoice.Discard);
        check(WaitResult(vm.SelectRedisKeyAsync(tab1, hEntry)) && st.HashRows.Count == 100 && st.Meta?.Length == 150 && st.HashHasMore,
            "hash first page reads only 100 rows out of 150");
        Wait(vm.LoadHashPageAsync(tab1, "next"));
        check(st.HashRows.Count == 50, "hash next page loads remaining 50 rows");
        Wait(vm.LoadHashPageAsync(tab1, "prev"));
        check(st.HashRows.Count == 100 && st.HashRows.Any(r => r.Field == "f0"), "hash previous page restores first page");
        st.FieldFilter = "f149";
        check(WaitResult(vm.ApplyHashFilterAsync(tab1)) && st.HashRows.Any(r => r.Field == "f149"), "hash field filter finds matching field");
        st.FieldInput = "extra"; st.ValueInput = "vv";
        check(WaitResult(vm.SaveHashFieldAsync(tab1, true)), "adding new hash field succeeds");
        st.ValueInput = "other";
        check(!WaitResult(vm.SaveHashFieldAsync(tab1, true)) && Encoding.UTF8.GetString(FindHashVal(server, 2, "h1", "extra") ?? Array.Empty<byte>()) == "vv",
            "adding duplicate hash field does not overwrite existing value");
        var targetRow = st.HashRows.FirstOrDefault(r => r.Field == "extra") ?? new RedisHashRow { FieldBytes = Encoding.UTF8.GetBytes("extra"), Field = "extra" };
        st.SelectedHashRow = targetRow; st.FieldInput = "extra"; st.ValueInput = "vv2";
        check(WaitResult(vm.SaveHashFieldAsync(tab1, false)) && Encoding.UTF8.GetString(FindHashVal(server, 2, "h1", "extra") ?? Array.Empty<byte>()) == "vv2",
            "editing existing hash field updates its value");
        st.SelectedHashRow = targetRow; st.FieldInput = "extra";
        vm.RedisConfirm = _ => Task.FromResult(false);
        check(!WaitResult(vm.DeleteHashFieldAsync(tab1)) && FindHashVal(server, 2, "h1", "extra") is not null,
            "canceled delete confirmation leaves hash field untouched");
        vm.RedisConfirm = _ => Task.FromResult(true);
        check(WaitResult(vm.DeleteHashFieldAsync(tab1)) && FindHashVal(server, 2, "h1", "extra") is null,
            "confirmed delete removes hash field");
        // 外部改为 string
        server.SeedString(2, "h1", "now string");
        st.SelectedHashRow = new RedisHashRow { Field = "f0", FieldBytes = Encoding.UTF8.GetBytes("f0") };
        st.FieldInput = "f0"; st.ValueInput = "x";
        check(!WaitResult(vm.SaveHashFieldAsync(tab1, false)) && st.Meta?.Kind == RedisKeyKind.String && vm.Logs.First().ToString().Contains("类型"),
            "writing to externally retyped key warns type change and reloads latest String type");

        // List 重复值场景下按下标增删改（AC-010）
        server.SeedList(2, "l1", "a", "b", "a", "c");
        var lEntry = MakeEntry(2, "l1", RedisKeyKind.List, "list");
        WaitResult(vm.SelectRedisKeyAsync(tab1, lEntry));
        st.SelectedListRow = st.ListRows.First(r => r.Index == 1); st.ValueInput = "B"; st.IndexInput = "1";
        check(WaitResult(vm.SaveListValueAsync(tab1)), "list set at index updates element");
        st.IndexInput = "2"; st.ValueInput = "X";
        check(WaitResult(vm.InsertListValueAsync(tab1, false)), "list insert at index succeeds");
        st.ValueInput = "Z";
        check(WaitResult(vm.InsertListValueAsync(tab1, true)), "list append succeeds");
        var listNow = server.GetEntry(2, Encoding.UTF8.GetBytes("l1"))!.List.Select(Encoding.UTF8.GetString).ToArray();
        check(listNow.SequenceEqual(new[] { "a", "B", "X", "a", "c", "Z" }), "list insert by absolute index places value precisely among duplicates");
        st.SelectedListRow = st.ListRows.First(r => r.Index == 2); st.IndexInput = "2";
        vm.RedisConfirm = _ => Task.FromResult(true);
        check(WaitResult(vm.DeleteListValueAsync(tab1)), "list remove at index succeeds");
        listNow = server.GetEntry(2, Encoding.UTF8.GetBytes("l1"))!.List.Select(Encoding.UTF8.GetString).ToArray();
        check(listNow.SequenceEqual(new[] { "a", "B", "a", "c", "Z" }), "list removal by index removes exact slot and shifts remainder in order");

        // 大列表移位提醒（非末尾插入需二次确认）
        var bigList = new FakeRedisEntry { RawType = "list" };
        for (int i = 0; i < 2001; i++) bigList.List.Add(Encoding.UTF8.GetBytes("v" + i));
        server.PutEntry(2, Encoding.UTF8.GetBytes("bigList"), bigList);
        var bigListEntry = MakeEntry(2, "bigList", RedisKeyKind.List, "list");
        WaitResult(vm.SelectRedisKeyAsync(tab1, bigListEntry));
        st.IndexInput = "0"; st.ValueInput = "new";
        int bigListConfirms = 0;
        vm.RedisConfirm = _ => { bigListConfirms++; return Task.FromResult(false); };
        check(!WaitResult(vm.InsertListValueAsync(tab1, false)) && bigListConfirms == 1 && server.GetEntry(2, Encoding.UTF8.GetBytes("bigList"))!.List.Count == 2001,
            "inserting into large list asks confirmation and cancel leaves list unchanged");
        vm.RedisConfirm = _ => Task.FromResult(true);

        // 二进制 Hash/List/ZSet 编辑保留原始字节
        var binField = new byte[] { 0x66, 0x00 };
        var binHashEntry = new FakeRedisEntry { RawType = "hash" };
        binHashEntry.Hash.Add(new(binField, new byte[] { 0x00, 0xFF }));
        server.PutEntry(2, Encoding.UTF8.GetBytes("binHash"), binHashEntry);
        WaitResult(vm.SelectRedisKeyAsync(tab1, MakeEntry(2, "binHash", RedisKeyKind.Hash, "hash")));
        var binHashRow = st.HashRows.Single();
        check(binHashRow.ValueIsBinary && binHashRow.Value == "\\x00\\xFF", "binary hash value is shown with escaped text");
        st.SelectedHashRow = binHashRow; st.FieldInput = binHashRow.Field; st.ValueInput = binHashRow.Value;
        check(WaitResult(vm.SaveHashFieldAsync(tab1, false))
            && server.GetEntry(2, Encoding.UTF8.GetBytes("binHash"))!.Hash.Single().Value.SequenceEqual(new byte[] { 0x00, 0xFF }),
            "saving unchanged binary hash value preserves raw bytes");
        st.SelectedHashRow = st.HashRows.Single(); st.FieldInput = st.HashRows.Single().Field; st.ValueInput = "\\x00\\xFF\\x01";
        check(WaitResult(vm.SaveHashFieldAsync(tab1, false))
            && server.GetEntry(2, Encoding.UTF8.GetBytes("binHash"))!.Hash.Single().Value.SequenceEqual(new byte[] { 0x00, 0xFF, 0x01 }),
            "editing escaped binary hash value decodes bytes back exactly");

        var binListEntry = new FakeRedisEntry { RawType = "list" };
        binListEntry.List.Add(new byte[] { 0x00, 0x01 });
        server.PutEntry(2, Encoding.UTF8.GetBytes("binList"), binListEntry);
        WaitResult(vm.SelectRedisKeyAsync(tab1, MakeEntry(2, "binList", RedisKeyKind.List, "list")));
        var binListRow = st.ListRows.Single();
        st.SelectedListRow = binListRow; st.IndexInput = "0"; st.ValueInput = binListRow.Value;
        check(binListRow.IsBinary && WaitResult(vm.SaveListValueAsync(tab1))
            && server.GetEntry(2, Encoding.UTF8.GetBytes("binList"))!.List.Single().SequenceEqual(new byte[] { 0x00, 0x01 }),
            "saving unchanged binary list item preserves raw bytes");
        st.SelectedListRow = st.ListRows.Single(); st.IndexInput = "0"; st.ValueInput = "\\x00\\x02";
        check(WaitResult(vm.SaveListValueAsync(tab1))
            && server.GetEntry(2, Encoding.UTF8.GetBytes("binList"))!.List.Single().SequenceEqual(new byte[] { 0x00, 0x02 }),
            "editing escaped binary list item decodes bytes back exactly");

        var binZEntry = new FakeRedisEntry { RawType = "zset" };
        binZEntry.ZSet.Add(new(new byte[] { 0x41, 0x00 }, 1));
        server.PutEntry(2, Encoding.UTF8.GetBytes("binZ"), binZEntry);
        WaitResult(vm.SelectRedisKeyAsync(tab1, MakeEntry(2, "binZ", RedisKeyKind.SortedSet, "zset")));
        var binZRow = st.ZRows.Single();
        st.SelectedZRow = binZRow; st.ZMemberInput = binZRow.Member; st.ZScoreInput = "2";
        check(binZRow.IsBinary && WaitResult(vm.SaveZSetMemberAsync(tab1, false))
            && server.GetEntry(2, Encoding.UTF8.GetBytes("binZ"))!.ZSet.Single().Key.SequenceEqual(new byte[] { 0x41, 0x00 })
            && server.GetEntry(2, Encoding.UTF8.GetBytes("binZ"))!.ZSet.Single().Value == 2,
            "updating score of binary zset member preserves raw member bytes");

        // Set 与 ZSet（AC-011）
        server.SeedSet(2, "s1", "m1", "m2");
        var sEntry = MakeEntry(2, "s1", RedisKeyKind.Set, "set");
        WaitResult(vm.SelectRedisKeyAsync(tab1, sEntry));
        st.MemberInput = "m3";
        check(WaitResult(vm.AddSetMemberAsync(tab1)) && server.GetEntry(2, Encoding.UTF8.GetBytes("s1"))!.Set.Count == 3, "set add member works");
        check(!WaitResult(vm.AddSetMemberAsync(tab1)) && server.GetEntry(2, Encoding.UTF8.GetBytes("s1"))!.Set.Count == 3, "set duplicate member not duplicated");
        st.SelectedSetRow = st.SetRows.First(r => r.Member == "m2");
        check(WaitResult(vm.DeleteSetMemberAsync(tab1)) && server.GetEntry(2, Encoding.UTF8.GetBytes("s1"))!.Set.Count == 2, "set remove selected member works");
        server.SeedSet(2, "s2", "x1");
        var s2Entry = MakeEntry(2, "s2", RedisKeyKind.Set, "set");
        WaitResult(vm.SelectRedisKeyAsync(tab1, s2Entry));
        check(st.SelectedSetRow is null && st.MemberInput == "" && st.SetRows.Any(r => r.Member == "x1"),
            "switching to another Set key clears previous row selection and member input");

        server.SeedZSet(2, "z1", ("m1", 3), ("m2", 1), ("m3", 2));
        var zEntry = MakeEntry(2, "z1", RedisKeyKind.SortedSet, "zset");
        WaitResult(vm.SelectRedisKeyAsync(tab1, zEntry));
        check(st.ZRows.Select(r => r.Score).SequenceEqual(new double[] { 1, 2, 3 }), "zset rows ordered by score ascending");
        st.ZMemberInput = "m1"; st.ZScoreInput = "0.5";
        check(WaitResult(vm.SaveZSetMemberAsync(tab1, false)) && st.ZRows.First().Score == 0.5, "zset score update resorts rows");
        st.ZScoreInput = "abc";
        check(!WaitResult(vm.SaveZSetMemberAsync(tab1, false)), "zset non-numeric score rejected");
        st.SelectedZRow = st.ZRows.First(r => r.Member == "m2"); st.ZMemberInput = "m2";
        check(WaitResult(vm.DeleteZSetMemberAsync(tab1)), "zset member delete works");

        // 新建、重命名、删除 Key（AC-014、AC-015、AC-033）
        check(WaitResult(vm.CreateRedisKeyAsync(profile, 2, RedisKeyKind.String, "newk", "hello", 60))
            && !WaitResult(vm.CreateRedisKeyAsync(profile, 2, RedisKeyKind.String, "newk", "other"))
            && Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("newk"))!.Str!) == "hello",
            "create key atomic rejects duplicate name without overwriting");
        check(WaitResult(vm.CreateRedisKeyAsync(profile, 2, RedisKeyKind.Hash, "newHash", "f1=v1\nf2=v2"))
            && WaitResult(vm.CreateRedisKeyAsync(profile, 2, RedisKeyKind.SortedSet, "newZ", "m1=2.5\nm2=1.0"))
            && !WaitResult(vm.CreateRedisKeyAsync(profile, 2, RedisKeyKind.List, "emptyList", "  \n ")),
            "create hash/zset parses multi-line initial values and rejects empty collection content");

        vm.RedisConfirm = _ => Task.FromResult(true);
        check(!WaitResult(vm.RenameRedisKeyAsync(profile, 2, Encoding.UTF8.GetBytes("newk"), "plain", overwrite: false))
            && server.GetEntry(2, Encoding.UTF8.GetBytes("newk")) is not null && server.GetEntry(2, Encoding.UTF8.GetBytes("plain")) is not null,
            "rename without overwrite rejects existing target and keeps both keys");
        check(WaitResult(vm.RenameRedisKeyAsync(profile, 2, Encoding.UTF8.GetBytes("newk"), "plain", overwrite: true))
            && server.GetEntry(2, Encoding.UTF8.GetBytes("newk")) is null
            && Encoding.UTF8.GetString(server.GetEntry(2, Encoding.UTF8.GetBytes("plain"))!.Str!) == "hello"
            && server.GetEntry(2, Encoding.UTF8.GetBytes("plain"))!.ExpireAt is not null,
            "confirmed overwrite rename moves value and preserves TTL");

        vm.RedisConfirm = _ => Task.FromResult(false);
        check(!WaitResult(vm.DeleteRedisKeyByNameAsync(profile, 2, Encoding.UTF8.GetBytes("plain"))) && server.GetEntry(2, Encoding.UTF8.GetBytes("plain")) is not null,
            "delete key canceled at confirm leaves key on server");
        vm.RedisConfirm = _ => Task.FromResult(true);
        check(WaitResult(vm.DeleteRedisKeyByNameAsync(profile, 2, Encoding.UTF8.GetBytes("plain"))) && server.GetEntry(2, Encoding.UTF8.GetBytes("plain")) is null,
            "confirmed delete removes key");
        check(!WaitResult(vm.DeleteRedisKeyByNameAsync(profile, 2, Encoding.UTF8.GetBytes("plain"))) && vm.Logs.First().Contains("已不存在"),
            "deleting already missing key reports friendly message");

        // 不支持类型 Stream 降级（AC-025）
        server.PutEntry(2, Encoding.UTF8.GetBytes("stream:k"), new FakeRedisEntry { RawType = "stream" });
        var streamEntry = MakeEntry(2, "stream:k", RedisKeyKind.Stream, "stream");
        vm.RedisDraftConfirm = _ => Task.FromResult(UnsavedDraftChoice.Discard);
        check(WaitResult(vm.SelectRedisKeyAsync(tab1, streamEntry)) && st.Meta?.Kind == RedisKeyKind.Stream && st.StatusMessage.Contains("暂不支持"),
            "Stream key degrades to unsupported-type notice without error");

        // 连接释放（断开清理共享会话与状态访问）
        Wait(vm.DisconnectRedisAsync(profile));
        check(factory.ReleasedIds.Contains(profile.Id) && !vm.IsOpen(profile), "DisconnectRedis releases shared session and marks connection closed");
        check(!WaitResult(vm.LoadRedisKeysAsync(tab1, reset: true)) && vm.GetRedisBrowser(tab1).StatusMessage.Contains("已断开"),
            "disconnected Redis browser refuses reloading keys and reports closed connection");
    }

    private static T WaitResult<T>(Task<T> task) { RedisBrowserChecks.Wait(task); return task.Result; }
    private static RedisKeyEntry MakeEntry(int db, string key, RedisKeyKind kind, string raw)
        => new(Encoding.UTF8.GetBytes(key), key, kind, raw);

    private static byte[]? FindHashVal(FakeRedisServer server, int db, string key, string field)
    {
        var e = server.GetEntry(db, Encoding.UTF8.GetBytes(key));
        return e?.Hash.FirstOrDefault(kv => Encoding.UTF8.GetString(kv.Key) == field).Value;
    }
}