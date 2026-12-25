using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.ViewModels;

public sealed partial class MainViewModel
{
    public IRedisSessionFactory RedisSessions => _redisFactory;
    public void SetRedisSessionFactory(IRedisSessionFactory factory) => _redisFactory = factory ?? throw new ArgumentNullException(nameof(factory));
    public Func<string, Task<bool>>? RedisConfirm { get; set; }
    public Func<string, Task<UnsavedDraftChoice>>? RedisDraftConfirm { get; set; }

    private readonly Dictionary<QueryTab, RedisBrowserState> _redisBrowsers = new();
    private readonly Dictionary<QueryTab, IRedisConsoleSession> _redisConsoles = new();

    private const int PageSize = 100;
    private const long LargeListShiftWarnThreshold = 2000;

    private static string KeyBytesText(byte[] b) => RedisValueCodec.DecodeText(b).Text;
    private static string ShortTypeLabel(string raw) => raw.ToLowerInvariant() switch
    {
        "string" => "str", "hash" => "hash", "list" => "list", "set" => "set", "zset" => "zset", "stream" => "stream", _ => raw
    };

    public async Task<bool> ConnectRedisAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, profile.Timeout)));
            var session = _redisFactory.GetSharedSession(profile);
            await session.TestAsync(linked.Token);
            Connected(profile, true);
            Log("连接成功 · " + profile.Name);
            return true;
        }
        catch (OperationCanceledException)
        {
            Log("连接测试超时或已取消 · " + profile.Name, "Warn");
            return false;
        }
        catch (Exception ex)
        {
            Log("连接失败：" + ex.Message, "Error");
            return false;
        }
    }

    public async Task ExpandRedisAsync(ObjectNode node)
    {
        if (node.IsDatabase || node.Database is not null && node.Kind == ObjectNodeKind.Database)
        {
            node.Loaded = true;
            return;
        }
        if (_disconnected.Contains(node.Profile.Id))
        {
            Log("该连接已断开，请先点击连接。", "Warn");
            return;
        }
        try
        {
            var session = _redisFactory.GetSharedSession(node.Profile);
            int count = await session.GetDatabaseCountAsync(CancellationToken.None);
            if (count < 1) count = 16;
            node.Children.Clear();
            for (int i = 0; i < count; i++)
            {
                node.Children.Add(new ObjectNode
                {
                    Label = $"db{i}",
                    Profile = node.Profile,
                    Database = i.ToString(CultureInfo.InvariantCulture),
                    Kind = ObjectNodeKind.Database,
                    Loaded = true,
                    IsOpen = true
                });
            }
            node.Loaded = true;
            node.IsExpanded = true;
            Connected(node.Profile);
            Log($"已加载 {count} 个逻辑库 · {node.Label}");
        }
        catch (Exception ex)
        {
            Log("加载逻辑库失败：" + ex.Message, "Error");
        }
    }

    private async Task<bool> EnsureRedisReadyAsync(ConnectionProfile profile)
    {
        if (_disconnected.Contains(profile.Id)) { Log("该连接已断开，请先点击连接。", "Warn"); return false; }
        if (!_connected.Contains(profile.Id)) return await ConnectRedisAsync(profile);
        return true;
    }

    public async Task<QueryTab?> OpenRedisBrowserAsync(ConnectionProfile profile, int dbIndex)
    {
        if (dbIndex < 0) throw new ArgumentOutOfRangeException(nameof(dbIndex));
        if (!await EnsureRedisReadyAsync(profile)) return null;
        var existing = Tabs.FirstOrDefault(t => t.IsRedisBrowserTab && t.Connection?.Id == profile.Id && t.RedisDbIndex == dbIndex);
        if (existing is not null)
        {
            Tab = existing;
            Connection = Connections.FirstOrDefault(c => c.Id == profile.Id) ?? profile;
            Log($"已切换到 Key 浏览 · db{dbIndex}");
            return existing;
        }
        var tab = new QueryTab
        {
            Title = $"Key 浏览 · db{dbIndex}",
            Connection = CloneForDatabase(profile, dbIndex.ToString(CultureInfo.InvariantCulture)),
            IsRedisBrowserTab = true,
            RedisDbIndex = dbIndex
        };
        Tabs.Add(tab);
        Tab = tab;
        Connection = Connections.FirstOrDefault(c => c.Id == profile.Id) ?? profile;
        Log($"已打开 Key 浏览 · db{dbIndex}");
        await LoadRedisKeysAsync(tab, reset: true);
        return tab;
    }

    public RedisBrowserState GetRedisBrowser(QueryTab tab)
    {
        if (_redisBrowsers.TryGetValue(tab, out var state)) return state;
        state = new RedisBrowserState();
        state.DirtyChanged = () => tab.IsAuxDirty = state.IsDirtyDraft;
        _redisBrowsers[tab] = state;
        return state;
    }

    private bool EnsureRedisBrowserReady(QueryTab tab, RedisBrowserState state)
    {
        if (tab.Connection is not { } profile || _disconnected.Contains(profile.Id))
        {
            state.StatusMessage = "该连接已断开，请先点击连接。";
            Log(state.StatusMessage, "Warn");
            state.Notify();
            return false;
        }
        return true;
    }

    private bool EnsureRedisProfileReady(ConnectionProfile profile)
    {
        if (_disconnected.Contains(profile.Id))
        {
            Log("该连接已断开，请先点击连接。", "Warn");
            return false;
        }
        return true;
    }

    public async Task<int> ReadRedisDatabaseCountAsync(ConnectionProfile profile, CancellationToken ct)
    {
        if (_disconnected.Contains(profile.Id)) return 0;
        var session = _redisFactory.GetSharedSession(profile);
        int count = await session.GetDatabaseCountAsync(ct);
        return count > 0 ? count : 16;
    }

    private static void SyncRedisTabDatabase(QueryTab tab, int db)
    {
        tab.RedisDbIndex = db;
        if (tab.Connection is not { } profile) return;
        var target = db.ToString(CultureInfo.InvariantCulture);
        if (profile.Database == target) return;
        tab.Connection = CloneForDatabase(profile, target);
    }

    private static void ResetRedisBrowserForDatabase(RedisBrowserState state)
    {
        state.Version++;
        state.SelectedKey = null;
        state.Meta = null;
        state.IsMissing = false;
        state.LoadingDetail = false;
        state.LoadingKeys = false;
        state.LoadCts?.Cancel();
        state.LoadCts = null;
        state.LoadedKeys.Clear();
        state.KeyItems.Clear();
        state.ScanCursor = "0";
        state.HasMore = false;
        state.ExpandedGroup = null;
        // 清空上一个逻辑库的详情缓存，避免空库仍显示旧 TTL 或旧集合数据
        ResetRedisDetailSelection(state);
        state.HashRows.Clear();
        state.ListRows.Clear();
        state.SetRows.Clear();
        state.ZRows.Clear();
        state.RawValueBytes = Array.Empty<byte>();
        state.IsValueBinary = false;
        state.TtlText = "—";
        state.TtlInput = "";
        state.OriginalTtlInput = "";
        state.SuppressDirtySync = true;
        state.EditText = "";
        state.OriginalText = "";
        state.DisplayValueText = "";
        state.PreviewMessage = "";
        state.SuppressDirtySync = false;
        state.StatusMessage = "";
        state.KeyCountText = "尚未加载";
        state.Notify();
    }

    public async Task<bool> SelectRedisDatabaseAsync(int database)
    {
        if (database < 0) return false;
        if (Tab is not { } tab || tab.Connection is not { } current) return false;
        var profile = Connections.FirstOrDefault(c => c.Id == current.Id) ?? current;
        if (_disconnected.Contains(profile.Id)) { Log("该连接已断开，请先点击连接。", "Warn"); return false; }
        if (tab.IsRedisBrowserTab)
        {
            if (tab.RedisDbIndex == database) return true;
            SyncRedisTabDatabase(tab, database);
            tab.Title = $"Key 浏览 · db{database}";
            tab.IsAuxDirty = false;
            ResetRedisBrowserForDatabase(GetRedisBrowser(tab));
            Log($"已切换逻辑库 · db{database}");
            return await LoadRedisKeysAsync(tab, reset: true);
        }
        if (tab.IsRedisConsoleTab)
        {
            if (tab.RedisDbIndex == database) return true;
            var state = GetRedisConsole(tab);
            if (state.Running) { Log("当前有命令正在执行，请稍后再切换逻辑库。", "Warn"); return false; }
            int previous = tab.RedisDbIndex;
            SyncRedisTabDatabase(tab, database);
            try
            {
                var session = GetOrCreateRedisConsoleSession(tab);
                if (session.CurrentDatabase != database)
                {
                    var reply = await session.ExecuteAsync(new[] { Encoding.ASCII.GetBytes("SELECT"), Encoding.ASCII.GetBytes(database.ToString(CultureInfo.InvariantCulture)) }, CancellationToken.None);
                    if (reply.Kind == RedisReplyKind.Error)
                    {
                        SyncRedisTabDatabase(tab, previous);
                        state.CurrentDb = previous;
                        Log($"切换逻辑库失败：{reply.Text}", "Warn");
                        state.Notify();
                        return false;
                    }
                }
                state.CurrentDb = session.CurrentDatabase;
            }
            catch (Exception ex)
            {
                SyncRedisTabDatabase(tab, previous);
                state.CurrentDb = previous;
                Log("切换逻辑库失败：" + ex.Message, "Warn");
                state.Notify();
                return false;
            }
            state.Notify();
            Log($"已切换逻辑库 · db{database}");
            return true;
        }
        return false;
    }

    public void ReleaseRedisBrowser(QueryTab tab)
    {
        if (_redisBrowsers.Remove(tab, out var state))
        {
            var cts = state.LoadCts;
            state.LoadCts = null;
            cts?.Cancel();
            if (!state.LoadingKeys) cts?.Dispose();
        }
        RemoveRedisConsoleState(tab);
        if (_redisConsoles.Remove(tab, out var consoleSession))
            _ = consoleSession.DisposeAsync();
    }

    public async Task ReleaseAllRedisSessionsAsync()
    {
        foreach (var tab in _redisConsoles.Keys.ToList()) ReleaseRedisBrowser(tab);
        foreach (var tab in _redisBrowsers.Keys.ToList()) ReleaseRedisBrowser(tab);
        await _redisFactory.CloseAllAsync();
    }

    public async Task<bool> LoadRedisKeysAsync(QueryTab tab, bool reset)
    {
        if (tab.Connection is not { } profile) return false;
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.LoadingKeys && !reset) return false;
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var previous = state.LoadCts;
        state.LoadCts = cts;
        previous?.Cancel();
        if (reset)
        {
            state.ScanCursor = "0";
            state.LoadedKeys.Clear();
        }
        state.LoadingKeys = true;
        state.Notify();
        bool ok = false;
        bool IsCurrent() => ReferenceEquals(state.LoadCts, cts);
        try
        {
            var session = _redisFactory.GetSharedSession(profile);
            var page = await session.ScanKeysAsync(tab.RedisDbIndex, state.Pattern, state.ScanCursor, PageSize, state.TypeFilter, cts.Token);
            if (!IsCurrent()) return false;
            var seen = new HashSet<string>(state.LoadedKeys.Select(k => Convert.ToBase64String(k.KeyBytes)), StringComparer.Ordinal);
            foreach (var item in page.Items)
            {
                if (seen.Add(Convert.ToBase64String(item.KeyBytes))) state.LoadedKeys.Add(item);
            }
            state.ScanCursor = string.IsNullOrWhiteSpace(page.NextCursor) ? "0" : page.NextCursor;
            state.HasMore = page.HasMore && state.ScanCursor != "0";
            state.KeyCountText = state.HasMore ? $"已加载 {state.LoadedKeys.Count} 个 · 可继续加载" : $"已加载全部 {state.LoadedKeys.Count} 个";
            state.StatusMessage = "";
            RebuildRedisKeyItems(tab);
            ok = true;
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent()) state.StatusMessage = "已取消 Key 加载";
        }
        catch (Exception ex)
        {
            if (IsCurrent())
            {
                state.StatusMessage = "加载 Key 失败：" + ex.Message;
                Log(state.StatusMessage, "Error");
            }
        }
        finally
        {
            if (IsCurrent())
            {
                state.LoadingKeys = false;
                state.LoadCts = null;
                state.Notify();
            }
            cts.Dispose();
        }

        if (ok && reset && state.SelectedKey is null && state.LoadedKeys.Count > 0)
            await SelectRedisKeyAsync(tab, state.LoadedKeys[0]);
        return ok;
    }

    public void RebuildRedisKeyItems(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        state.KeyItems.Clear();
        if (!state.GroupByDelimiter)
        {
            foreach (var key in state.LoadedKeys)
                state.KeyItems.Add(LeafItem(key, ""));
            state.Notify();
            return;
        }

        var withGroup = new List<(string Prefix, RedisKeyEntry Key, string Text)>();
        var plain = new List<(RedisKeyEntry Key, string Text)>();
        foreach (var key in state.LoadedKeys)
        {
            string text = KeyBytesText(key.KeyBytes);
            int sep = text.IndexOf(':');
            if (sep > 0) withGroup.Add((text[..sep], key, text));
            else plain.Add((key, text));
        }
        foreach (var (key, _) in plain) state.KeyItems.Add(LeafItem(key, ""));

        foreach (var group in withGroup.GroupBy(g => g.Prefix).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            bool expanded = state.ExpandedGroup == group.Key;
            state.KeyItems.Add(new RedisKeyListItem
            {
                IsGroup = true,
                GroupName = group.Key,
                GroupCount = group.Count(),
                IsExpanded = expanded,
                Label = $"{group.Key}  ({group.Count()})",
                TypeLabel = expanded ? "▼" : "▶"
            });
            if (expanded)
                foreach (var item in group)
                    state.KeyItems.Add(LeafItem(item.Key, "    ", item.Text));
        }
        state.Notify();

        static RedisKeyListItem LeafItem(RedisKeyEntry key, string indent, string? label = null) => new()
        {
            IsGroup = false,
            Label = label ?? KeyBytesText(key.KeyBytes),
            TypeLabel = ShortTypeLabel(key.RawTypeName),
            Indent = indent,
            Entry = key
        };
    }

    public void ToggleRedisGroup(QueryTab tab, string groupName)
    {
        var state = GetRedisBrowser(tab);
        state.ExpandedGroup = state.ExpandedGroup == groupName ? null : groupName;
        RebuildRedisKeyItems(tab);
    }

    public async Task<bool> SelectRedisKeyAsync(QueryTab tab, RedisKeyEntry entry)
    {
        if (entry is null) return false;
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.IsDirtyDraft)
        {
            var choice = RedisDraftConfirm is not null ? await RedisDraftConfirm(KeyBytesText(entry.KeyBytes)) : UnsavedDraftChoice.Cancel;
            if (choice == UnsavedDraftChoice.Cancel) return false;
            if (choice == UnsavedDraftChoice.Discard) { state.EditText = state.OriginalText; tab.IsAuxDirty = false; }
            else if (!await SaveRedisStringAsync(tab)) return false;
        }

        if (state.SelectedKey is { } current && !state.IsMissing && state.Meta is not null
            && current.KeyBytes.AsSpan().SequenceEqual(entry.KeyBytes)) return true;

        state.SelectedKey = entry;
        state.IsMissing = false;
        state.StatusMessage = "";
        state.Version++;
        long version = state.Version;
        state.LoadingDetail = true;
        state.Notify();
        bool ok = await LoadDetailCoreAsync(tab, entry.KeyBytes, version, resetPages: true);
        state.LoadingDetail = false;
        state.Notify();
        return ok;
    }

    public async Task<bool> RefreshRedisDetailAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is not { } key) return false;
        state.Version++;
        return await LoadDetailCoreAsync(tab, key.KeyBytes, state.Version, resetPages: true);
    }

    private async Task<bool> LoadDetailCoreAsync(QueryTab tab, byte[] keyBytes, long version, bool resetPages)
    {
        var state = GetRedisBrowser(tab);
        if (tab.Connection is not { } profile) return false;
        var session = _redisFactory.GetSharedSession(profile);
        int db = tab.RedisDbIndex;
        var meta = await session.GetKeyMetaAsync(db, keyBytes, CancellationToken.None);
        if (version != state.Version) return false;
        if (meta is null)
        {
            ApplyMissingState(tab, state);
            state.Notify();
            return false;
        }

        state.Meta = meta;
        state.IsMissing = false;
        if (resetPages) ResetRedisDetailSelection(state);
        UpdateTtlState(state, meta);
        switch (meta.Kind)
        {
            case RedisKeyKind.String:
            {
                var raw = await session.GetStringAsync(db, keyBytes, CancellationToken.None) ?? Array.Empty<byte>();
                if (version != state.Version) return false;
                state.RawValueBytes = raw;
                var (text, binary) = RedisValueCodec.DecodeText(raw);
                state.IsValueBinary = binary;
                state.SuppressDirtySync = true;
                state.EditText = text;
                state.SuppressDirtySync = false;
                state.OriginalText = text;
                state.ViewMode = "Text";
                state.DisplayValueText = text;
                state.PreviewMessage = "";
                tab.IsAuxDirty = false;
                state.StatusMessage = binary ? "包含二进制字节，文本显示已转义；建议切换 HEX 查看" : "";
                break;
            }
            case RedisKeyKind.Hash:
                if (resetPages) { state.HashCursor = "0"; state.HashHistory.Clear(); }
                await LoadHashPageCoreAsync(session, state, db, keyBytes);
                state.StatusMessage = "";
                break;
            case RedisKeyKind.List:
                if (resetPages) state.ListOffset = 0;
                await LoadListPageCoreAsync(session, state, db, keyBytes);
                state.StatusMessage = "";
                break;
            case RedisKeyKind.Set:
                if (resetPages) state.SetCursor = "0";
                await LoadSetPageCoreAsync(session, state, db, keyBytes, append: false);
                state.StatusMessage = "";
                break;
            case RedisKeyKind.SortedSet:
                if (resetPages) state.ZOffset = 0;
                await LoadZSetPageCoreAsync(session, state, db, keyBytes);
                state.StatusMessage = "";
                break;
            default:
                state.StatusMessage = $"类型 {meta.RawTypeName} 暂不支持可视化编辑，可在命令行中查看";
                break;
        }
        state.Notify();
        return true;
    }

    private static void ResetRedisDetailSelection(RedisBrowserState state)
    {
        state.SelectedHashRow = null;
        state.FieldFilter = "";
        state.HashHistory.Clear();
        state.SelectedListRow = null;
        state.SelectedSetRow = null;
        state.SelectedZRow = null;
        state.FieldInput = "";
        state.ValueInput = "";
        state.IndexInput = "";
        state.MemberInput = "";
        state.ZMemberInput = "";
        state.ZScoreInput = "";
    }

    private static void UpdateTtlState(RedisBrowserState state, RedisKeyMeta meta)
    {
        state.TtlText = meta.TtlSeconds == -1 ? "永久" : meta.TtlSeconds <= 0 ? "已过期" : $"{meta.TtlSeconds} 秒";
        state.TtlInput = meta.TtlSeconds > 0 ? meta.TtlSeconds.ToString(CultureInfo.InvariantCulture) : "";
        state.OriginalTtlInput = state.TtlInput;
    }

    private static void ApplyMissingState(QueryTab tab, RedisBrowserState state)
    {
        state.Meta = null;
        state.IsMissing = true;
        state.SuppressDirtySync = true;
        state.EditText = "";
        state.SuppressDirtySync = false;
        state.OriginalText = "";
        state.RawValueBytes = Array.Empty<byte>();
        state.TtlText = "—";
        state.TtlInput = "";
        state.OriginalTtlInput = "";
        tab.IsAuxDirty = false;
        state.StatusMessage = "该 Key 已不存在或已过期";
    }

    public void SetRedisViewMode(QueryTab tab, string mode)
    {
        var state = GetRedisBrowser(tab);
        state.ViewMode = mode switch { "Hex" => "Hex", "JsonPreview" => "JsonPreview", _ => "Text" };
        switch (state.ViewMode)
        {
            case "Hex":
                state.DisplayValueText = RedisValueCodec.ToHex(state.RawValueBytes);
                state.PreviewMessage = "";
                break;
            case "JsonPreview":
                if (RedisValueCodec.TryFormatJson(state.EditText, out var formatted, out var error))
                {
                    state.DisplayValueText = formatted;
                    state.PreviewMessage = "";
                }
                else
                {
                    state.DisplayValueText = state.EditText;
                    state.PreviewMessage = error ?? "当前值不是有效的 JSON";
                }
                break;
            default:
                state.DisplayValueText = state.EditText;
                state.PreviewMessage = "";
                break;
        }
        state.Notify();
    }

    public async Task<bool> SaveRedisStringAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.IsMissing || state.Meta?.Kind != RedisKeyKind.String || state.SelectedKey is null || tab.Connection is null)
        {
            state.StatusMessage = "该 Key 已不存在或当前类型不可写";
            state.Notify();
            return false;
        }
        string ttlText = state.TtlInput.Trim();
        bool ttlChanged = ttlText != state.OriginalTtlInput.Trim();
        int seconds = 0;
        var mode = RedisExpiryMode.KeepExisting;
        if (ttlChanged)
        {
            if (!int.TryParse(ttlText, out seconds) || seconds < 1)
            {
                state.StatusMessage = "请输入大于等于 1 的整数秒数。";
                Log(state.StatusMessage, "Warn");
                state.Notify();
                return false;
            }
            mode = RedisExpiryMode.ExpireAfter;
        }
        if (state.IsValueBinary)
        {
            bool proceed = RedisConfirm is not null && await RedisConfirm("当前值包含二进制字节，按文本保存将以 UTF-8 编码覆盖原字节，是否继续？");
            if (!proceed) return false;
        }
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.SetStringAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, Encoding.UTF8.GetBytes(state.EditText), mode, seconds, onlyIfExists: true, CancellationToken.None);
        bool saved = await HandleWriteResultAsync(tab, res, ttlChanged ? "已保存 String 值并更新有效期" : "已保存 String 值（保留原有效期）");
        if (saved)
        {
            state.OriginalText = state.EditText;
            state.RawValueBytes = Encoding.UTF8.GetBytes(state.EditText);
            state.IsValueBinary = false;
            state.ViewMode = "Text";
            tab.IsAuxDirty = false;
            state.Notify();
        }
        return saved;
    }

    public async Task<bool> ApplyRedisTtlAsync(QueryTab tab, bool persist)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        int seconds = 0;
        if (!persist && (!int.TryParse(state.TtlInput.Trim(), out seconds) || seconds < 1))
        {
            state.StatusMessage = "请输入大于等于 1 的整数秒数。";
            Log(state.StatusMessage, "Warn");
            state.Notify();
            return false;
        }
        var session = _redisFactory.GetSharedSession(tab.Connection);
        bool ok = await session.SetExpiryAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, persist ? RedisExpiryMode.Persist : RedisExpiryMode.ExpireAfter, seconds, CancellationToken.None);
        if (!ok)
        {
            ApplyMissingState(tab, state);
            Log(state.StatusMessage, "Warn");
            state.Notify();
            return false;
        }
        var meta = await session.GetKeyMetaAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, CancellationToken.None);
        if (meta is not null) { state.Meta = meta; UpdateTtlState(state, meta); }
        state.StatusMessage = persist ? "已设为永久有效" : $"已设置有效期 {seconds} 秒";
        Log(state.StatusMessage);
        state.Notify();
        return true;
    }

    private async Task<bool> HandleWriteResultAsync(QueryTab tab, RedisWriteResult res, string successMessage, Func<Task>? onSuccess = null)
    {
        var state = GetRedisBrowser(tab);
        switch (res.Status)
        {
            case RedisKeyWriteStatus.Success:
                if (res.CurrentMeta is { } meta) { state.Meta = meta; UpdateTtlState(state, meta); }
                state.IsMissing = false;
                tab.IsAuxDirty = false;
                state.StatusMessage = "";
                Log(successMessage);
                if (onSuccess is not null) await onSuccess();
                state.Notify();
                return true;
            case RedisKeyWriteStatus.KeyMissing:
                ApplyMissingState(tab, state);
                Log(res.Message ?? "该 Key 已不存在", "Warn");
                state.Notify();
                return false;
            case RedisKeyWriteStatus.WrongType:
                tab.IsAuxDirty = false;
                Log("键类型已变更，正在按最新类型重新加载", "Warn");
                if (state.SelectedKey is not null)
                    await LoadDetailCoreAsync(tab, state.SelectedKey.KeyBytes, ++state.Version, resetPages: true);
                state.Notify();
                return false;
            default:
                state.StatusMessage = res.Message ?? "操作未执行";
                Log(state.StatusMessage, "Warn");
                state.Notify();
                return false;
        }
    }

    // ---------- Hash ----------
    private static string HashPattern(string filter)
    {
        string t = (filter ?? "").Trim();
        if (t.Length == 0) return "*";
        return t.IndexOfAny(new[] { '*', '?' }) >= 0 ? t : $"*{t}*";
    }

    private static async Task LoadHashPageCoreAsync(IRedisSession session, RedisBrowserState state, int db, byte[] keyBytes)
    {
        var page = await session.ScanHashAsync(db, keyBytes, state.HashCursor, PageSize, HashPattern(state.FieldFilter), CancellationToken.None);
        state.HashRows.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kv in page.Entries)
        {
            if (!seen.Add(Convert.ToBase64String(kv.Key))) continue;
            var (fieldText, fieldBinary) = RedisValueCodec.DecodeText(kv.Key);
            var (valueText, valueBinary) = RedisValueCodec.DecodeText(kv.Value);
            state.HashRows.Add(new RedisHashRow { FieldBytes = kv.Key, Field = fieldText, FieldIsBinary = fieldBinary, RawValueBytes = kv.Value, Value = valueText, ValueIsBinary = valueBinary });
        }
        state.HashNextCursor = string.IsNullOrWhiteSpace(page.NextCursor) ? "0" : page.NextCursor;
        state.HashHasMore = page.HasMore && state.HashNextCursor != "0";
    }

    private async Task<bool> ReloadHashCurrentAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        var session = _redisFactory.GetSharedSession(tab.Connection!);
        await LoadHashPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey!.KeyBytes);
        if (state.HashRows.Count == 0 && state.HashCursor != "0")
        {
            state.HashCursor = state.HashHistory.Count > 0 ? state.HashHistory.Pop() : "0";
            await LoadHashPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey.KeyBytes);
        }
        return true;
    }

    public async Task<bool> ApplyHashFilterAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        state.HashCursor = "0";
        state.HashHistory.Clear();
        await ReloadHashCurrentAsync(tab);
        state.Notify();
        return true;
    }

    public async Task<bool> LoadHashPageAsync(QueryTab tab, string direction)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (direction == "next")
        {
            if (!state.HashHasMore) return false;
            state.HashHistory.Push(state.HashCursor);
            state.HashCursor = state.HashNextCursor;
        }
        else
        {
            if (state.HashHistory.Count == 0) return false;
            state.HashCursor = state.HashHistory.Pop();
        }
        await ReloadHashCurrentAsync(tab);
        state.Notify();
        return true;
    }

    public async Task<bool> SaveHashFieldAsync(QueryTab tab, bool isNew)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        var selectedRow = state.SelectedHashRow;
        var fieldText = state.FieldInput ?? "";
        var fieldBytes = selectedRow is not null && fieldText == selectedRow.Field
            ? selectedRow.FieldBytes
            : RedisValueCodec.EncodeText(fieldText, selectedRow?.FieldIsBinary == true);
        var valueText = state.ValueInput ?? "";
        var valueBytes = selectedRow is not null && valueText == selectedRow.Value && selectedRow.RawValueBytes.Length > 0
            ? selectedRow.RawValueBytes
            : RedisValueCodec.EncodeText(valueText, selectedRow?.ValueIsBinary == true);
        if (fieldBytes.Length == 0)
        {
            state.StatusMessage = "字段名不能为空。";
            Log(state.StatusMessage, "Warn");
            state.Notify();
            return false;
        }
        try
        {
            var session = _redisFactory.GetSharedSession(tab.Connection);
            var res = await session.PutHashFieldAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, fieldBytes, valueBytes, isNew, CancellationToken.None);
            if (res.Status == RedisKeyWriteStatus.KeyAlreadyExists)
            {
                state.StatusMessage = "字段已存在，未覆盖原值";
                Log(state.StatusMessage, "Warn");
                state.Notify();
                return false;
            }
            bool ok = await HandleWriteResultAsync(tab, res, isNew ? "已新增 Hash 字段" : "已保存 Hash 字段");
            if (ok && state.Meta?.Kind == RedisKeyKind.Hash) await ReloadHashCurrentAsync(tab);
            state.Notify();
            return ok;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await HandleConcurrentTypeOrMissingAsync(tab, ex.Message);
        }
    }

    private async Task<bool> HandleConcurrentTypeOrMissingAsync(QueryTab tab, string error)
    {
        var state = GetRedisBrowser(tab);
        if (state.SelectedKey is null) return false;
        bool missing = error.Contains("已不存在", StringComparison.Ordinal) || error.Contains("doesn't exist", StringComparison.OrdinalIgnoreCase);
        if (!missing)
        {
            Log("键类型已变更，正在按最新类型重新加载", "Warn");
            await LoadDetailCoreAsync(tab, state.SelectedKey.KeyBytes, ++state.Version, resetPages: true);
        }
        else
        {
            ApplyMissingState(tab, state);
            Log(state.StatusMessage, "Warn");
        }
        state.Notify();
        return false;
    }

    public async Task<bool> DeleteHashFieldAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        byte[] fieldBytes;
        string fieldLabel;
        if (!string.IsNullOrEmpty(state.FieldInput))
        {
            fieldLabel = state.FieldInput;
            fieldBytes = state.SelectedHashRow is { } row && row.Field == fieldLabel
                ? row.FieldBytes
                : RedisValueCodec.EncodeText(fieldLabel, state.SelectedHashRow?.FieldIsBinary == true);
        }
        else if (state.SelectedHashRow is { } selectedRow)
        {
            fieldLabel = selectedRow.Field;
            fieldBytes = selectedRow.FieldBytes;
        }
        else
        {
            state.StatusMessage = "请先选择要删除的字段。";
            state.Notify();
            return false;
        }
        if (RedisConfirm is null || !await RedisConfirm($"删除字段“{fieldLabel}”后立即生效且不可撤销，是否继续？")) return false;
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.DeleteHashFieldAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, fieldBytes, CancellationToken.None);
        bool ok = await HandleWriteResultAsync(tab, res, "已删除 Hash 字段");
        if (ok && state.Meta?.Kind == RedisKeyKind.Hash) await ReloadHashCurrentAsync(tab);
        state.Notify();
        return ok;
    }

    // ---------- List ----------
    private static async Task LoadListPageCoreAsync(IRedisSession session, RedisBrowserState state, int db, byte[] keyBytes)
    {
        var page = await session.GetListPageAsync(db, keyBytes, state.ListOffset, PageSize, CancellationToken.None);
        state.ListRows.Clear();
        for (int i = 0; i < page.Items.Count; i++)
        {
            var (text, binary) = RedisValueCodec.DecodeText(page.Items[i]);
            state.ListRows.Add(new RedisListRow { Index = page.Offset + i, RawValueBytes = page.Items[i], Value = text, IsBinary = binary });
        }
        state.ListOffset = page.Offset;
        state.ListTotal = page.TotalLength;
        state.ListHasNext = page.HasNextPage;
    }

    private async Task ReloadListCurrentAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        var session = _redisFactory.GetSharedSession(tab.Connection!);
        await LoadListPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey!.KeyBytes);
        if (state.ListRows.Count == 0 && state.ListOffset > 0)
        {
            state.ListOffset = Math.Max(0, state.ListOffset - PageSize);
            await LoadListPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey.KeyBytes);
        }
    }

    public async Task<bool> LoadListPageAsync(QueryTab tab, bool next)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (next && !state.ListHasNext) return false;
        state.ListOffset = next ? state.ListOffset + PageSize : Math.Max(0, state.ListOffset - PageSize);
        await ReloadListCurrentAsync(tab);
        state.Notify();
        return true;
    }

    public async Task<bool> SaveListValueAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        long index = state.SelectedListRow?.Index ?? 0;
        if (!string.IsNullOrWhiteSpace(state.IndexInput) && !long.TryParse(state.IndexInput, out index))
        {
            state.StatusMessage = "请输入有效的整数下标。"; state.Notify(); return false;
        }
        var row = state.ListRows.FirstOrDefault(r => r.Index == index);
        var valueText = state.ValueInput ?? "";
        var valueBytes = row is not null && valueText == row.Value && row.RawValueBytes.Length > 0
            ? row.RawValueBytes
            : RedisValueCodec.EncodeText(valueText, row?.IsBinary == true);
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.SetListAtAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, index, valueBytes, CancellationToken.None);
        bool ok = await HandleWriteResultAsync(tab, res, "已保存列表元素");
        if (ok) await ReloadListCurrentAsync(tab);
        state.Notify();
        return ok;
    }

    public async Task<bool> InsertListValueAsync(QueryTab tab, bool append)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        long index = state.ListTotal;
        if (!append)
        {
            if (!long.TryParse(state.IndexInput, out index) || index < 0)
            {
                state.StatusMessage = "请输入大于等于 0 的插入下标。"; state.Notify(); return false;
            }
            if (state.ListTotal > LargeListShiftWarnThreshold)
            {
                string warning = $"当前列表共有 {state.ListTotal} 个元素，在非末尾下标 {index} 插入需要移动约 {state.ListTotal - index} 个元素，数据量大时会短时阻塞 Redis。确定继续吗？";
                if (RedisConfirm is null || !await RedisConfirm(warning))
                {
                    state.StatusMessage = "已取消在大型列表中插入元素"; state.Notify(); return false;
                }
            }
        }
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.InsertListAtAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, index, Encoding.UTF8.GetBytes(state.ValueInput ?? ""), append, CancellationToken.None);
        bool ok = await HandleWriteResultAsync(tab, res, append ? "已追加到列表尾部" : "已在指定位置插入元素");
        if (ok) await ReloadListCurrentAsync(tab);
        state.Notify();
        return ok;
    }

    public async Task<bool> DeleteListValueAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        long index = state.SelectedListRow?.Index ?? -1;
        if (!string.IsNullOrWhiteSpace(state.IndexInput) && long.TryParse(state.IndexInput, out var typed)) index = typed;
        if (index < 0) { state.StatusMessage = "请先选择要删除的元素下标。"; state.Notify(); return false; }
        string largeHint = state.ListTotal > LargeListShiftWarnThreshold
            ? $"（列表共 {state.ListTotal} 个元素，删除后需前移约 {Math.Max(0, state.ListTotal - index - 1)} 个元素，数据量大时会短时阻塞 Redis）"
            : "";
        if (RedisConfirm is null || !await RedisConfirm($"删除列表下标 {index} 的元素，后续元素下标前移且不可撤销{largeHint}，是否继续？")) return false;
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.RemoveListAtAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, index, CancellationToken.None);
        bool ok = await HandleWriteResultAsync(tab, res, "已删除列表元素");
        if (ok) await ReloadListCurrentAsync(tab);
        state.Notify();
        return ok;
    }

    // ---------- Set ----------
    private static async Task LoadSetPageCoreAsync(IRedisSession session, RedisBrowserState state, int db, byte[] keyBytes, bool append)
    {
        string cursor = append ? state.SetNextCursor : "0";
        var page = await session.ScanSetAsync(db, keyBytes, cursor, PageSize, CancellationToken.None);
        var existing = append ? new HashSet<string>(state.SetRows.Select(r => Convert.ToBase64String(r.MemberBytes))) : new HashSet<string>();
        if (!append) state.SetRows.Clear();
        foreach (var m in page.Members)
        {
            if (!existing.Add(Convert.ToBase64String(m))) continue;
            var (text, binary) = RedisValueCodec.DecodeText(m);
            state.SetRows.Add(new RedisSetRow { MemberBytes = m, Member = text, IsBinary = binary });
        }
        state.SetNextCursor = string.IsNullOrWhiteSpace(page.NextCursor) ? "0" : page.NextCursor;
        state.SetHasMore = page.HasMore && state.SetNextCursor != "0";
    }

    public async Task<bool> LoadMoreSetAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (!state.SetHasMore || state.SelectedKey is null || tab.Connection is null) return false;
        var session = _redisFactory.GetSharedSession(tab.Connection);
        await LoadSetPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey.KeyBytes, append: true);
        state.Notify();
        return true;
    }

    public async Task<bool> AddSetMemberAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        var member = Encoding.UTF8.GetBytes(state.MemberInput ?? "");
        if (member.Length == 0) { state.StatusMessage = "成员值不能为空。"; state.Notify(); return false; }
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.AddSetMemberAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, member, onlyNew: true, CancellationToken.None);
        if (res.Status == RedisKeyWriteStatus.KeyAlreadyExists)
        {
            state.StatusMessage = "成员已存在"; Log(state.StatusMessage, "Warn"); state.Notify(); return false;
        }
        bool ok = await HandleWriteResultAsync(tab, res, "已添加 Set 成员");
        if (ok)
        {
            state.SetCursor = "0";
            await LoadSetPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey.KeyBytes, append: false);
        }
        state.Notify();
        return ok;
    }

    public async Task<bool> DeleteSetMemberAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        RedisSetRow? row = state.SelectedSetRow;
        if (row is null && !string.IsNullOrEmpty(state.MemberInput))
            row = state.SetRows.FirstOrDefault(r => r.Member == state.MemberInput)
                ?? new RedisSetRow { Member = state.MemberInput, MemberBytes = Encoding.UTF8.GetBytes(state.MemberInput) };
        if (row is null) { state.StatusMessage = "请先选择要删除的成员。"; state.Notify(); return false; }
        if (RedisConfirm is null || !await RedisConfirm($"删除成员“{row.Member}”后立即生效，是否继续？")) return false;
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.RemoveSetMemberAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, row.MemberBytes, CancellationToken.None);
        bool ok = await HandleWriteResultAsync(tab, res, "已删除 Set 成员");
        if (ok) await LoadSetPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey.KeyBytes, append: false);
        state.Notify();
        return ok;
    }

    // ---------- ZSet ----------
    private static async Task LoadZSetPageCoreAsync(IRedisSession session, RedisBrowserState state, int db, byte[] keyBytes)
    {
        var page = await session.GetZSetPageAsync(db, keyBytes, state.ZOffset, PageSize, CancellationToken.None);
        state.ZRows.Clear();
        foreach (var kv in page.Entries)
        {
            var (text, binary) = RedisValueCodec.DecodeText(kv.Key);
            state.ZRows.Add(new RedisZSetRow { MemberBytes = kv.Key, Member = text, IsBinary = binary, Score = kv.Value });
        }
        state.ZOffset = page.Offset;
        state.ZTotal = page.TotalLength;
        state.ZHasNext = page.HasNextPage;
    }

    public async Task<bool> LoadZSetPageAsync(QueryTab tab, bool next)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (next && !state.ZHasNext) return false;
        state.ZOffset = next ? state.ZOffset + PageSize : Math.Max(0, state.ZOffset - PageSize);
        if (state.SelectedKey is not null && tab.Connection is not null)
        {
            var session = _redisFactory.GetSharedSession(tab.Connection);
            await LoadZSetPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey.KeyBytes);
        }
        state.Notify();
        return true;
    }

    public async Task<bool> SaveZSetMemberAsync(QueryTab tab, bool isNew)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        var selectedRow = state.SelectedZRow;
        var memberText = state.ZMemberInput ?? "";
        var member = selectedRow is not null && memberText == selectedRow.Member
            ? selectedRow.MemberBytes
            : RedisValueCodec.EncodeText(memberText, selectedRow?.IsBinary == true);
        if (member.Length == 0 || !double.TryParse(state.ZScoreInput, NumberStyles.Float, CultureInfo.InvariantCulture, out double score) || double.IsNaN(score) || double.IsInfinity(score))
        {
            state.StatusMessage = "请填写成员名称和有效的分数数值（支持小数）。";
            Log(state.StatusMessage, "Warn");
            state.Notify();
            return false;
        }
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.UpsertZSetMemberAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, member, score, onlyNew: isNew, CancellationToken.None);
        if (res.Status == RedisKeyWriteStatus.KeyAlreadyExists)
        {
            state.StatusMessage = "成员已存在"; Log(state.StatusMessage, "Warn"); state.Notify(); return false;
        }
        bool ok = await HandleWriteResultAsync(tab, res, isNew ? "已添加有序集合成员" : "已保存有序集合分数");
        if (ok) await LoadZSetPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey.KeyBytes);
        state.Notify();
        return ok;
    }

    public async Task<bool> DeleteZSetMemberAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (!EnsureRedisBrowserReady(tab, state)) return false;
        if (state.SelectedKey is null || tab.Connection is null) return false;
        RedisZSetRow? row = state.SelectedZRow;
        if (row is null && !string.IsNullOrEmpty(state.ZMemberInput))
            row = state.ZRows.FirstOrDefault(r => r.Member == state.ZMemberInput)
                ?? new RedisZSetRow { Member = state.ZMemberInput, MemberBytes = Encoding.UTF8.GetBytes(state.ZMemberInput) };
        if (row is null) { state.StatusMessage = "请先选择要删除的成员。"; state.Notify(); return false; }
        if (RedisConfirm is null || !await RedisConfirm($"删除成员“{row.Member}”后立即生效，是否继续？")) return false;
        var session = _redisFactory.GetSharedSession(tab.Connection);
        var res = await session.RemoveZSetMemberAsync(tab.RedisDbIndex, state.SelectedKey.KeyBytes, row.MemberBytes, CancellationToken.None);
        bool ok = await HandleWriteResultAsync(tab, res, "已删除有序集合成员");
        if (ok) await LoadZSetPageCoreAsync(session, state, tab.RedisDbIndex, state.SelectedKey.KeyBytes);
        state.Notify();
        return ok;
    }

    // ---------- Key 生命周期 ----------
    public async Task<bool> CreateRedisKeyAsync(ConnectionProfile profile, int db, RedisKeyKind kind, string keyName, string initialContent, int? ttlSeconds = null)
    {
        if (!EnsureRedisProfileReady(profile)) return false;
        if (string.IsNullOrWhiteSpace(keyName)) { Log("Key 名称不能为空。", "Warn"); return false; }
        if (ttlSeconds is < 1) { Log("请输入大于等于 1 的整数秒数。", "Warn"); return false; }
        var lines = (initialContent ?? "").Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();

        byte[]? stringValue = null;
        List<KeyValuePair<byte[], byte[]>>? hashFields = null;
        List<byte[]>? listItems = null, setMembers = null;
        List<KeyValuePair<byte[], double>>? zItems = null;

        switch (kind)
        {
            case RedisKeyKind.String:
                stringValue = Encoding.UTF8.GetBytes(initialContent ?? "");
                break;
            case RedisKeyKind.Hash:
            {
                hashFields = new List<KeyValuePair<byte[], byte[]>>();
                foreach (var line in lines)
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) { Log("Hash 初始内容每行格式应为 字段=值", "Warn"); return false; }
                    hashFields.Add(new(Encoding.UTF8.GetBytes(line[..eq].Trim()), Encoding.UTF8.GetBytes(line[(eq + 1)..])));
                }
                if (hashFields.Count == 0) { Log("Hash 初始字段不能为空。", "Warn"); return false; }
                break;
            }
            case RedisKeyKind.List:
                listItems = lines.Select(l => Encoding.UTF8.GetBytes(l.Trim())).ToList();
                if (listItems.Count == 0) { Log("List 初始元素不能为空。", "Warn"); return false; }
                break;
            case RedisKeyKind.Set:
                setMembers = lines.Select(l => Encoding.UTF8.GetBytes(l.Trim())).ToList();
                if (setMembers.Count == 0) { Log("Set 初始成员不能为空。", "Warn"); return false; }
                break;
            case RedisKeyKind.SortedSet:
            {
                zItems = new List<KeyValuePair<byte[], double>>();
                foreach (var line in lines)
                {
                    int eq = line.LastIndexOf('=');
                    if (eq < 0 || !double.TryParse(line[(eq + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double score))
                    { Log("Sorted Set 初始内容每行格式应为 成员=分数（分数为数值）", "Warn"); return false; }
                    zItems.Add(new(Encoding.UTF8.GetBytes(line[..eq]), score));
                }
                if (zItems.Count == 0) { Log("Sorted Set 初始成员不能为空。", "Warn"); return false; }
                break;
            }
            default: return false;
        }

        var session = _redisFactory.GetSharedSession(profile);
        bool created = await session.CreateKeyAtomicAsync(db, kind, Encoding.UTF8.GetBytes(keyName), stringValue, hashFields, listItems, setMembers, zItems, ttlSeconds, CancellationToken.None);
        if (!created)
        {
            Log("该 Key 已存在，未覆盖原数据", "Warn");
            return false;
        }
        Log($"已新建 Key · {keyName}");
        var browserTab = Tabs.FirstOrDefault(t => t.IsRedisBrowserTab && t.Connection?.Id == profile.Id && t.RedisDbIndex == db);
        if (browserTab is not null) await LoadRedisKeysAsync(browserTab, reset: true);
        return true;
    }

    public async Task<bool> RenameRedisKeyAsync(ConnectionProfile profile, int db, byte[] oldKey, string newName, bool overwrite)
    {
        if (!EnsureRedisProfileReady(profile)) return false;
        if (string.IsNullOrWhiteSpace(newName)) { Log("新 Key 名称不能为空。", "Warn"); return false; }
        var session = _redisFactory.GetSharedSession(profile);
        var res = await session.RenameKeyAsync(db, oldKey, Encoding.UTF8.GetBytes(newName), overwrite, CancellationToken.None);
        if (res.Status == RedisKeyWriteStatus.KeyAlreadyExists) { Log("目标 Key 名称已存在，未覆盖原数据", "Warn"); return false; }
        if (res.Status == RedisKeyWriteStatus.KeyMissing) { Log("该 Key 已不存在", "Warn"); return false; }
        Log($"已重命名 Key · {KeyBytesText(oldKey)} → {newName}");
        var browserTab = Tabs.FirstOrDefault(t => t.IsRedisBrowserTab && t.Connection?.Id == profile.Id && t.RedisDbIndex == db);
        if (browserTab is not null)
        {
            var state = GetRedisBrowser(browserTab);
            if (state.SelectedKey is { } selected && selected.KeyBytes.SequenceEqual(oldKey))
            {
                var newEntry = new RedisKeyEntry(Encoding.UTF8.GetBytes(newName), newName, selected.Kind, selected.RawTypeName);
                state.SelectedKey = newEntry;
                await RefreshRedisDetailAsync(browserTab);
            }
            await LoadRedisKeysAsync(browserTab, reset: true);
        }
        return true;
    }

    public async Task<bool> DeleteRedisKeyAsync(QueryTab tab)
    {
        var state = GetRedisBrowser(tab);
        if (state.SelectedKey is null || tab.Connection is null) return false;
        var key = state.SelectedKey.KeyBytes;
        bool ok = await DeleteRedisKeyByNameAsync(tab.Connection, tab.RedisDbIndex, key);
        if (ok)
        {
            state.SelectedKey = null;
            state.Meta = null;
            state.IsMissing = false;
            state.EditText = state.OriginalText = "";
            state.StatusMessage = "已删除当前 Key，请在左侧选择其他 Key";
            state.Notify();
        }
        return ok;
    }

    public async Task<bool> DeleteRedisKeyByNameAsync(ConnectionProfile profile, int db, byte[] key)
    {
        if (!EnsureRedisProfileReady(profile)) return false;
        string label = KeyBytesText(key);
        if (RedisConfirm is null || !await RedisConfirm($"永久删除 Key “{label}”？此操作不可撤销。")) return false;
        var session = _redisFactory.GetSharedSession(profile);
        var res = await session.DeleteKeyAsync(db, key, CancellationToken.None);
        if (res.Status == RedisKeyWriteStatus.KeyMissing)
        {
            Log("该 Key 已不存在或已被删除", "Warn");
            return false;
        }
        Log("已删除 Key · " + label);
        var browserTab = Tabs.FirstOrDefault(t => t.IsRedisBrowserTab && t.Connection?.Id == profile.Id && t.RedisDbIndex == db);
        if (browserTab is not null) await LoadRedisKeysAsync(browserTab, reset: true);
        return true;
    }

    public QueryTab? OpenRedisConsole(ConnectionProfile profile, int? dbIndex = null, string? prefill = null)
    {
        int db = dbIndex ?? (int.TryParse(profile.Database, out int d) && d >= 0 ? d : 0);
        var tab = new QueryTab
        {
            Title = $"命令行 · {profile.Name}",
            Connection = CloneForDatabase(profile, db.ToString(CultureInfo.InvariantCulture)),
            IsRedisConsoleTab = true,
            RedisDbIndex = db
        };
        if (prefill is not null)
        {
            tab.Sql = prefill;
            tab.SavedSql = prefill;
        }
        Tabs.Add(tab);
        Tab = tab;
        Connection = Connections.FirstOrDefault(c => c.Id == profile.Id) ?? profile;
        Log($"已打开命令行 · {profile.Name} / db{db}");
        return tab;
    }

    public async Task RedisHeartbeatAsync(ConnectionProfile profile)
    {
        try
        {
            var session = _redisFactory.GetSharedSession(profile);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Min(15, profile.Timeout)));
            await session.TestAsync(cts.Token);
        }
        catch
        {
            _connected.Remove(profile.Id);
            _disconnected.Add(profile.Id);
            Changed(nameof(ConnectionStatus));
            await _redisFactory.ReleaseConnectionAsync(profile.Id);
            DropRedisConsoleSessionsForProfile(profile.Id);
            Log("Redis 心跳失败，连接已标记断开", "Warn");
        }
    }

    private void RefreshRedisTabsForProfile(ConnectionProfile profile)
    {
        foreach (var tab in Tabs.Where(t => t.Connection?.Id == profile.Id && (t.IsRedisBrowserTab || t.IsRedisConsoleTab)))
            tab.Connection = CloneForDatabase(profile, tab.RedisDbIndex.ToString(CultureInfo.InvariantCulture));
    }

    public async Task DisconnectRedisAsync(ConnectionProfile profile)
    {
        await _redisFactory.ReleaseConnectionAsync(profile.Id);
        foreach (var tab in Tabs.Where(t => t.Connection?.Id == profile.Id && (t.IsRedisBrowserTab || t.IsRedisConsoleTab)).ToList())
            ReleaseRedisBrowser(tab);
        _connected.Remove(profile.Id);
        _disconnected.Add(profile.Id);
        Changed(nameof(ConnectionStatus));
        foreach (var node in Nodes.Where(n => n.Profile.Id == profile.Id))
        {
            node.Label = (node.Profile.Favorite ? "★ " : "") + node.Profile.Name;
            node.IconColor = string.IsNullOrWhiteSpace(node.Profile.Color) ? node.Profile.Kind.DefaultColor() : node.Profile.Color;
            node.IsOpen = false;
            node.IsExpanded = false;
            node.Loaded = false;
            node.Children.Clear();
            node.Children.Add(CreateLoadPlaceholder(node.Profile));
        }
        Log("已断开 Redis 连接 · " + profile.Name);
    }
}