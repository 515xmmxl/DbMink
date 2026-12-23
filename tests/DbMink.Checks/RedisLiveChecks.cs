using System.Text;
using DbMink.Models;
using DbMink.Providers;
using DbMink.ViewModels;

namespace DbMink.Checks;

internal static class RedisLiveChecks
{
    public static async Task<int> Run()
    {
        string host = Environment.GetEnvironmentVariable("DBMINK_REDIS_HOST") ?? "127.0.0.1";
        int port = int.TryParse(Environment.GetEnvironmentVariable("DBMINK_REDIS_PORT"), out int p) ? p : 6379;
        string username = Environment.GetEnvironmentVariable("DBMINK_REDIS_USERNAME") ?? "";
        string password = Environment.GetEnvironmentVariable("DBMINK_REDIS_PASSWORD") ?? "";
        int requestedDb = int.TryParse(Environment.GetEnvironmentVariable("DBMINK_REDIS_DB"), out int d) ? d : 15;
        bool ssl = string.Equals(Environment.GetEnvironmentVariable("DBMINK_REDIS_SSL"), "true", StringComparison.OrdinalIgnoreCase);

        var profile = new ConnectionProfile
        {
            Kind = DatabaseKind.Redis,
            Name = "Redis Live",
            Host = host,
            Port = port,
            Username = username,
            Password = password,
            Ssl = ssl,
            Database = requestedDb.ToString(),
            Timeout = 10
        };
        var factory = new RedisSessionFactory();
        var created = new List<(int Db, byte[] Key)>();
        int passed = 0;
        void Check(bool cond, string name)
        {
            if (!cond) throw new InvalidOperationException("FAILED: " + name);
            passed++;
            Console.WriteLine("PASS " + name);
        }

        try
        {
            var session = factory.GetSharedSession(profile);
            await session.TestAsync(CancellationToken.None);
            Check(true, "PING test connection succeeds");

            int dbCount = await session.GetDatabaseCountAsync(CancellationToken.None);
            int db = requestedDb < dbCount && requestedDb >= 0 ? requestedDb : Math.Max(0, dbCount - 1);
            Console.WriteLine($"Using logical database db{db} (server databases={dbCount}); cleanup only deletes keys created by this run.");

            byte[] Key(string suffix)
            {
                var k = Encoding.UTF8.GetBytes($"dbmink-check:{Guid.NewGuid():N}:{suffix}");
                created.Add((db, k));
                return k;
            }

            // String + TTL 保留
            var sKey = Key("string");
            Check(await session.CreateKeyAtomicAsync(db, RedisKeyKind.String, sKey, Encoding.UTF8.GetBytes("v1"), null, null, null, null, 300, CancellationToken.None),
                "create String key with initial TTL");
            var setRes = await session.SetStringAsync(db, sKey, Encoding.UTF8.GetBytes("v2"), RedisExpiryMode.KeepExisting, 0, onlyIfExists: true, CancellationToken.None);
            var meta = await session.GetKeyMetaAsync(db, sKey, CancellationToken.None);
            Check(setRes.Status == RedisKeyWriteStatus.Success && Encoding.UTF8.GetString((await session.GetStringAsync(db, sKey, CancellationToken.None))!) == "v2"
                && meta is { TtlSeconds: > 0 and <= 300 }, "SET KEEPTTL preserves original TTL on real server");
            bool badTtl = false;
            try { await session.SetExpiryAsync(db, sKey, RedisExpiryMode.ExpireAfter, 0, CancellationToken.None); } catch (ArgumentException) { badTtl = true; }
            Check(badTtl, "TTL 0 rejected locally before sending");

            // Hash
            var hKey = Key("hash");
            await session.CreateKeyAtomicAsync(db, RedisKeyKind.Hash, hKey, null, new[] { new KeyValuePair<byte[], byte[]>(Encoding.UTF8.GetBytes("f1"), Encoding.UTF8.GetBytes("v1")) }, null, null, null, null, CancellationToken.None);
            Check((await session.PutHashFieldAsync(db, hKey, Encoding.UTF8.GetBytes("f1"), Encoding.UTF8.GetBytes("other"), isNew: true, CancellationToken.None)).Status == RedisKeyWriteStatus.KeyAlreadyExists,
                "HSETNX atomic new field rejects duplicate");
            var hPage = await session.ScanHashAsync(db, hKey, "0", 100, "*", CancellationToken.None);
            Check(hPage.Entries.Count == 1 && hPage.Entries[0].Value.SequenceEqual(Encoding.UTF8.GetBytes("v1")), "HSCAN page reads hash entries");

            // List 原子下标插入删除
            var lKey = Key("list");
            await session.CreateKeyAtomicAsync(db, RedisKeyKind.List, lKey, null, null, new[] { Encoding.UTF8.GetBytes("a"), Encoding.UTF8.GetBytes("a") }, null, null, null, CancellationToken.None);
            await session.InsertListAtAsync(db, lKey, 1, Encoding.UTF8.GetBytes("X"), append: false, CancellationToken.None);
            await session.RemoveListAtAsync(db, lKey, 0, CancellationToken.None);
            var lPage = await session.GetListPageAsync(db, lKey, 0, 100, CancellationToken.None);
            Check(lPage.Items.Count == 2 && Encoding.UTF8.GetString(lPage.Items[0]) == "X" && Encoding.UTF8.GetString(lPage.Items[1]) == "a",
                "List Lua insert/remove by absolute index preserves exact order");

            // Set / ZSet / Rename / TTL
            var zKey = Key("zset");
            await session.CreateKeyAtomicAsync(db, RedisKeyKind.SortedSet, zKey, null, null, null, null, new[] { new KeyValuePair<byte[], double>(Encoding.UTF8.GetBytes("m1"), 5), new KeyValuePair<byte[], double>(Encoding.UTF8.GetBytes("m2"), 1) }, null, CancellationToken.None);
            var zPage = await session.GetZSetPageAsync(db, zKey, 0, 100, CancellationToken.None);
            Check(zPage.Entries.Count == 2 && zPage.Entries[0].Value == 1, "ZSet ZRANGE WITHSCORES ordered ascending");

            var renamedKey = Encoding.UTF8.GetBytes(sKey.Length + ":renamed");
            created.Add((db, renamedKey));
            Check((await session.RenameKeyAsync(db, sKey, renamedKey, overwrite: false, CancellationToken.None)).Status == RedisKeyWriteStatus.Success
                && (await session.GetKeyMetaAsync(db, renamedKey, CancellationToken.None)) is { TtlSeconds: > 0 }, "RENAME preserves original TTL");

            // 命令行独占会话 SELECT + 错误回复
            var console = factory.CreateConsoleSession(MainViewModel.CloneForDatabase(profile, db.ToString()));
            Check(RedisResultText(await console.ExecuteAsync(new[] { Encoding.UTF8.GetBytes("PING") }, CancellationToken.None)) == "PONG", "console PING returns PONG");
            var sel = await console.ExecuteAsync(new[] { Encoding.UTF8.GetBytes("SELECT"), Encoding.ASCII.GetBytes(db.ToString()) }, CancellationToken.None);
            Check(sel.Kind != RedisReplyKind.Error && console.CurrentDatabase == db, "console SELECT updates CurrentDatabase");
            var unknown = await console.ExecuteAsync(new[] { Encoding.ASCII.GetBytes("DBMINK_UNKNOWN_CMD") }, CancellationToken.None);
            Check(unknown.Kind == RedisReplyKind.Error, "console unknown command returns Error reply without throwing");
            await console.DisposeAsync();

            Console.WriteLine($"All {passed} Redis live checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Redis live check failed: " + ex.Message);
            return 1;
        }
        finally
        {
            try
            {
                var cleanupSession = factory.GetSharedSession(profile);
                foreach (var (kdb, k) in created)
                {
                    try { await cleanupSession.DeleteKeyAsync(kdb, k, CancellationToken.None); } catch { }
                }
            }
            catch { }
            await factory.CloseAllAsync();
        }
    }

    private static string RedisResultText(RedisCommandReply reply) => reply.Kind switch
    {
        RedisReplyKind.Text => reply.Text ?? "",
        RedisReplyKind.Integer => reply.Integer.ToString(),
        _ => ""
    };
}
