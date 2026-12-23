# Redis 支持 — 技术设计文档

## 1. 设计概要

**功能描述**：在 DbMink 中新增 Redis 数据库类型，复用现有连接管理/凭据加密/SSH 隧道/真标签页外壳，提供“按库一个 Key 浏览标签页”（左侧 Key 列表、右侧五种基础类型与 TTL 详情）与“每标签独占会话的命令行标签页”，并以独立 `IRedisSession` 数据接口与 SQL 体系解耦。

**影响范围**：`Models`（`DatabaseKind`、`ConnectionProfile`、`QueryTab`、`ObjectNode`）、`Providers`（新增 Redis 会话与工厂、抽取共享 SSH 隧道、`DbProviderFactory` 拦截）、`Services`（命令解析/脱敏、值编解码、命令目录补全）、`ViewModels`（`MainViewModel.Redis.cs` 与主文件生命周期钩子）、`Views`（连接对话框按类型显隐、主窗口新增两个 Redis 面板及对应 partial 文件、右键菜单/标签切换/菜单状态适配）、`tests/DbMink.Checks`（SQL 遍历类型收敛、徽标 4→5、新增 Redis 离线断言与内存替身、可选 `--redis-live`）、文档与 `openspec`。

**技术难点**：
1. 共享浏览连接与命令行有状态会话（`SELECT`、`MULTI/EXEC`、取消长耗时命令）隔离，不能串库、不能因取消导致后续回包错位。
2. 二进制安全的 Key / 字段 / 成员 / 值展示与编辑（严格 UTF-8 判定、HEX 兜底、文本写回提示）。
3. List 按绝对下标插入/删除在存在重复值和并发写入时的原子与保序保证，且不用易碰撞哨兵值。
4. 编辑不存在的 Hash/集合时必须阻止“复活成残缺新键”（先原子校验存在性与类型），并默认保留 String 原 TTL。
5. `DatabaseKind` 以数字持久化，枚举追加位置、SQL 方言 `switch` 默认分支和遍历所有枚举值的既有测试都需兼容。

**外部依赖**：
- 新增 NuGet 包：`StackExchange.Redis` **`2.13.26`**（MIT，`net8.0` 目标），传递依赖 `Microsoft.Extensions.Logging.Abstractions 8.0.0`、`Pipelines.Sockets.Unofficial 2.2.16`、`System.IO.Hashing 10.0.2`，全部为纯托管程序集，兼容现有 `PublishSingleFile=true` 发布流程。首次还原通过 `.tools/dotnet` 下载至仓库本地 `.tools/packages`，不安装系统级运行环境。
- 不引入 `NRedisStack`、不引入 DI 容器或 Mock 框架。
- 服务器兼容基线：Redis 5.0+ 可连接使用核心功能（Redis 6.0+ 支持 ACL 与原生 `SCAN TYPE`；低于 6.0 自动使用客户端补查类型过滤回退）。

---

## 2. 架构概览

沿用项目“Views 轻薄、业务在 ViewModels/Services/Providers、无框架 Observable 状态、按功能拆 partial”的既有模式。Redis **不实现关系型 `IDbProvider`**，通过独立的会话接口与工厂注入接入，测试替身只放在测试工程。

| 层 | 模块 / 文件（新增或修改） | 职责边界 |
|----|--------------------------|----------|
| Models | `Models.cs`（修改） | `DatabaseKind` 末尾追加 `Redis`；类型扩展显示 `Redis` / 徽章 `R` / 默认色 `#DC382D`；`QueryTab` 增加 Redis 标签类型与当前库号、辅助脏标记 `IsAuxDirty` |
| Providers | `IRedisSession.cs`（新增） | 定义浏览共享会话与命令行独占会话接口、领域记录与枚举，不引用 SQL 类型，也不把 StackExchange 类型暴露给 ViewModel |
| Providers | `RedisSession.cs`、`RedisSessionFactory.cs`（新增） | StackExchange.Redis 实现；浏览共享多路复用连接池缓存与释放；命令行独占会话创建/取消后重建；SSL 与 SSH 接入 |
| Providers | `SshTunnel.cs`（新增抽取）、`SshDbProvider.cs`（改调） | 抽取 SSH.NET 客户端、本地端口转发与 SHA256 主机指纹校验为可复用组件；`SshDbProvider.Fingerprint` 保留转发，原关系型行为不变 |
| Providers | `IDbProvider.cs`（修改工厂分支） | `DbProviderFactory.Create/CreateDirect` 遇到 `DatabaseKind.Redis` 明确抛 `NotSupportedException`，防止误入 SQL 路径 |
| Services | `RedisCommandParser.cs`（新增） | 纯函数：单行参数解析（引号/转义）、多行逻辑命令切分、危险命令识别、`AUTH` 脱敏回显 |
| Services | `RedisCommandCatalog.cs`（新增） | 常用 Redis 命令元数据与输入补全过滤、回复树格式化文本渲染（纯函数可离线单测） |
| Services | `RedisValueCodec.cs`（新增） | 二进制安全编码转换：严格 UTF-8 文本判定、替代显示文本、HEX 编解码、JSON 只读美化（不改原字节） |
| ViewModels | `MainViewModel.Redis.cs`（新增）、`MainViewModel.cs`（钩子） | 逻辑库节点加载、浏览标签打开去重、按标签代次防迟到的数据读写编排、外部删改类型检测、会话释放与 Redis 心跳 `PING`；不占用全局 `Guard` |
| Views | `ConnectionDialog.cs`（修改） | Redis 类型专属表单标签与字段显隐、默认端口与默认库编号校验 |
| Views | `MainWindow.axaml`（修改）、`MainWindow.Redis.cs`、`MainWindow.RedisConsole.cs`（新增） | `RedisBrowserPanel`（左 Key 列表 + 右类型详情 + TTL）与 `RedisConsolePanel`（当前库 + 多行输入 + 补全 + 结果列表）；与现有面板在同一工作区插槽互斥显示 |
| Views | `MainWindow.axaml.cs`、`Layout.cs`、`Workbench.cs`、`Editing.cs`、`MenuActions.cs`、`ContextMenu.cs`、`Databases.cs`（修改） | 接入 `UpdateWorkspaceState` / `ShouldShowEditor` / `UpdatePageActions` / `UpdateMenuState`；树双击/Enter/右键分支；Redis 标签隐藏 SQL 编辑器和 SQL 按钮；脏草稿关闭拦截与释放会话 |

**会话拓扑**：浏览共享会话按 `profile.Id` 缓存（连接配置变更或删除时销毁重建）；每个命令行标签页持有独立会话实例，内部用 `SemaphoreSlim(1,1)` 串行执行该标签所有命令。各浏览标签和命令行标签各自维护独立 `CancellationTokenSource`，**不进入全局 `Busy`**，因此 Redis 操作不会卡住正在运行的 SQL 查询。

```mermaid
flowchart LR
    subgraph Views
        P1[RedisBrowserPanel<br/>左 Key 列表 / 右详情]
        P2[RedisConsolePanel<br/>输入 / 补全 / 结果]
    end
    subgraph ViewModels
        VM[MainViewModel.Redis.cs<br/>状态与防迟到代次]
        WS[Per-tab 草稿与状态<br/>RedisBrowserState]
    end
    subgraph Providers
        SS[浏览共享会话<br/>IRedisSession]
        CS[命令行独占会话<br/>IRedisConsoleSession]
        FAC[RedisSessionFactory]
    end
    P1 --> VM --> SS
    P1 --> WS
    P2 --> CS
    VM --> FAC
    CS --> FAC
    SS --> MUX[共享 ConnectionMultiplexer<br/>GetDatabase dbIndex 路由]
    CS --> DCM[专属 ConnectionMultiplexer<br/>物理连接独立]
    MUX --> DB[(Redis)]
    DCM --> DB
```

### 关键链路时序

**浏览页编辑一个 Hash 字段（含外部删键/改类型检测）** → AC-012, AC-023, AC-024, AC-032：

```mermaid
sequenceDiagram
    participant U as 用户
    participant V as RedisBrowser 面板
    participant M as MainViewModel.Redis
    participant R as IRedisSession(共享浏览会话)
    participant DB as Redis 服务器

    U->>V: 修改字段值并点击“保存此项”
    V->>M: SaveHashFieldAsync(tab, fieldBytes, newValueBytes)
    M->>M: Flush/校验输入与格式, 记录操作代次 requestId
    M->>R: UpdateHashFieldCheckedAsync(db, key, field, value)
    R->>DB: EVAL 原子检查 EXISTS 与 TYPE='hash' 后 HSET
    alt Key 已不存在
        DB-->>R: 返回 -1
        R-->>M: 结果 KeyMissing
        M->>M: 清空该标签选中详情并提示“该 Key 已不存在”
    else 类型已变更
        DB-->>R: 返回 -2
        R-->>M: 结果 WrongType(最新类型)
        M->>M: 重新加载最新类型详情并提示“键类型已变更”
    else 成功
        DB-->>R: 返回 1 (TTL 因 HSET 天然不变)
        R-->>M: 成功
        M->>M: 更新当前页缓存, IsAuxDirty=false, 中文日志(无密码)
    end
    Note over M,DB: 若此时用户已切换到其他 Key, 代次不匹配则不覆盖当前界面详情, 仅记录操作日志
```

**命令行执行与取消（独占会话）** → AC-016, AC-018, AC-019, AC-030, AC-031, AC-034, AC-035：

```mermaid
sequenceDiagram
    participant U as 用户
    participant C as RedisConsole 标签
    participant P as RedisCommandParser
    participant S as IRedisConsoleSession(独占)

    U->>C: 输入多行命令并执行
    C->>P: SplitCommands(input) 与 Parse(line)
    alt 引号未闭合/解析失败
        P-->>C: 抛出 ArgumentException(中文原因)
        C->>C: 输入框下方显示校验错误, 不发送服务器
    end
    C->>C: 预检所有批次是否含危险命令(FLUSHALL/FLUSHDB/SHUTDOWN/KEYS)
    alt 含危险命令且用户取消确认
        C->>C: 整次操作终止, 不发送任何命令
    else 确认或无危险命令
        loop 按逻辑行顺序逐条执行(单条异常不中断循环)
            C->>C: 生成脱敏回显文本 AUTH ****
            C->>S: ExecuteAsync(args, cts.Token)
            alt 普通成功/服务器错误回复
                S-->>C: RedisCommandReply(含 OK/字符串/数组/Nil/Error)
                C->>C: 记录序号、耗时、脱敏命令、格式化结果或红色错误
                opt 命令为 SELECT n 且服务器成功
                    S-->>C: CurrentDatabase 已更新为 n
                    C->>C: 顶部当前库显示同步更新为 dbn
                end
            else 用户点击“停止”
                C->>C: cts.Cancel() -> Task.WaitAsync 立即返回取消提示
                C->>S: 废弃旧底层连接并后台重建专属会话, 自动恢复 SELECT 到当前库号
                Note over C,S: 旧会话残余大结果不会污染新会话回包, 下一条命令立即可输入
            end
        end
    end
```

---

## 3. 数据模型与持久化设计

> 本项目是桌面应用，本地不使用关系型数据库表存储业务数据；本节对应模板的数据模型与持久化部分，持久化载体为现有 `connections.json`（字段级 AES-256-GCM 加密）与内存状态，无 SQL 建表或迁移脚本。

### 3.1 枚举与连接配置兼容

- **`DatabaseKind` 末尾追加**：`public enum DatabaseKind { MySQL, PostgreSQL, SqlServer, TDengine, Redis }`。`MySQL=0`～`TDengine=3` 数值保持不变，已有 `connections.json` 无需任何迁移。
- **`DatabaseKindExtensions` 改为显式五分支（消除 `_` 兜底歧义）** → AC-001, AC-037：
  - `DisplayName()`：`Redis => "Redis"`，其余原值。
  - `BadgeLetter()`：`Redis => "R"`。
  - `DefaultColor()`：`Redis => "#DC382D"`（Redis 品牌红，与 MySQL 绿 `#2A8F5F`、PG 蓝 `#3E7FBF`、SQL Server 橙 `#BF6618`、TDengine 紫 `#7C5CD6` 互不重复，白字对比度符合徽标现有设计）。
  - 新增 `public static readonly DatabaseKind[] SqlKinds = [MySQL, PostgreSQL, SqlServer, TDengine];` 供 SQL 专属代码和测试遍历使用。
- **`ConnectionProfile` 字段复用映射**（不新增持久化连接字段，`CloneForDatabase` JSON 往返天然保留所有字段） → AC-001, AC-002, AC-036：

| 现有字段 | Redis 语义 | 默认值与校验 | 加密 |
|----------|-----------|--------------|------|
| `Kind` | `DatabaseKind.Redis` (4) | 必选 | 否（非敏感） |
| `Host` / `Port` | Redis 主机 / 端口 | 端口默认 `6379`，1–65535 | 否 |
| `Username` | ACL 用户名 | 可空；空表示仅密码 `AUTH password`，非空表示 `AUTH user pass` | 否 |
| `Password` | Redis 密码 | 可空（允许无密码本地实例，但测试失败按服务器错误提示） | 是（`WorkspaceStore` 现有 AES-256-GCM 自动加解密） |
| `Database` | 默认逻辑库编号字符串 | 默认 `"0"`，整数范围 `0`～`255`（非负且与服务器库数匹配在连接后提示） | 否 |
| `Ssl` | 启用 TLS | 严格校验证书链与主机名 | — |
| `Timeout` | 连接/命令超时秒数 | 默认 15，范围 1–300（复用现有校验） | 否 |
| `Ssh` | SSH 隧道（`SshOptions` 全部字段） | 完全复用现有 SSH 配置与指纹规则 | SSH 密码/口令已加密 |

- `IntegratedSecurity`、`AllowPublicKeyRetrieval`、`MinimumPoolSize`、`MaximumPoolSize`、`Timezone` 对 Redis 不参与连接构造；连接对话框在 Redis 类型下隐藏这些控件，保持配置简洁。保存时 `UsePooling` 不适用（由会话层自行管理多路复用器）。
- **敏感信息与备份** → AC-035, AC-036：`WorkspaceStore.SaveConnectionsAsync` 现有逻辑已强制加密 `Password` 和 `Ssh.Password/Passphrase`；`PortableWorkspace` 整包用备份口令派生密钥加密。命令行 `AUTH` 脱敏在写入历史、`_vm.Log` 之前就完成，确保 `logs.json`（本身也加密）与界面回显均不含明文密码。

### 3.2 Redis 领域模型（位于 `Providers/IRedisSession.cs`，二进制安全）

所有 Key、字段、成员、值统一以 `byte[]` 表示（不转成有损 string 来回写），仅在 UI 显示层通过 `RedisValueCodec` 转文本：

- `public enum RedisKeyKind { String, Hash, List, Set, SortedSet, Stream, Other }` — 由服务器类型名映射（`string`、`hash`、`list`、`set`、`zset`、`stream`，其余 `Other` 但保留 `RawTypeName` 显示）→ AC-006, AC-025。
- `public sealed record RedisKeyEntry(byte[] KeyBytes, string DisplayKey, RedisKeyKind Kind, string RawTypeName)` → AC-006, AC-025。
- `public sealed record RedisKeyScanPage(IReadOnlyList<RedisKeyEntry> Items, string NextCursor, bool HasMore, long TotalLoadedHint)` — `NextCursor` 使用服务器返回的游标字符串（初始与结束均为 `"0"`），避免 64 位无符号整数溢出；`HasMore = NextCursor != "0"` → AC-005。
- `public sealed record RedisKeyMeta(RedisKeyKind Kind, string RawTypeName, long? Length, long TtlSeconds)` — `TtlSeconds`：`>0` 剩余秒数、`-1` 永久、`-2` 已不存在 → AC-008～AC-013。
- `public enum RedisExpiryMode { KeepExisting, ExpireAfter, Persist }` — 写入与 TTL 接口统一使用该三态，避免多个可空参数组合歧义 → AC-012, AC-013, AC-029。
- `public enum RedisKeyWriteStatus { Success, KeyMissing, WrongType, KeyAlreadyExists, InvalidArgument }` — 写操作返回状态包装 `RedisWriteResult(RedisKeyWriteStatus Status, RedisKeyMeta? CurrentMeta = null)`，将“外部删键/类型变化/同名冲突”作为一等可判定结果返回给 ViewModel，而非靠字符串匹配异常 → AC-015, AC-023, AC-024, AC-033。
- 各类型分页模型：
  - Hash：`RedisHashPage(IReadOnlyList<KeyValuePair<byte[],byte[]>> Entries, string NextCursor, bool HasMore, long? TotalLength)`（基于 `HSCAN` 游标分页，支持服务端 `MATCH` 字段过滤）→ AC-009, AC-028。
  - List：`RedisListPage(IReadOnlyList<byte[]> Items, long Offset, long TotalLength, bool HasNextPage)`（基于 `LRANGE` 偏移分页）→ AC-010。
  - Set：`RedisSetPage(IReadOnlyList<byte[]> Members, string NextCursor, bool HasMore)`（基于 `SSCAN` 游标分页）→ AC-011。
  - ZSet：`RedisZSetPage(IReadOnlyList<KeyValuePair<byte[],double>> Entries, long Offset, long TotalLength, bool HasNextPage)`（`ZRANGE ... WITHSCORES` 按分数升序，同分按字典序稳定排序）→ AC-011。
- 命令回复树（用于命令行展示，纯值对象）：
  - `public enum RedisReplyKind { Text, Integer, Nil, Array, Error }`
  - `public sealed record RedisCommandReply(RedisReplyKind Kind, string? Text = null, long Integer = 0, IReadOnlyList<RedisCommandReply>? Items = null)`（服务器返回 Error 时返回 `Kind=Error` 而不抛出跨进程异常；网络断开/超时抛异常由外层捕获）→ AC-016, AC-031。

### 3.3 标签与浏览内存状态（不持久化到本地文件）

`QueryTab`（`Models.cs` 修改）新增：
- `public bool IsRedisBrowserTab { get; init; }`、`public bool IsRedisConsoleTab { get; init; }` — 与 `IsTableTab`、`IsQueryTab` 互斥：`IsTableTab` 与 `IsQueryTab` 条件追加 `&& !IsRedisBrowserTab && !IsRedisConsoleTab` → AC-032。
- `public int RedisDbIndex { get; set; }` — Redis 浏览标签固定库号，命令行标签的当前库号（变化时通知 `ContextLabel` 与界面绑定）→ AC-016, AC-019。
- `public bool IsAuxDirty { get; set; }`（封装 `Observable.Set` 并触发 `Changed(nameof(DisplayTitle))`）— `DisplayTitle` 判断追加 `|| IsAuxDirty`，关闭检查 `HasLocalChanges` 纳入 `tab.IsAuxDirty`，与现有 SQL 脏点 `•`、关闭确认与退出确认完全打通 → AC-020。

View 侧按现有 `TableCatalog.cs` / `MainWindow.Structure.cs` 的做法，在 `MainWindow.Redis.cs` 使用 `ConditionalWeakTable<QueryTab, RedisBrowserState>` 保存浏览标签瞬时状态，不放进 `QueryTab` 以免污染序列化：
- `RedisBrowserState`：`Pattern`（默认 `"*"`）、`TypeFilter`（默认全部）、`GroupByDelimiter`（默认 `true`，分隔符 `:`）、`ScanCursor`（默认 `"0"`）、`HasMore`、`Keys`（已加载 Key 列表）、`SelectedKeyBytes`、`Meta`、当前值页数据（`StringBytes` / `HashPage` / `ListPage` / `SetPage` / `ZSetPage`）、`EditText`（编辑器未保存文本）、`OriginalText`（载入原文本，用于判定是否脏）、`ViewMode`（`Text / JsonPreview / Hex`）、`Loading`、`Version`（每次选中变化自增，迟到响应丢弃）、`Cancellation`。
- 命令行标签瞬时状态 `RedisConsoleState`：`History`（脱敏后的历史命令文本列表，内存最多 200 条）、`HistoryIndex`、`Entries`（结果展示项：序号、脱敏命令、耗时毫秒、结果文本或错误标记）、`Running`、`CurrentCts`。

---

## 4. 接口契约设计（内部 C# 接口）

> 项目是桌面应用，View 只调用 ViewModel 方法与命令，不使用 HTTP REST。以下接口契约遵循项目现有异步方法 + `CancellationToken` + 中文 `InvalidOperationException`/`ArgumentException` 参数错误的风格（参考 `IDbProvider.cs`）。

### 4.1 浏览会话接口 `IRedisSession : IAsyncDisposable`（共享浏览会话）

**实现**：`StackExchangeRedisSession`（包内内部类，持有 `ConnectionMultiplexer` 与连接配置）。所有方法内部使用 `GetDatabase(db)` 显式指定逻辑库，参数 `db` 必须 `>=0`（负数抛 `ArgumentOutOfRangeException`），游标字符串为空时按 `"0"` 处理，`count` 限制 `1..500`（越界抛 `ArgumentOutOfRangeException`）。 → AC-005, AC-009～AC-015, AC-028

| 方法签名 | 行为说明与内部实现 | 异常 / 返回边界 |
|----------|--------------------|-----------------|
| `Task TestAsync(CancellationToken ct)` | `PING` 并检查连通与认证 | 认证失败/超时/连接拒绝原样抛出驱动异常（含原始错误文本）→ AC-021 |
| `Task<int> GetDatabaseCountAsync(CancellationToken ct)` | 尝试 `CONFIG GET databases` 解析正整数；若权限拒绝或命令异常，回退返回 `16` | 返回 1 以上整数（服务器配置值） → AC-002, AC-022 |
| `Task<RedisKeyScanPage> ScanKeysAsync(int db, string pattern, string cursor, int count, RedisKeyKind? kindFilter, CancellationToken ct)` | 循环执行 `SCAN cursor MATCH pattern COUNT 200`（若服务器版本 >=6.0 且指定了 `kindFilter`，追加 `TYPE <type>`）；不足 `count` 时继续下一游标，**单次最多循环 32 个 SCAN 批次**防止 MATCH 稀疏时空转过长；版本 <6.0 时对候选批量查 `TYPE` 在客户端按 `kindFilter` 过滤（计入本页或留待下批） | 返回累计 `Items`（<=count）、当前 `NextCursor` 与 `HasMore`；游标为 `"0"` 即扫描结束 → AC-005, AC-006 |
| `Task<RedisKeyMeta?> GetKeyMetaAsync(int db, byte[] key, CancellationToken ct)` | `TYPE` 后若 `none` 返回 `null`；否则并行/顺序取 `TTL` 与对应长度命令（`STRLEN`/`HLEN`/`LLEN`/`SCARD`/`ZCARD`，Stream/Other 长度可空） | Key 不存在返回 `null`（由 ViewModel 判断 TTL=-2/不存在态） → AC-008, AC-023 |
| `Task<byte[]?> GetStringAsync(int db, byte[] key, CancellationToken ct)` | `GET` | Key 不存在返回 `null`；类型不匹配抛 `RedisServerException`（上层转 WrongType 流程） |
| `Task<RedisWriteResult> SetStringAsync(int db, byte[] key, byte[] value, RedisExpiryMode expiryMode, int seconds, bool onlyIfExists, CancellationToken ct)` | `KeepExisting` 用 `SET key value KEEPTTL`；`ExpireAfter`（先校验 `seconds>=1`）用 `SET key value EX seconds`；`Persist` 用 `SET key value` 后立即 `PERSIST`（`onlyIfExists` 时用 Lua 包一层先 `EXISTS` 再 `SET/PERSIST` 原子执行） | `onlyIfExists=true` 且 Key 不存在返回 `KeyMissing`，绝不静默新建 → AC-008, AC-012, AC-013, AC-023, AC-029 |
| `Task<RedisHashPage> ScanHashAsync(int db, byte[] key, string cursor, int count, string fieldPattern, CancellationToken ct)` | `HLEN` 取总数 + `HSCAN cursor MATCH fieldPattern COUNT 200` 循环至凑够 `count` 或游标归零（同样最多 32 批保护） | 返回当前页字段值对与游标；过滤改变由上层重置 `cursor="0"` → AC-009, AC-028 |
| `Task<RedisWriteResult> PutHashFieldAsync(int db, byte[] key, byte[] field, byte[] value, bool isNew, CancellationToken ct)` | `isNew` 用 Lua（`EXISTS`+类型检查 + `HEXISTS` 检查）原子防重；非新建用 Lua（先查存在与类型，再 `HSET`） | 新建遇字段已存在返回 `KeyAlreadyExists`；Key 不存在返回 `KeyMissing`；类型不符返回 `WrongType` 及当前 `CurrentMeta` → AC-009, AC-023, AC-024, AC-033 |
| `Task<RedisWriteResult> DeleteHashFieldAsync(int db, byte[] key, byte[] field, CancellationToken ct)` | Lua 检查存在与类型后 `HDEL` | 字段本就不存在返回 `KeyMissing` 或成功幂等，Key 不存在返回 `KeyMissing` 提示已不存在 → AC-009, AC-023, AC-033 |
| `Task<RedisListPage> GetListPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct)` | `LLEN` + `LRANGE offset offset+count-1`（`offset<0` 抛参数异常，若 `offset>=LLEN` 返回空页） | Key 不存在抛/转为空元数据由上层检查（先查 `TYPE` 一并返回或先 `GetKeyMetaAsync`） → AC-010 |
| `Task<RedisWriteResult> SetListAtAsync(int db, byte[] key, long index, byte[] value, CancellationToken ct)` | `LSET`（先由 Lua 检查类型与 `0<=index<LLEN`） | 越界返回 `InvalidArgument`（提示“下标超出列表长度”） → AC-010, AC-024 |
| `Task<RedisWriteResult> InsertListAtAsync(int db, byte[] key, long index, byte[] value, bool append, CancellationToken ct)` | `append` 用 `RPUSH`；按位置插入用**原子 Lua 平移插入**（见 5.3），插入合法范围 `0<=index<=LLEN` | 下标越界返回 `InvalidArgument`；Key 不存在/类型不符按 `KeyMissing`/`WrongType` 返回 → AC-010 |
| `Task<RedisWriteResult> RemoveListAtAsync(int db, byte[] key, long index, CancellationToken ct)` | **原子 Lua 平移填补 + RPOP**（见 5.3），下标范围 `0<=index<LLEN` | 保序、无重复值误删、无标记碰撞；越界返回 `InvalidArgument` → AC-010, AC-033 |
| `Task<RedisSetPage> ScanSetAsync(int db, byte[] key, string cursor, int count, CancellationToken ct)` | `SSCAN cursor COUNT 200` 循环分页 | 游标分页 → AC-011 |
| `Task<RedisWriteResult> AddSetMemberAsync(int db, byte[] key, byte[] member, bool onlyNew, CancellationToken ct)` | `SADD`（`onlyNew` 时脚本检查 `SISMEMBER`） | 已存在时按提示处理不重复新增 → AC-011 |
| `Task<RedisWriteResult> RemoveSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct)` | Lua 检查存在与类型后 `SREM` | Key 不存在返回 `KeyMissing` → AC-011, AC-023, AC-033 |
| `Task<RedisZSetPage> GetZSetPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct)` | `ZCARD` + `ZRANGE offset offset+count-1 WITHSCORES` | 按 score 升序分页 → AC-011 |
| `Task<RedisWriteResult> UpsertZSetMemberAsync(int db, byte[] key, byte[] member, double score, bool onlyNew, CancellationToken ct)` | `ZADD`（`onlyNew` 用 `NX` 选项：`ZADD key NX score member`） | `onlyNew` 且已存在返回 `KeyAlreadyExists` → AC-011 |
| `Task<RedisWriteResult> RemoveZSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct)` | `ZREM`（外层包存在/类型检查 Lua） | Key 不存在返回 `KeyMissing` → AC-011, AC-023 |
| `Task<RedisKeyMeta> GetKeyTypeAndTtlAsync(...)` | 内部复用 `GetKeyMetaAsync` 组合判断 | 用于写前错误结果中携带最新类型 `CurrentMeta` |
| `Task<bool> CreateKeyAtomicAsync(int db, RedisKeyKind kind, byte[] key, byte[]? stringValue, IReadOnlyList<KeyValuePair<byte[],byte[]>>? hashFields, IReadOnlyList<byte[]>? listItems, IReadOnlyList<byte[]>? setMembers, IReadOnlyList<KeyValuePair<byte[],double>>? zItems, int? ttlSeconds, CancellationToken ct)` | **单条 Lua 脚本原子执行**：开头 `if redis.call('EXISTS',KEYS[1])==1 then return 0 end`，随后按类型写入初始值（String 空字节、Hash/List/Set/ZSet 非空初始集合或空骨架时先写占位并在返回成功后立即 `DEL` 占位? 注意 Redis 不允许空集合 Key 存在：新建空集合用 Lua 先写占位元素 -> 立即 `HDEL/SREM/LREM` 删掉占位会导致 Key 被删！解决：新建对话框对 Hash/List/Set/ZSet **要求至少填写 1 个初始成员/字段/元素**（UI 明确提示“初始内容不能为空，如需空占位可建 String”，String 允许空字符串）→ 写入后若 `ttlSeconds` 有值则 `EXPIRE`） | 返回 `true` 创建成功；返回 `false` 表示同名 Key 已存在（上层提示“该 Key 已存在”且不覆盖） → AC-015, AC-029 |
| `Task<RedisWriteResult> RenameKeyAsync(int db, byte[] oldKey, byte[] newKey, bool overwrite, CancellationToken ct)` | 先 `TYPE oldKey` 不存在返回 `KeyMissing`；新旧字节完全相同返回参数错误；`overwrite=false` 用 `RENAMENX`（0 返回 `KeyAlreadyExists`），`true` 用 `RENAME` | `RENAME` 在 Redis 中原生保留原 TTL → AC-014, AC-033 |
| `Task<RedisWriteResult> DeleteKeyAsync(int db, byte[] key, CancellationToken ct)` | `UNLINK`（非阻塞释放内存），不支持时回退 `DEL` | 返回 0（本就不存在）也视为 `KeyMissing`，提示“该 Key 已不存在或已被删除” → AC-014, AC-023, AC-033 |
| `Task<bool> SetExpiryAsync(int db, byte[] key, RedisExpiryMode mode, int seconds, CancellationToken ct)` | `Persist` 调 `PERSIST`；`ExpireAfter` 先校验 `seconds>=1`（否则直接抛 `ArgumentException` 不发命令）调 `EXPIRE key seconds`；`KeepExisting` 不执行命令直接返回存在性 | 返回 `bool` 表示 Key 是否存在；`false` 时界面提示“该 Key 已不存在” → AC-013, AC-023, AC-029 |

### 4.2 命令行独占会话接口 `IRedisConsoleSession : IAsyncDisposable`

**实现**：持有专属 `ConnectionMultiplexer`（与浏览共享池完全分开）和专属物理连接，配置 `DefaultDatabase = initialDb` 初始化；暴露：
- `int CurrentDatabase { get; }` — 当前所在逻辑库号（初始取 `ConnectionProfile.Database` 解析值，默认 0）。
- `Task<RedisCommandReply> ExecuteAsync(IReadOnlyList<byte[]> args, CancellationToken ct)`：
  - 内部串行由上层 `SemaphoreSlim` 保证顺序；使用 `IDatabase.ExecuteAsync(command, argsSkipFirst)` 向服务器发送。
  - **`SELECT` 处理**：直接在该独占会话上执行 `SELECT n`（独占连接不会串到其他会话），服务器成功返回后把内部 `_currentDb` 更新为 `n`，随后通过 `GetDatabase(_currentDb)` 更新后续底层库绑定引用，返回服务器回复（`OK`）。若 `SELECT` 失败（如库号越界服务器报错），`_currentDb` 不变，返回 Error 回复 → AC-019。
  - 返回回复映射：`RedisResultType.SimpleString` 与 `BulkString` 映射 `Text`（二进制内容按 5.2 安全转文本并附 HEX 提示）、`Integer` 映射 `Integer`、`Nil` 映射 `Nil`（显示为“空（nil）”）、`MultiBulk` 递归映射 `Array`、`Error` 映射 `Error` → AC-016。
- `Task ReconnectToCurrentDatabaseAsync(CancellationToken ct)` — 取消长耗时命令后调用：Dispose 旧 `ConnectionMultiplexer`，用原连接配置新建专属多路复用器并 `GetDatabase(CurrentDatabase).PingAsync()` 确认连通（`GetDatabase(db)` 自动绑定目标库），保持 `CurrentDatabase` 不变 → AC-030。

### 4.3 工厂与会话生命周期契约 `IRedisSessionFactory`

```csharp
public interface IRedisSessionFactory
{
    IRedisSession GetSharedSession(ConnectionProfile profile);            // 按 profile.Id 复用缓存（加锁/单飞创建）
    IRedisConsoleSession CreateConsoleSession(ConnectionProfile profile); // 每次返回新实例，归调用标签独占
    void ReleaseConnection(Guid profileId);                                // 断开/删除/修改连接时释放共享会话
    Task CloseAllAsync();                                                  // 主窗口关闭时统一释放
}
```

**StackExchange 配置要点**（`RedisSessionFactory` 内构造 `ConfigurationOptions`） → AC-002, AC-021, AC-036：
- `EndPoints.Add(host, port)`（SSH 开启时指向本地转发端口 `127.0.0.1:boundPort`）；`ConnectTimeout`/`AsyncTimeout` 取 `Timeout` 秒（`AsyncTimeout` 建议取 `max(Timeout, 15)` 秒，给大结果留余地）；`ConnectRetry = 2`；`KeepAlive = 60` 秒。
- 认证：`Password = profile.Password`；`User = string.IsNullOrWhiteSpace(profile.Username) ? null : profile.Username`（仅密码时不传用户名以兼容 Redis 5 及仅 requirepass 实例）。
- 协议版本：显式 `Protocol = RedisProtocol.Resp2`（配置字符串 `protocol=2`），避免不同服务器默认 RESP2/RESP3 差异造成回复结构漂移。
- SSL：`Ssl = profile.Ssl`；当 `Ssl` 为 `true` 时**必须设置 `SslHost = profile.Host`（原始 Redis 主机名）**，这样经 SSH 转发到 `127.0.0.1` 时 TLS 证书 CN/SAN 与 SNI 仍按真实域名验证，保持与现有关系型 `VerifyFull` 一致的严格安全级别。
- SSH 隧道：复用抽取的 `SshTunnel`（与 `SshDbProvider` 相同的 SHA256 主机指纹校验与私钥/密码认证规则），会话持有 `SshTunnel` 租约，释放会话时一并关闭本地转发端口与 `SshClient`。

### 4.4 异常约定（不在接口层吞错）

- 参数错误（TTL `<=0`、页大小越界、命令引号未闭合）：抛 `ArgumentException`（中文原因），ViewModel 捕获后原样展示提示且不访问服务器 → AC-017, AC-029。
- 服务器连接/认证失败：驱动原始异常向上抛，ViewModel/测试统一以“连接失败：”或“操作失败：”中文前缀 + 原始 `ex.Message` 展示（符合 README 现有约定） → AC-021。
- 服务器单条命令返回错误（如语法错、WRONGTYPE、未知命令）：命令行场景映射为 `RedisReplyKind.Error` 返回，由展示层用 `DangerBrush` 红色显示原文本，不中断多行批次 → AC-031。

---

## 5. 核心逻辑

### 5.1 浏览标签扫描、筛选、分组与代次防迟到 → AC-004, AC-005, AC-006, AC-007, AC-028

**触发条件**：打开 `Key 浏览 · dbN` 标签、点击加载更多、修改匹配串回车、改变类型筛选、切换分隔符分组开关。

**处理规则**：
1. 打开标签时创建 `RedisBrowserState`：`Pattern="*"`、`TypeFilter=null`、`GroupByDelimiter=true`、`ScanCursor="0"`，立即触发一次加载（非全局 Busy，设置 `state.Loading=true` 并显示加载状态）。
2. **重置条件加载**：`Pattern` 或 `TypeFilter` 变化并确认时，递增 `state.Version`、取消旧请求，将 `ScanCursor` 重置为 `"0"`、清空 `Keys`，调用 `ScanKeysAsync` 拉取第一页（最多 `100` 个 Key，底层循环上限 32 批）。
3. **加载更多**：保持 `Pattern`、`TypeFilter` 与当前 `ScanCursor` 调用 `ScanKeysAsync`；成功返回后按 `KeyBytes` 去重追加到 `Keys` 末尾，更新 `ScanCursor` 和 `HasMore`，数量提示显示“已加载 N 个 Key，`HasMore ? "还有更多可继续加载" : "已扫描至末尾"`”。绝不自动连续循环加载到 `HasMore=false`。
4. **迟到响应丢弃**：仅当响应完成时的 `Version` 等于当前 `state.Version` 且该标签仍为打开状态时，才把结果写入 `state` 并刷新界面（与现有 `TableCatalog` 的 `entry.Version` 机制一致）。
5. **分组规则（关键确定性定义）**：开启分组时，仅对**当前已加载到列表中的 Key** 按第一个 `:` 之前的前缀聚合（不含 `:` 的 Key 归入“未分组”平铺段或以其完整名为叶节点——定义为直接平铺显示为叶节点）；分组标题显示“前缀 (已加载条数)”，点击展开显示组内已加载 Key。后续“加载更多”的新 Key 自动合并进对应分组（不额外占行）；切换分组开关不重查服务器，只重排本地已加载 `Keys` → AC-007。
6. 选中某个 Key 时，递增 `state.Version`（使旧 Key 的内容加载失效），先调用 `GetKeyMetaAsync`：
   - `Meta == null`：显示“该 Key 已不存在或已过期”空态 → AC-023。
   - `Kind` 为五种基础类型之一：加载对应首页数据（Hash 默认 `fieldPattern="*"` 每页 100；List/Set/ZSet 按各自分页读第一页；String 读取完整字节）并设置 `EditText`/`OriginalText`。
   - `Kind` 为 `Stream` 或 `Other`：详情区显示说明卡“该类型（显示 `RawTypeName`）暂不支持可视化编辑”与按钮“在命令行中查看”，点击后打开该连接的命令行标签并在输入框预填 `TYPE <转义后的key>`（不自动执行，由用户确认执行） → AC-025。

### 5.2 二进制编解码、值预览与 String TTL 保留 → AC-008, AC-012, AC-026, AC-027

**文本/二进制判定**（`RedisValueCodec` 纯函数）：
- 严格 UTF-8 解码（`new UTF8Encoding(encoderShouldEmitUTF8Identifier:false, throwOnInvalidBytes:true).GetString(bytes)`），同时检查不含 `0x00` NUL 字节（含 NUL 的字节流统一按二进制处理）：
  - 通过 → `IsBinary=false`，文本内容即解码字符串；
  - 未通过 → `IsBinary=true`，`SafeDisplayText` 对非可打印字节用 `\xHH` 大写十六进制转义拼接（普通 ASCII 可打印字符保留原样），界面顶部显示黄色/琥珀色提示“包含二进制字节，文本显示已做转义；HEX 模式可查看原始字节”。
- `HexText`：连续大写 HEX 字符串（如 `48656C6C6F`），只读展示；`0` 字节显示为空串并标注“空字节序列” → AC-026。

**预览模式与脏标记隔离** → AC-027：
- 三种查看模式 `Text` / `JsonPreview` / `Hex` 作用于**展示文本框**：
  - `Hex`：展示文本框 `IsReadOnly=true`，内容恒由原始字节（若用户已编辑未保存文本则先提示或按已保存原始字节展示，定义为按**原始载入字节**展示并注明“HEX 预览基于已保存原值”，切回文本模式恢复 `EditText`）。
  - `JsonPreview`：尝试 `JsonDocument.Parse(text)` 后 `JsonSerializer.WriteAsync/Serialize`（`WriteIndented=true`）格式化到只读预览框（`IsReadOnly=true`）。若解析抛 `JsonException`：预览区上方显示“当前值不是有效的 JSON”，并回退显示原文本（仍只读直到切回文本）。**编辑器原始 `EditText` 不因预览改变**，保存按钮只在 `Text` 模式可点（HEX/JSON 预览均只读）。
  - `Text`：可编辑（二进制值编辑时保存前弹一次确认“当前值含二进制字节，按文本保存将以 UTF-8 编码覆盖原字节，是否继续？”），`IsAuxDirty = !EditText.Equals(OriginalText, StringComparison.Ordinal)`。
  - 因此单纯切换查看模式永远不改 `EditText`、不触发 `IsAuxDirty=true`，也不会把格式化缩进写回 Redis。

**String 保存保留 TTL** → AC-012：
- 用户未改 TTL 输入时（默认状态）：调用 `SetStringAsync(..., RedisExpiryMode.KeepExisting, ..., onlyIfExists:true)`，底层用 `SET key value KEEPTTL`（Lua 包裹 `EXISTS` 检查保证外部删键后不复活），原 TTL 保持不变；原 Key 原本就是永久时 `KEEPTTL` 同样保持永久。
- 若用户在详情里输入了 TTL 秒数并应用：先 `SetExpiryAsync`（若与写值同点提交则通过 Lua 一次完成 `SET` + `EXPIRE` 原子执行；TTL 单独应用按钮只改 TTL 不改值）。点击“设为永久”调用 `SetExpiryAsync(..., Persist, ...)`（`PERSIST` 不改值内容）。
- 保存成功后将服务器返回的最新 `TTL` 刷新到有效期显示，`OriginalText=EditText`，`IsAuxDirty=false`。若返回 `KeyMissing` 显示“该 Key 已不存在”并清空详情编辑区 → AC-023。

### 5.3 List 绝对下标原子插入与删除（Lua） → AC-010, AC-033

**为什么不用常见 `LSET` 哨兵值 + `LREM`**：如果列表里恰好有重复值，哨兵法在并发下或极端数据下可能误删别的元素；`LINSERT pivot` 遇到重复 pivot 也会插错位置。这里用 Lua 在服务器端一次原子完成按绝对下标的移动，无标记碰撞、不改其他元素相对顺序，兼容所有 Redis 版本。

**按位置插入（非尾部）伪 Lua**：
```lua
-- KEYS[1]=key, ARGV[1]=目标下标 index(0-based 字符串), ARGV[2]=待插入字节值
if redis.call('EXISTS', KEYS[1]) == 0 then return -1 end
if redis.call('TYPE', KEYS[1])['ok'] ~= 'list' then return -2 end
local len = redis.call('LLEN', KEYS[1])
local idx = tonumber(ARGV[1])
if idx < 0 or idx > len then return -3 end
if idx == len then
    redis.call('RPUSH', KEYS[1], ARGV[2])
else
    -- 从末尾往目标位置逐个后移一格，腾出 idx 空位（保序、O(N) 服务端内存操作）
    for i = len - 1, idx, -1 do
        redis.call('LSET', KEYS[1], i + 1, redis.call('LINDEX', KEYS[1], i))
    end
    redis.call('LSET', KEYS[1], idx, ARGV[2])
end
return 1
```

**按位置删除伪 Lua**：
```lua
if redis.call('EXISTS', KEYS[1]) == 0 then return -1 end
if redis.call('TYPE', KEYS[1])['ok'] ~= 'list' then return -2 end
local len = redis.call('LLEN', KEYS[1])
local idx = tonumber(ARGV[1])
if idx < 0 or idx >= len then return -3 end
for i = idx, len - 2 do
    redis.call('LSET', KEYS[1], i, redis.call('LINDEX', KEYS[1], i + 1))
end
redis.call('RPOP', KEYS[1])
return 1
```

- 返回值 `-1` → `KeyMissing`（提示 Key 不存在，不复活）；`-2` → `WrongType`（重读最新类型展示）；`-3` → `InvalidArgument`（提示“下标超出列表有效范围”）。
- 删除前 UI 弹确认显示“将删除下标 X 的元素，后续元素下标前移”。插入/删除成功后以当前 `offset` 刷新当前页（若删后当前页为空且页码 >0 则退一页） → AC-010, AC-033。

### 5.4 命令行解析、多行切分、危险确认与脱敏 → AC-016～AC-019, AC-031, AC-034, AC-035

全部放在无 UI 依赖的 `Services/RedisCommandParser.cs` 纯静态类中（直接离线单测）。

1. **单行参数解析 `ParseLine(string line) -> IReadOnlyList<string>`**（对齐 Redis CLI `sdssplitargs` 常用规则）：
   - 忽略首尾空白；空白（空格/Tab）分隔裸参数。
   - 双引号 `"..."`：内部支持转义 `\"` → `"`、`\\` → `\`、`\n` → 换行、`\r` → 回车、`\t` → Tab、`\xHH` → 两位十六进制字节（用 Latin1 字节映射后统一转 UTF-8/字节序列，非 ASCII 十六进制字节允许）；其他 `\c` 按 `c` 字面处理。
   - 单引号 `'...'`：内部只识别 `\\'` → `'` 和 `\\\\` → `\\`，其余反斜杠按字面保留。
   - 引号开始后必须由同类引号闭合，闭合后紧跟非空白字符（如 `"abc"def`）或行末未闭合引号 → 抛 `ArgumentException("引号未正确闭合或引号后缺少空格，请检查命令格式")`。
   - 空引号 `""` / `''` 生成空字符串参数 → AC-017。
   - 参数编码：ViewModel 把每个解析出的 `string` 参数用 UTF-8 编码为 `byte[]` 传给会话；对 `\xHH` 产生的原始字节（如 `\xff`）在解析器内部用 `List<byte>` 直接收集字节，因此接口内部解析函数可直接暴露 `IReadOnlyList<byte[]>`（`ParseBytes(string line)`）以完整支持二进制参数！展示回显文本用对应的可读文本表示。
2. **多行切分 `SplitCommands(string text) -> IReadOnlyList<string>`**：
   - 逐字符扫描并维护 `inSingle`、`inDouble`、`escaped` 状态（双引号内 `\` 转义下一字符，单引号内同样跳过转义）。
   - 只有在**不在任何引号内**时遇到 `\n`（或 `\r\n`）才切分为一条命令；去掉首尾空白后为空的行直接忽略。
   - 文本结束仍有引号未闭合 → 抛引号错误（整批不发送）。 → AC-018。
3. **危险命令识别 `IsDangerous(IReadOnlyList<byte[]> args, out string reason)`**：
   - 命令名取 `args[0]` 转 ASCII 大写：
     - `FLUSHALL` / `FLUSHDB` → 原因“清空数据库命令会删除该实例/当前库全部数据，且不可撤销”；
     - `SHUTDOWN` → 原因“关闭服务器命令会导致 Redis 服务停止”；
     - `KEYS` → 原因“KEYS 会全量扫描并阻塞 Redis 主线程，大库建议使用浏览页分批扫描或 SCAN”。
   - 仅这 4 个命令名弹二次确认（大小写不敏感，含前缀参数判断只看命令名本身）；多行执行前先扫描全部解析好的命令，汇总弹**一次**确认框列出将执行的危险命令（脱敏后），用户确认后整批执行、取消则一条也不执行 → AC-034。普通 `DEL`、`GET`、`HGETALL` 等不弹确认。
4. **脱敏 `MaskSecrets(IReadOnlyList<byte[]> args) -> string`** → AC-035：
   - 若命令名为 `AUTH`：回显字符串恒为 `AUTH ****`（若存在用户名参数显示 `AUTH <用户名> ****` 会暴露用户名但安全；为严格满足示例与简单一致，统一 `AUTH` 后所有参数替换为 `****`，如 `AUTH ****`）。
   - 其他命令（如 `HELLO 3 AUTH user pass` 或 `MIGRATE ... AUTH pass`）：扫描参数中任何等于 `AUTH`（忽略大小写）的令牌，将其后紧跟的 1～2 个参数替换为 `****`（若后续还有非关键字参数，简单处理为紧随其后的 2 个令牌若在边界内且后续命令不是关键字则一并掩码；最稳妥实现：紧随 `AUTH` 的下一个参数必掩码，若下下个参数存在且 `AUTH` 出现在前 3 个参数内（HELLO AUTH 双参数场景）也一并掩码）。
   - 脱敏后的字符串用于：结果区回显、历史记录列表、`_vm.Log(...)` 写入（日志持久化前已脱敏）。
5. **结果格式化 `FormatReply(RedisCommandReply reply)`** → AC-016, AC-031：
   - `Text`：直接显示文本（过长结果>64KB 时完整文本可滚动查看，文本框支持换行与横向滚动切换）。
   - `Integer`：显示十进制整数（如 `1`）。
   - `Nil`：显示 `(nil)  // 空或键不存在`（满足界面友好中文标注且保留标准 nil 字样 → 展示为“空（nil）”，UI 直接显示文本“空（nil）”）。
   - `Array`：递归格式化并给每个元素加缩进与序号 `1) ...`、`   1) ...`；空数组显示“（空数组）”。
   - `Error`：结果项标记为错误并整体用 `DangerBrush` 显示服务器原始错误消息（前缀“错误：”）。
   - 每条结果项显示：序号（如 `#1`）、脱敏命令文本、耗时（`xxx ms`，使用 `Stopwatch` 计量客户端往返时间），多行批次标题显示“共 N 条 · 成功 X · 失败 Y”。

### 5.5 外部变更保护（防复活残缺键）与类型自动恢复 → AC-023, AC-024, AC-025, AC-033

- **所有针对已存在集合/字符串的修改接口**（除 `onlyNew` 新建语义外）都在写入前由 Lua 原子检查 `EXISTS` 与 `TYPE`：
  - `EXISTS == 0` → `KeyMissing`：ViewModel 提示“该 Key 已不存在（可能已过期或被外部删除）”，清除当前选中详情与脏标记，并触发一次列表静默刷新移除该 Key（若用户未勾选刷新失败不影响提示）。
  - `TYPE != 期望类型` → `WrongType` 并附带调用 `GetKeyMetaAsync` 读取的最新 `CurrentMeta`：ViewModel 提示“键类型已变更为 <新类型>，已为你重新加载”，清空旧类型编辑器草稿与 `IsAuxDirty`，按 `CurrentMeta.Kind` 自动加载新类型首页展示。
- 写接口绝不在 `KeyMissing` 时降级执行普通 `HSET`/`SET`（普通写命令在 Redis 中会自动创建缺失 Key，这正是必须避免的复活残缺键行为）。
- 新建/重命名冲突：`CreateKeyAtomicAsync` 原子存在检查返回 `false`、`RenameKeyAsync(overwrite:false)` 返回 `KeyAlreadyExists` 时，界面提示“目标 Key 名称已存在，未做任何修改”；用户在重命名确认框明确勾选/确认“覆盖已存在的同名 Key”后才调用 `overwrite=true` 的 `RENAME`（且同样检查源 Key 存在） → AC-015, AC-033。

### 5.6 未保存草稿与三选一确认 → AC-020

- 草稿脏状态实时同步到 `QueryTab.IsAuxDirty`（驱动标签标题 `•`）。
- `DialogUi.cs` 新增静态方法 `Task<DraftChoice> ConfirmDraftAsync(Window owner, string itemName)`，返回枚举 `DraftChoice { Save, Discard, Cancel }`，对话框显示三个中文按钮“保存”“放弃修改”“取消”（“放弃修改”使用现有 `Danger` 样式）。
- **切 Key 拦截（`RedisBrowserPanel` 内）**：列表选中项即将变化时若 `state.IsAuxDirty`，异步弹 `ConfirmDraftAsync`：
  - `Save`：执行当前类型保存（失败则中止切换并保持原选中）；成功后应用新选中。
  - `Discard`：还原编辑器内容，应用新选中并加载新 Key。
  - `Cancel`：通过 `_revertingSelection` 守卫把列表 `SelectedItem` 还原为原 Key（不重复触发弹窗）。
- **切标签 / 关标签 / 关窗口拦截**：在 `ChangeTab`、`CloseTabAsync`、`PrepareCloseAsync` 中，针对当前显示的 Redis 标签脏草稿调用同一 `ConfirmDraftAsync`（替代二选一 Confirm）；`CloseOtherTabs`/`CloseAllTabs` 若包含带 `IsAuxDirty` 的 Redis 标签先逐次/汇总确认后选择保存或放弃（保存需逐个执行成功才继续，失败则中止关闭）。关闭标签时同时调用 `ReleaseRedisBrowserState(tab)` 与 `DisposeConsoleSession(tab)` 释放资源 → AC-020, AC-036。

### 5.7 树集成、菜单收敛与连接切换守卫 → AC-002, AC-003, AC-004, AC-021, AC-032

- **连接右键菜单（`node.IsConnection && node.Profile.Kind == Redis`）**：只显示 Redis 适用的项——打开/关闭连接（按 `_vm.IsOpen`）、编辑连接、新建连接、删除连接、复制连接、重载（重新加载逻辑库列表）、颜色、分组、连接信息、刷新；**不显示**“新建数据库”“新建查询（SQL）”“命令列界面（SQL 工具）”“运行 SQL 文件”“转储 SQL 文件”。改为提供“新建命令行”项。
- **逻辑库节点**：在 `ExpandAsync` 之外由 Redis 专属分支生成：当 Redis 连接被打开/展开时，调用 `GetDatabaseCountAsync` 读取库数 `N`（回退 16），创建 `ObjectNode`：`Kind = ObjectNodeKind.Database`（复用树形图标与分组样式，加类名 `redisDb` 或在标签上区分）、`Label = $"db{i}"`、`Database = i.ToString()`（存纯数字库号便于解析，显示 `Label` 为 `dbN`）、`Loaded = true`、不添加 SQL 分类子节点。节点 `IsOpen` 不作为 Redis 开关数据库语义使用（Redis 逻辑库没有开关概念，点击即进入浏览）。
  - 为防止 `MainWindow.axaml` 现有数据库右键首项把 Redis 逻辑库显示成“打开数据库/关闭数据库”：在 `BuildTreeContextMenu` 开头增加 `if(node.Profile.Kind == DatabaseKind.Redis)` 独立分支并 `return`：
    - 逻辑库节点右键：“打开 Key 浏览”（默认加粗/首项）、“新建 Key”、“新建命令行（当前库）”、分隔线、“刷新逻辑库列表”、“复制库编号”。
    - 双击 / Enter（`OpenSelected` / `ObjectTreeKeys` 在开头分流 `if(node.Profile.Kind == DatabaseKind.Redis)`）：确保连接已打开（未打开则先 `ConnectRedisAsync`），然后打开该库 `Key 浏览 · dbN` 标签并 `SELECT`? 不需要切全局 SQL 数据库（绝不调用 `_vm.SelectDatabase`） → AC-003, AC-004, AC-032。
- **顶部 SQL 连接下拉守卫**：非 SQL 用户在下拉里手动选到一个 Redis 连接时，若当前标签不是 Redis 标签，不修改当前 SQL 标签的 `Connection`，直接为该 Redis 连接打开默认逻辑库的 `Key 浏览` 标签（并把 `_vm.Connection` 指向该连接以便标签上下文一致）；SQL 标签执行 `Run` 时若 `Tab.Connection.Kind == Redis` 直接拒绝并提示“Redis 连接请使用命令行标签执行命令”。 → AC-032。
- **心跳与断开**：`MainViewModel.HeartbeatAsync` 对 `Connection.Kind == Redis` 分支调用共享会话 `TestAsync`（底层 `PING`），复用现有 `_connected`/`_disconnected` 集合与 `Connected`/`Disconnect` 状态点变色逻辑；`Disconnect` 中对 Redis 连接调用 `_redisFactory.ReleaseConnection(profile.Id)`（同时关闭该连接已打开的所有命令行独占会话：追踪 `profile.Id -> HashSet<IRedisConsoleSession>` 一并 Dispose，并在打开的标签上标记连接已断开，用户再次执行命令时提示重连）。
- **离线测试替身**：`FakeRedisSessionFactory`（仅在 `tests/DbMink.Checks`）实现 `IRedisSessionFactory`、`IRedisSession`、`IRedisConsoleSession`：内部用字典模拟 5 种类型与 TTL（支持虚拟时钟 `AdvanceTime(seconds)` 测试过期变 `-2`/`null`）、模拟 `SCAN` 非零游标分页与批次循环上限、`databases` 数量可配且可模拟 `CONFIG GET` 被拒回退 16、模拟 `WRONGTYPE`、Key 外部删除、网络延迟与永不完成任务的取消令牌，以便所有 37 条 AC 无需 Redis 服务端即可离线验证。

---

## 6. 现有代码改动

| 模块 / 文件 | 改动内容 | 原因 | 对应 AC |
|-------------|---------|------|---------|
| `src/DbMink/DbMink.csproj` | 添加 `<PackageReference Include="StackExchange.Redis" Version="2.13.26" />` | 官方主推客户端接入 Redis 协议 | AC-001～AC-019 |
| `src/DbMink/Models/Models.cs` | `DatabaseKind` 末尾加 `Redis`；扩展显式分支补 `Redis`；新增 `SqlKinds`；`QueryTab` 加 `IsRedisBrowserTab`、`IsRedisConsoleTab`、`RedisDbIndex`、`IsAuxDirty` 并更新 `IsTableTab`/`IsQueryTab`/`DisplayTitle` | 保持旧枚举数值不变、徽标颜色名称独立、接入真标签体系与脏标记 | AC-001, AC-004, AC-020, AC-032, AC-037 |
| `src/DbMink/Providers/IDbProvider.cs` | `DbProviderFactory.Create`/`CreateDirect` 对 `DatabaseKind.Redis` 抛 `NotSupportedException("Redis 使用键值会话接口，不走 SQL Provider。")` | 防止现有 SQL 遍历或误路由到 SQL Provider | AC-003, AC-032 |
| `src/DbMink/Providers/SshTunnel.cs`（新增）、`SshDbProvider.cs`（改内部委托） | 抽取 `SshClient`/`ForwardedPortLocal`/SHA256 指纹验证为共享隧道组件；`SshDbProvider.Fingerprint` 保留为转发静态方法 | Redis 与 SQL 复用同一套指纹安全校验，避免复制安全代码 | AC-002, AC-021 |
| `src/DbMink/ViewModels/MainViewModel.cs` | 构造函数新增可选参数 `IRedisSessionFactory? redisSessionFactory = null`（默认 `RedisSessionFactory.SharedInstance`）；`Disconnect`、`SaveProfileAsync(replace)`、`DeleteProfileAsync` 调 `_redisFactory.ReleaseConnection`；`HeartbeatAsync` 加 Redis `PING` 分支；主窗口关闭时调用 `CloseAllAsync()` | 支持测试注入工厂、连接生命周期释放连接、心跳保活 | AC-002, AC-021, AC-030 |
| `src/DbMink/ViewModels/MainViewModel.Databases.cs` / `.cs` 其他 `Kind switch` | 排查 `_ =>` 默认分支确保 SQL 专用分支不会被 Redis 走到（Redis 走独立 partial 分支） | 防止 Redis 落入 SQL Server/TDengine 兜底逻辑 | AC-001, AC-032 |
| `src/DbMink/Services/SqlVocabulary.cs`、`SqlHighlighting.cs` | 静态词表 `Catalog` 会因 `Enum.GetValues` 自动为 Redis 建兜底项，无需改结构但补断言不会抛异常；Redis 命令行不使用 SQL 高亮器 | 防止静态字典初始化崩溃或 Redis 命令被按 SQL 关键字高亮 | AC-016, AC-037 |
| `src/DbMink/Views/ConnectionDialog.cs` | `_kind.SelectionChanged` 显式分支补 `DatabaseKind.Redis => 6379`、`TDengine => 6041`；用户名默认只在非 Redis 时重置 `root`；新增按 `Kind` 显隐字段方法：Redis 时把“数据库类型”下方用户名标签显示为“ACL 用户名（可留空）”、默认数据库标签显示为“默认逻辑库编号”、隐藏 Windows 认证/RSA 公钥/连接池上下限/TDengine 时区；`Read()` 对 Redis 校验默认库号为 0～255 整数并规范为字符串 | 连接表单与参数校验符合 Redis 语义 | AC-001, AC-002, AC-021 |
| `src/DbMink/Views/MainWindow.axaml` | 新增 `IconRedisKey`（键形或 `R` 图标复用徽标）、`RedisBrowserPanel`、`RedisConsolePanel` 两个工作区覆盖面板（放在 `TableStructurePanel` 同级位置）；类型下拉新增项图标支持 `IsConnection` 已有徽标自动显示 `R` | 承载两个新工作区面板并复用现有标签样式 | AC-004, AC-016, AC-032, AC-037 |
| `src/DbMink/Views/MainWindow.Layout.cs` | `ShouldShowEditor` 增加 `!tab.IsRedisBrowserTab && !tab.IsRedisConsoleTab`；`UpdateWorkspaceState` 计算 `redisBrowser`/`redisConsole` 并控制 `ConnectionBar`、`ResultsPane`、`TableCatalogPanel`、`TableStructurePanel`、两个 Redis 面板互斥显示 | 保证 Redis 标签只显示对应工作区，不露出 SQL 编辑器/表格 | AC-004, AC-032 |
| `src/DbMink/Views/MainWindow.Workbench.cs`、`Editing.cs`、`MenuActions.cs` | `UpdatePageActions`、`UpdatePosition`、`UpdateEditControls` 将 Redis 标签视为非 SQL 页（禁用 `QueryActions`/`TableActions`/SQL 执行保存格式化按钮）；`UpdateMenuState` 的 `page` 排除 Redis 标签，`CreateDatabase`/`CreateTable`/`DesignCurrentTable`/`DatabaseTools` 对 Redis 上下文禁用 | 屏蔽 SQL 专属菜单与工具栏入口 | AC-032 |
| `src/DbMink/Views/MainWindow.axaml.cs` | `OpenSelected`、`DoubleTapNode`、`ObjectTreeKeys` 分流 Redis 连接/库节点到 Redis 打开逻辑；`ChangeTab` 加 Redis 草稿三选一拦截（带选中回退守卫）；`CloseTabAsync` 等纳入 `IsAuxDirty` 检查与释放 Redis 会话；`ChangeConnection` 加 Redis 连接守卫；关闭窗口释放工厂 | 树交互、标签生命周期与 SQL 隔离 | AC-003, AC-004, AC-020, AC-032 |
| `src/DbMink/Views/MainWindow.ContextMenu.cs`、`ContextActions.cs` | `BuildTreeContextMenu` 顶部对 `node.Profile.Kind == DatabaseKind.Redis` 走独立菜单分支（连接菜单 / 逻辑库菜单）；`ShowConnectionInfoAsync` 对 Redis 显示逻辑库数而非 SQL 默认库文本（`Database` 字段转 `dbN`） | 防止 Redis 节点出现“新建 SQL 数据库/转储/设计表”等无关菜单 | AC-002, AC-003, AC-004, AC-032 |
| `src/DbMink/Views/DialogUi.cs` | 新增 `DraftChoice` 枚举与 `ConfirmDraftAsync(Window, string)` 三按钮对话框（保存 / 放弃修改 / 取消） | 满足 AC-020 三选一草稿处理，不破坏现有两按钮 `ConfirmAsync` | AC-020 |
| `src/DbMink/Views/MainWindow.Shortcuts.cs` / `ShortcutCatalog.cs` | 为 Redis 命令行补充作用域路由（可选快捷键：命令行执行 `Ctrl+R` 或 `F5`? 统一沿用现有 `query.execute` `Ctrl+R`：在 Redis 命令行标签按下时执行命令行输入而非 SQL；`query.new` `Ctrl+Q` 在 Redis 上下文下新建 Redis 命令行而非 SQL 查询） | 快捷键行为符合上下文且不污染 SQL | AC-016, AC-018, AC-032 |
| `tests/DbMink.Checks/Program.cs`、`BrowseChecks.cs`、`DatabaseFeatureChecks.cs` | SQL 专属遍历改为 `DatabaseKindExtensions.SqlKinds`（替换 3 处 `Enum.GetValues<DatabaseKind>()` 的 SQL 调用循环）；徽标断言 `Distinct().Count()==4` 改为 `==5`；`Program.cs` 顶部注册 `--redis-live` 参数分支 | 保持既有 SQL 测试语义准确并让 5 种连接徽标独立可辨 | AC-001, AC-037 |
| `docs/用户手册.md`、`docs/架构说明.md` | 新增 Redis 连接、Key 浏览页、TTL 规则、命令行用法、危险命令确认、快捷键上下文说明与分层/接口说明 | 内置手册同源更新（`EmbeddedResource` 自动打包）与架构文档同步 | AC-001～AC-037 |

**新增实现文件汇总**（均遵循现有 partial 与目录职责约定）：
- `src/DbMink/Providers/IRedisSession.cs`（接口、领域模型、枚举、工厂接口）
- `src/DbMink/Providers/RedisSession.cs`（浏览会话 StackExchange 实现与 Lua 脚本常量）
- `src/DbMink/Providers/RedisConsoleSession.cs`（命令行独占会话实现与回复树转换）
- `src/DbMink/Providers/RedisSessionFactory.cs`（多路复用缓存、独占会话创建、统一释放、配置组装）
- `src/DbMink/Providers/SshTunnel.cs`（共享 SSH 隧道组件）
- `src/DbMink/Services/RedisCommandParser.cs`、`src/DbMink/Services/RedisCommandCatalog.cs`、`src/DbMink/Services/RedisValueCodec.cs`
- `src/DbMink/ViewModels/MainViewModel.Redis.cs`
- `src/DbMink/Views/MainWindow.Redis.cs`、`src/DbMink/Views/MainWindow.RedisConsole.cs`
- `tests/DbMink.Checks/FakeRedisSession.cs`、`tests/DbMink.Checks/RedisChecks.cs`、`tests/DbMink.Checks/RedisLiveChecks.cs`（可选 `--redis-live`）

**实库检查安全约定**：`--redis-live` 读取环境变量 `DBMINK_REDIS_HOST`（默认 `127.0.0.1`）、`DBMINK_REDIS_PORT`（默认 `6379`）、`DBMINK_REDIS_USERNAME`、`DBMINK_REDIS_PASSWORD`、`DBMINK_REDIS_DB`（默认 `15`，测试前提示确认）；所有测试 Key 一律带唯一运行前缀 `dbmink-check:<guid>:`，结束与清理时只按这些确切 Key 名执行 `DEL`/`UNLINK`（或记录创建的 Key 集合逐个删除），**绝不执行 `FLUSHDB` 或 `FLUSHALL`**，也不删除任何非本次创建的 Key。

---

## 7. 技术决策

### 7.1 Redis 客户端驱动选型

**背景**：现有驱动都是 ADO.NET SQL 客户端与 taosAdapter HTTP REST，无法连 RESP 协议；需要引入官方生态客户端。NuGet 上 `StackExchange.Redis` 存在 2.13.x 与 3.x 两条稳定线，也存在自研 Socket RESP2 客户端的零依赖选项。

**选项**：
- A：`StackExchange.Redis 2.13.26` — 官方 .NET 文档主推、2.x 长期维护最新稳定版、社区资料与坑点成熟、纯托管支持单文件打包；代价是新增 1 个直接包和 3 个纯托管传递依赖。
- B：`StackExchange.Redis 3.5.0` — 更新的 3.x 大版本；但大版本 API 与行为更新、相对 2.13 存量排障资料较少，对本期单机核心功能无额外必需收益。
- C：自研 Socket + RESP2 客户端 — 零 NuGet 依赖；但连接重试、SSL 证书验证、ACL、超时取消、管道回包对齐都要自行实现和维护，边界风险高。

**结论**：选 **A（`StackExchange.Redis` 固定 `2.13.26`，显式 RESP2）**。（用户已确认）

### 7.2 数据抽象：独立 `IRedisSession` 而非 `IDbProvider`

**背景**：`IDbProvider` 强绑定 SQL 方言（标识符引用、分页 SQL、字段元数据、SQL 分页筛选、DDL 模板），且关系型 Provider 每次操作用完即释放；Redis 需要长会话、二进制安全 Key、类型专属分页游标与命令行独占上下文。

**选项**：
- A：独立 `IRedisSession` + `IRedisSessionFactory` — 接口方法直接表达类型操作与 `RedisWriteResult` 状态，测试替身清晰；代价是新增接口文件，并需要把工厂入口、菜单和 3 处 SQL 遍历测试与 `DatabaseKind` 解耦。
- B：实现 `IDbProvider` — 表面少建接口；但大量 SQL 方法只能抛 `NotSupportedException`，Redis 界面仍需处处绕过 SQL 逻辑。

**结论**：选 **A（独立会话接口）**，仅复用连接外壳（配置/加密/SSH/树容器/标签栏）。（用户已确认）

### 7.3 连接复用与命令行会话隔离：浏览共享 + 命令行每标签独占

**背景**：浏览多标签同时翻 Key 要求高并发与低开销；命令行需要执行原生 `SELECT` 切库和 `MULTI/EXEC` 事务等依赖同一物理连接状态的操作，还要支持长命令取消后继续输入。

**选项**：
- A：**浏览共享多路复用 + 命令行每标签独占会话** — 浏览操作都走 `GetDatabase(dbIndex)` 不裸发 `SELECT`，互不串库；每个命令行标签独占底层会话，在其上真实执行 `SELECT` 并同步 `CurrentDatabase`，事务与 `redis-cli` 一致，取消后直接废弃重建专属连接也不影响其他标签；代价是每个打开的命令行标签占 1 条 TCP 连接。
- B：全部共享一条多路复用连接 — TCP 最省，但 `SELECT` 串库、`MULTI/EXEC` 跨请求拆连、取消后结果流污染都需要复杂模拟或无法保证正确性。
- C：所有页面全部独占连接 — 隔离彻底，但开多个库浏览标签时连接数线性膨胀且失去共享缓存收益。

**结论**：选 **A（浏览共享 + 命令行每标签独占）**。（用户已确认）

### 7.4 命令行输入控件：多行轻量 `TextBox` + 独立 Redis 命令补全，而非 SQL `AvaloniaEdit` 编辑器

**背景**：现有 SQL 编辑器接入了 `SqlHighlighting` 和基于 SQL 词法的 `SqlCompletionContext`（关键字 SELECT/WHERE、表/列补全），直接拿来跑 Redis 命令会把 `GET`/`SET` 语境误判为 SQL、弹出表名补全，且 SQL 高亮词典不认识 Redis 命令。

**选项**：
- A：多行 `TextBox`（`AcceptsReturn=True`，`Enter` 执行、`Shift+Enter` 换行；单行或无选区时 `Up/Down` 翻历史）+ 轻量补全下拉（来自独立 `RedisCommandCatalog` 的命令名与语法摘要提示） — 无 SQL 干扰、体积小、天然支持多行粘贴与选区；补全聚焦命令名而非复杂嵌套参数。
- B：复用 `AvaloniaEdit.TextEditor` 并为 Redis 写专用高亮 XSHD 和补全上下文 — 观感与 SQL 一致但需额外开发维护一套编辑器高亮 XML 与上下文解析器。

**结论**：选 **A（多行 `TextBox` + 独立 `RedisCommandCatalog` 补全列表）**，补全在输入首个命令单词（光标位于首个空白前）时按前缀过滤显示命令名与参数说明（如 `HGETALL key`），执行快捷键与主程序 `Ctrl+R` 对齐。

### 7.5 Redis 操作不进入全局单任务 `Guard`

**背景**：现有 `MainViewModel.Guard` 会设置全局 `Busy=true`，让其他标签的 SQL 查询、翻页按钮全部禁用；Redis Key 浏览页要在标签内频繁点 Key、改字段，命令行还有用户主动停止等待的需求。

**结论**：Redis 浏览与命令行操作**不调用全局 `Guard`**，采用刚在 `TableCatalog` / `Structure` 标签落地的**按标签取消源 + 版本代次（Version）防迟到**模式；但涉及删除/覆盖确认、连接打开关闭、配置保存等低频全局动作仍复用现有确认与 `Guard`。这不改变关系型标签的既有行为。

---

## 8. 安全与性能

**输入校验**：
- TTL 秒数仅允许 `>=1` 的整数（`int.TryParse` 且排除空白/小数/负数/0），设为永久走专用按钮 → AC-029。
- 默认逻辑库编号为 `0`～`255` 整数；新建集合类 Key 至少 1 个初始元素/字段；List 下标由 Lua 校验有效范围。
- 分页 `count` 限制 `1..500`，UI 固定默认 `100`；命令解析先完成语法校验，有引号错误整批拒绝执行。

**敏感数据处理** → AC-035, AC-036：
- `Password`、SSH 密码与口令继续使用现有 AES-256-GCM 字段加密；备份 `PortableWorkspace` 整包口令加密。
- `AUTH` 及包含 `AUTH` 关键字的参数在所有回显、历史列表、`_vm.Log` 调用前完成 `****` 掩码。
- 错误提示保留服务器原始错误（如 `WRONGPASS invalid username-password pair`）但不回显用户输入的原始 `AUTH` 命令全文（错误项关联的是已脱敏命令文本）。

**性能考量** → AC-005, AC-028, AC-030：
- 严禁自动 `KEYS *` 与自动扫描全库到底：`SCAN` 分页默认 `COUNT 200`，按 `count=100` 收集且单次最多 32 批，游标非零即允许用户继续“加载更多”。
- Hash 用 `HSCAN` 游标分页、Set 用 `SSCAN`、ZSet 用 `ZRANGE offset`、List 用 `LRANGE offset`，均只取当前页所需数据。
- 共享浏览多路复用器按连接缓存减少握手开销；命令行每标签独占连接数可控，关闭标签即释放；删除大 Key 优先使用 `UNLINK` 避免阻塞 Redis 主线程。
- String 文本渲染与 JSON 美化放到后台线程执行（`Task.Run` 纯 CPU 格式化）后再回 UI 线程赋值，防止大 JSON 字符串阻塞 UI。

---

## 9. AC 覆盖总表

| AC 编号 | 验收标准概述 | 实现位置 |
|---------|-------------|---------|
| AC-001 | Redis 默认端口 6379 与 ACL 用户名字段 | `ConnectionDialog.cs` 类型切换与 `Read()`（第 6 节）+ 表单显隐 → 5.7/6 |
| AC-002 | 连接测试成功与左侧加载逻辑库（SSL/SSH） | `IRedisSession.TestAsync`、`GetDatabaseCountAsync` + `SshTunnel` 与 SSL `SslHost`（4.1, 4.3, 5.7） |
| AC-003 | 左侧树只到逻辑库不列具体 Key | `MainViewModel.Redis.cs` 逻辑库节点生成（`Database=i.ToString()`、`Label=dbN`）+ 树分支（5.7） |
| AC-004 | 双击打开/复用“Key 浏览 · dbN”标签 | `MainViewModel.Redis.cs` 按 `(profile.Id, dbIndex)` 查找已有 `IsRedisBrowserTab` 标签去重 + `OpenSelected` 分流（5.7） |
| AC-005 | SCAN 分批扫描、加载更多与数量提示，不自动扫完 | `ScanKeysAsync` 单次最多 32 批保护（4.1）+ 浏览状态机手动“加载更多”（5.1） |
| AC-006 | 通配匹配与类型筛选 | `ScanKeysAsync` 的 `MATCH` 与 Redis>=6 `TYPE` / <6 客户端补查（4.1） |
| AC-007 | `:` 分隔符分组折叠与平铺切换 | 本地已加载 Key 的分组聚合规则（5.1 第 5 条），切开关只重排本地列表 |
| AC-008 | String 详情展示与保存 | `GetStringAsync` + `SetStringAsync` 与 String 详情编辑区（4.1, 5.2） |
| AC-009 | Hash 分页/过滤/字段增改删 | `ScanHashAsync`（HSCAN MATCH 游标）、`PutHashFieldAsync`（HSET/HSETNX Lua）、`DeleteHashFieldAsync`（4.1） |
| AC-010 | List 下标分页、改值、插入、尾插、删除 | `GetListPageAsync`（LRANGE）与 5.3 原子 Lua 插入/平移删除脚本 |
| AC-011 | Set 与 ZSet 分页增删改 | `ScanSetAsync`/`AddSetMemberAsync`/`RemoveSetMemberAsync` 与 `GetZSetPageAsync`/`UpsertZSetMemberAsync`/`RemoveZSetMemberAsync`（4.1） |
| AC-012 | 改值默认保留原 TTL | `SetStringAsync` `RedisExpiryMode.KeepExisting` 走 `SET ... KEEPTTL` 原子脚本（4.1, 5.2） |
| AC-013 | 修改 TTL 秒数与设为永久 | `SetExpiryAsync`（`EXPIRE`/`PERSIST`）与详情有效期控件（4.1, 5.2） |
| AC-014 | 重命名/复制名称/删除 Key | `RenameKeyAsync`（RENAMENX/RENAME 保留 TTL）、剪贴板复制、`DeleteKeyAsync`（UNLINK 优先）（4.1） |
| AC-015 | 新建 Key 与同名不覆盖保护 | `CreateKeyAtomicAsync` Lua 先查 `EXISTS` 原子返回 0/1 + 新建对话框初始值非空规则（4.1） |
| AC-016 | 命令行当前库显示、字符串/数组/Nil 格式化与耗时 | `IRedisConsoleSession` 回复映射 + `FormatReply` 纯函数 + `Stopwatch` 计时（4.2, 5.4） |
| AC-017 | 引号与空字符串参数解析 | `RedisCommandParser.ParseBytes` 双引号/单引号/\xHH/空引号状态机（5.4） |
| AC-018 | 多行依次执行且单条失败不吞后续结果 | `SplitCommands` 引号外换行切分 + 逐行循环 try/catch 记录 Error 项继续执行（5.4 与第 2 节时序图） |
| AC-019 | `SELECT 3` 后顶部库号更新为 db3 | 独占会话真实执行 `SELECT` 并更新 `CurrentDatabase`，绑定到标签 `RedisDbIndex`（4.2, 5.4） |
| AC-020 | 未保存草稿切 Key/切标签提醒保存、放弃、取消 | `IsAuxDirty` 脏点 + `DialogUi.ConfirmDraftAsync` 三选一 + 选中回退守卫（5.6） |
| AC-021 | 错误密码/主机不可达/SSH 失败中文提示 | `TestAsync` 原样上抛驱动异常 + ViewModel “连接失败：”中文前缀（4.3, 4.4, 5.7） |
| AC-022 | 服务器 databases 数量适配与禁读回退 16 | `GetDatabaseCountAsync` 解析 `CONFIG GET databases`，异常回退 16（4.1）+ 5.7 节点数量生成 |
| AC-023 | 外部删键/过期后刷新或保存提示不存在且不复活 | 写接口 Lua `EXISTS` 前置原子检查返回 `KeyMissing` + 空态与列表移除（5.5） |
| AC-024 | 外部改类型提示变更并按最新类型重载 | 写接口 Lua `TYPE` 检查返回 `WrongType` 与 `CurrentMeta` + 自动重读渲染（5.5） |
| AC-025 | Stream 等不支持类型的降级说明与命令行入口 | `RedisKeyKind.Stream/Other` 映射 + 详情说明卡与预填 `TYPE key` 的命令行打开（5.1 第 6 条） |
| AC-026 | 二进制值安全文本替代与 HEX 只读 | `RedisValueCodec` 严格 UTF-8 + NUL 检测 + `\xHH` 转义与 HEX 只读预览（5.2） |
| AC-027 | 非 JSON 提示、切预览不脏化也不写回缩进 | 只读 `JsonPreview`/`Hex` 与独立 `EditText` 隔离，保存按钮仅 `Text` 模式可用（5.2） |
| AC-028 | 10 万字段 Hash 每次只读当前页 100 条 | `ScanHashAsync` 游标 + 单页 100 上限循环收集（4.1）+ 5.1 不预拉全量 |
| AC-029 | TTL 输入 0/负数/非数字拒绝且不执行 | `SetExpiryAsync`/`SetStringAsync` 参数层校验抛 `ArgumentException`（4.1, 8） |
| AC-030 | 长耗时命令停止等待后可继续下一条 | 标签 `CancellationTokenSource` + `Task.WaitAsync` + 废弃重建专属会话并恢复当前库（4.2 与第 2 节时序图） |
| AC-031 | 命令错误红色展示原始错误并可继续重试 | `RedisReplyKind.Error` 映射与 `DangerBrush` 错误样式展示（4.4, 5.4） |
| AC-032 | 无 SQL 工具栏与批量事务栏、修改立即生效提示 | `QueryTab` 类型互斥 + `ShouldShowEditor`/`UpdatePageActions`/`UpdateMenuState` 排除 + 详情“保存此项”文案（3.3, 5.7, 6） |
| AC-033 | 删除/覆盖二次确认与目标不存在友好提示 | 界面删除确认 + `RENAMENX`/`KeyMissing` 状态分支（4.1, 5.5） |
| AC-034 | 终端 FLUSHALL/FLUSHDB/SHUTDOWN/KEYS 确认，只读不弹 | `IsDangerous` 仅对四类命令命中 + 批次执行前一次汇总确认（5.4 第 3 条） |
| AC-035 | AUTH 在回显/历史/日志中脱敏 | `MaskSecrets` 纯函数在记录历史、回显和 `_vm.Log` 之前统一调用（5.4 第 4 条） |
| AC-036 | 凭据与备份加密存储 | 复用 `WorkspaceStore` AES-256-GCM 字段加密与 `PortableWorkspace` 整包加密 + 新增往返断言（3.1） |
| AC-037 | 浅色/深色主题适配与全中文界面文案 | 面板使用 `App.axaml` 现有 `DynamicResource` 画刷与 `Classes` 样式、命令目录与菜单全中文（5.4, 6） |

---

## 附录：变更记录

| 日期 | 变更内容 | 原因 |
|------|---------|------|
| 2026-12-23 | 初始版本：确认 StackExchange.Redis 2.13.26、独立 IRedisSession 抽象、浏览共享+命令行独占会话；完成 37 条 AC 全覆盖映射与现有代码改动清单 | 基于已确认的 `specs/features/redis-support.md` 进行技术设计 |
