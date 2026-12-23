# Design

完整技术设计见仓库文档：`specs/features/redis-support_技术方案.md`（覆盖 `specs/features/redis-support.md` 中全部 AC-001～AC-037 并给出接口契约、Lua 脚本与逐文件改动清单）。

## 核心决策摘要

1. **驱动**：`StackExchange.Redis 2.13.26`（固定版本，显式 RESP2，纯托管兼容单文件发布），不引入 `NRedisStack`。
2. **抽象边界**：新增独立 `IRedisSession` / `IRedisConsoleSession` / `IRedisSessionFactory`，二进制 Key/字段/值以 `byte[]` 传递；`DbProviderFactory.Create` 对 Redis 抛 `NotSupportedException` 防误入 SQL。
3. **会话拓扑**：浏览与元数据按 `profile.Id` 共享 `ConnectionMultiplexer` 并通过 `GetDatabase(dbIndex)` 路由；每个命令行标签独占一条 `ConnectionMultiplexer` 会话并串行执行，原生支持 `SELECT` 与 `MULTI/EXEC`，取消长耗时命令后废弃并重建该专属会话。
4. **安全与一致性**：写已存在键的接口使用 Lua 原子校验 `EXISTS` 与 `TYPE` 防止外部删键后复活残缺键；String 默认 `KEEPTTL` 保留 TTL；List 按下标插入/删除使用无哨兵的 Lua 平移脚本保序原子执行；TTL 输入要求 >=1 整数秒。
5. **持久化兼容**：`DatabaseKind.Redis = 4` 追加末尾（配置文件枚举为整数序列化）；密码与 SSH 凭据沿用现有 AES-256-GCM 加密与加密备份；`AUTH` 在回显、历史和日志写入前脱敏为 `****`。
6. **离线与实库测试**：离线测试用 `tests/` 内的内存替身实现接口覆盖全部 AC；新增可选 `--redis-live` 实库检查（`DBMINK_REDIS_*` 环境变量），只删除带唯一前缀的自建测试键，严禁 `FLUSHDB`/`FLUSHALL`。
