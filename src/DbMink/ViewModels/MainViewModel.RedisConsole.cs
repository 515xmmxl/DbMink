using System.Diagnostics;
using System.Text;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<QueryTab, RedisConsoleState> _redisConsoleStates = new();

    public RedisConsoleState GetRedisConsole(QueryTab tab)
    {
        if (_redisConsoleStates.TryGetValue(tab, out var state)) return state;
        state = new RedisConsoleState
        {
            Input = !string.IsNullOrEmpty(tab.Sql) && tab.Sql != QueryTab.DefaultSql ? tab.Sql : "",
            CurrentDb = tab.RedisDbIndex
        };
        _redisConsoleStates[tab] = state;
        return state;
    }

    private void RemoveRedisConsoleState(QueryTab tab)
    {
        if (_redisConsoleStates.Remove(tab, out var state))
        {
            state.CurrentCts?.Cancel();
            state.CurrentCts = null;
        }
    }

    private IRedisConsoleSession GetOrCreateRedisConsoleSession(QueryTab tab)
    {
        if (_redisConsoles.TryGetValue(tab, out var session)) return session;
        session = _redisFactory.CreateConsoleSession(tab.Connection!);
        _redisConsoles[tab] = session;
        return session;
    }

    private void DropRedisConsoleSessionsForProfile(Guid profileId)
    {
        foreach (var tab in _redisConsoles.Keys.Where(t => t.Connection?.Id == profileId).ToList())
            if (_redisConsoles.Remove(tab, out var session)) _ = session.DisposeAsync();
    }

    public async Task<bool> ExecuteRedisConsoleAsync(QueryTab tab)
    {
        var state = GetRedisConsole(tab);
        if (state.Running || tab.Connection is not { } profile) return false;
        if (_disconnected.Contains(profile.Id))
        {
            state.LastSummary = "该连接已断开，请先点击连接。";
            Log(state.LastSummary, "Warn");
            state.Notify();
            return false;
        }

        IReadOnlyList<IReadOnlyList<byte[]>> batch;
        try { batch = RedisCommandParser.ParseBatch(state.Input ?? ""); }
        catch (ArgumentException ex)
        {
            state.LastSummary = ex.Message;
            Log("命令格式错误：" + ex.Message, "Warn");
            state.Notify();
            return false;
        }
        if (batch.Count == 0) return false;
        if (batch.Any(RedisCommandParser.HasMaskedSecret))
        {
            state.LastSummary = "命令包含已脱敏的 **** 占位符，请重新填写实际密码后再执行。";
            Log(state.LastSummary, "Warn");
            state.Notify();
            return false;
        }

        var dangerousMessages = new List<string>();
        foreach (var args in batch)
        {
            if (RedisCommandParser.IsDangerous(args, out string reason))
                dangerousMessages.Add("- " + RedisCommandParser.MaskSecrets(args) + "：" + reason);
        }
        if (dangerousMessages.Count > 0)
        {
            string message = "本次命令包含高风险操作，执行后不可撤销：\n\n" + string.Join("\n", dangerousMessages.Take(10)) + "\n\n确定执行吗？";
            bool confirmed = RedisConfirm is not null && await RedisConfirm(message);
            if (!confirmed)
            {
                state.LastSummary = "已取消危险命令执行，未向服务器发送任何命令";
                Log("已取消危险命令执行", "Warn");
                state.Notify();
                return false;
            }
        }

        var session = GetOrCreateRedisConsoleSession(tab);
        var cts = new CancellationTokenSource();
        state.CurrentCts = cts;
        state.Running = true;
        state.LastSummary = $"正在执行 {batch.Count} 条命令…";
        state.Notify();

        int executed = 0, failed = 0;
        bool userCancelled = false;

        foreach (var cmdArgs in batch)
        {
            if (cts.IsCancellationRequested) { userCancelled = true; break; }

            string masked = RedisCommandParser.MaskSecrets(cmdArgs);
            var watch = Stopwatch.StartNew();
            try
            {
                var reply = await session.ExecuteAsync(cmdArgs, cts.Token).WaitAsync(cts.Token);
                watch.Stop();
                executed++;
                bool isErr = reply.Kind == RedisReplyKind.Error;
                if (isErr) failed++;
                string resultText = isErr ? (reply.Text ?? "未知错误") : RedisCommandCatalog.FormatReply(reply);
                state.Entries.Add(new RedisConsoleEntry
                {
                    Number = state.NextEntryNumber++,
                    CommandText = masked,
                    ResultText = resultText,
                    IsError = isErr,
                    ElapsedMs = watch.ElapsedMilliseconds
                });

                if (!isErr && Encoding.ASCII.GetString(cmdArgs[0]).Equals("SELECT", StringComparison.OrdinalIgnoreCase))
                {
                    state.CurrentDb = session.CurrentDatabase;
                    SyncRedisTabDatabase(tab, session.CurrentDatabase);
                    state.Notify();
                }

                state.History.Add(masked);
                while (state.History.Count > 200) state.History.RemoveAt(0);
            }
            catch (OperationCanceledException)
            {
                watch.Stop();
                executed++;
                userCancelled = true;
                state.Entries.Add(new RedisConsoleEntry
                {
                    Number = state.NextEntryNumber++,
                    CommandText = masked,
                    ResultText = "已取消（客户端停止等待并已恢复命令行会话）",
                    IsError = false,
                    ElapsedMs = watch.ElapsedMilliseconds
                });
                try { await session.ReconnectToCurrentDatabaseAsync(CancellationToken.None); }
                catch (Exception rex) { Log("恢复命令行会话失败：" + rex.Message, "Warn"); }
                break;
            }
            catch (Exception ex)
            {
                watch.Stop();
                executed++;
                failed++;
                state.Entries.Add(new RedisConsoleEntry
                {
                    Number = state.NextEntryNumber++,
                    CommandText = masked,
                    ResultText = ex.Message,
                    IsError = true,
                    ElapsedMs = watch.ElapsedMilliseconds
                });
            }
            state.Notify();
        }

        state.CurrentDb = session.CurrentDatabase;
        SyncRedisTabDatabase(tab, session.CurrentDatabase);
        while (state.Entries.Count > 200) state.Entries.RemoveAt(0);

        state.Running = false;
        state.CurrentCts = null;
        cts.Dispose();
        state.LastSummary = $"共 {executed} 条 · 成功 {executed - failed} · 失败 {failed}" + (userCancelled ? " · 已停止等待并恢复会话" : "");
        Log($"Redis 命令执行（db{state.CurrentDb}）· {state.LastSummary}", failed > 0 || userCancelled ? "Warn" : "Info");
        state.Notify();
        return executed > 0 && !userCancelled;
    }

    public void StopRedisConsole(QueryTab tab)
    {
        var state = GetRedisConsole(tab);
        if (!state.Running) return;
        state.LastSummary = "正在停止等待…";
        state.CurrentCts?.Cancel();
        state.Notify();
    }

    public void ClearRedisConsole(QueryTab tab)
    {
        var state = GetRedisConsole(tab);
        state.Entries.Clear();
        state.LastSummary = "已清空输出";
        state.Notify();
    }
}