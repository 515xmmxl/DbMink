# Tasks

## 1. 基础类型、配置与包依赖

- [x] 1.1 在 csproj 添加 `StackExchange.Redis` `2.13.26` 引用并验证仓库本地 SDK 还原与 Release 构建。
- [x] 1.2 `DatabaseKind` 末尾追加 `Redis`（=4），显式补全 `DisplayName`/`BadgeLetter`/`DefaultColor` 分支与 `SqlKinds`，调整 `DbProviderFactory` 对 Redis 的拦截及既有 3 处 SQL 遍历测试和徽标计数断言（对应 AC-001、AC-037）。
- [x] 1.3 `QueryTab` 增加 Redis 标签类型、库号与 `IsAuxDirty` 脏标记；扩展 `ConnectionDialog` Redis 表单显隐与校验（AC-001、AC-020）。

## 2. 会话接口、SSH 隧道与驱动实现

- [x] 2.1 定义 `IRedisSession`、`IRedisConsoleSession`、`IRedisSessionFactory` 及二进制安全领域模型和 `RedisWriteResult`（对应第 4 节契约）。
- [x] 2.2 抽取共享 `SshTunnel`（指纹校验逻辑单一来源），实现 `RedisSessionFactory`（浏览共享缓存与释放、命令行独占创建与重建、SSL `SslHost` 与 RESP2 配置）。
- [x] 2.3 实现 `RedisSession` 五类型分页读写、`SCAN` 游标与类型过滤、TTL 保留与设置、`CreateKeyAtomicAsync`、List 原子插入/删除 Lua 脚本（AC-002～AC-015、AC-022～AC-029、AC-033）。
- [x] 2.4 实现 `RedisConsoleSession` 独占执行、`SELECT` 库号同步与取消后重建会话（AC-016、AC-019、AC-030、AC-031）。

## 3. 纯函数服务与解析补全

- [x] 3.1 实现 `RedisCommandParser`（引号/转义/\xHH/空串解析、多行引号状态切分、四类危险命令识别、AUTH 脱敏）并用单元断言覆盖边界（AC-017、AC-018、AC-034、AC-035）。
- [x] 3.2 实现 `RedisValueCodec`（严格 UTF-8/NUL 二进制判定、\xHH 转义、HEX、JSON 只读美化）与 `RedisCommandCatalog`（命令补全与回复格式化）（AC-016、AC-026、AC-027）。

## 4. ViewModel 与 View 集成

- [x] 4.1 编写 `MainViewModel.Redis.cs` 与主 ViewModel 生命周期钩子（连接断开/删除/修改释放会话、Redis PING 心跳、按库浏览标签去重与版本代次防迟到）（AC-003、AC-004、AC-005、AC-021～AC-024）。
- [x] 4.2 在 `MainWindow.axaml` 新增 `RedisBrowserPanel` 和 `RedisConsolePanel`，编写 `MainWindow.Redis.cs` 与 `MainWindow.RedisConsole.cs`，接入 `UpdateWorkspaceState`、标签切换/关闭、三选一草稿确认、补全与历史、主题与中文样式（AC-004～AC-020、AC-032、AC-037）。
- [x] 4.3 收敛树双击/Enter/右键菜单、SQL 菜单/工具栏禁用、顶部连接下拉守卫与 `Ctrl+Q`/`Ctrl+R` 上下文路由（AC-003、AC-004、AC-032、AC-034）。

## 5. 测试、规格与文档验证

- [x] 5.1 在 `tests/DbMink.Checks` 编写 `FakeRedisSession` 内存替身与 `RedisChecks`（含 UI Headless 检查）覆盖 AC-001～AC-037 并接入默认离线检查（严禁替身进入生产工程）。
- [x] 5.2 编写可选 `--redis-live` 实库检查（仅删除带唯一前缀的测试 Key，不执行 FLUSHDB/FLUSHALL）。
- [x] 5.3 更新 `docs/用户手册.md`、`docs/架构说明.md` 与功能进度说明，运行完整 `build.ps1` 离线检查全部通过，并按需执行 `--redis-live` 联调。