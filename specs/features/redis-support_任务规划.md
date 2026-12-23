# Redis 支持 — 任务规划

**依据**：`specs/features/redis-support.md`（AC-001～AC-037）与 `specs/features/redis-support_技术方案.md`。
**验收方式说明**：本项目为 Avalonia 桌面应用（非 Web 页面），UI 验收采用项目既定的 Avalonia Headless UI 交互断言与 `CaptureRenderedFrame` 渲染截图核对，不使用浏览器工具；本机无 Redis 服务端，离线内存替身覆盖全部 AC 逻辑，另交付 `--redis-live` 实库脚本供有 Redis 环境时联调。

| 切片 | 用户可感知的目标 | 依赖 | 主要 AC | 验证标准 |
|------|------------------|------|---------|----------|
| 阶段 1 | 能新建/编辑 Redis 连接配置并看到正确类型标识，底层具备命令解析、脱敏、值编解码与补全基础能力 | 无 | AC-001、AC-026、AC-027、AC-029（解析/值编码部分）、AC-034、AC-035、AC-037（类型徽标部分） | 先写测试确认失败（RED）→ 实现通过（GREEN）；全量旧测试无回归 |
| 阶段 2 | Redis 会话接口、StackExchange 驱动实现、共享 SSH 隧道与连接生命周期可用，外部状态异常与 Lua 脚本正确 | 阶段 1 | AC-002、AC-005、AC-006、AC-008～AC-015、AC-019、AC-021～AC-024、AC-028～AC-031、AC-033 的会话/驱动契约 | 用受控内存传输替身或 FakeRedisSession 验证接口与业务编排；驱动 Lua/参数逻辑离线可测；编译与回归通过 |
| 阶段 3 | 左侧树只列逻辑库，双击打开“Key 浏览 · dbN”标签，能扫描分组筛选、查看编辑五种类型和 TTL、处理二进制/外部变更/草稿提醒 | 阶段 1、2 | AC-003～AC-015、AC-020、AC-023～AC-028、AC-032、AC-033、AC-037 | 离线 Fake 会话 + Avalonia Headless 模拟点击/输入/菜单/标签切换全部通过 + 渲染截图核对 |
| 阶段 4 | 命令行标签可执行单条/多行命令、SELECT 同步库号、补全历史、危险确认、停止恢复、密码脱敏，SQL 入口完全隔离 | 阶段 3 | AC-016～AC-019、AC-030～AC-035、AC-032、AC-020 | 离线 Fake 独占会话 + Headless UI 全流程断言与渲染截图核对 |
| 阶段 5 | 全量离线检查通过、规格/手册/架构文档同步、任务勾选与完成报告归档、可选实库脚本就绪 | 阶段 1～4 | 全部 AC-001～AC-037 | `build.ps1` 0 错误 0 新增警告、离线检查全通过；截图人工复核；文档与 openspec 一致 |

## 任务明细

### 阶段 1：基础配置、枚举兼容与纯函数工具
- [x] **T1.1** 类型与配置兼容：`DatabaseKind.Redis=4` 末尾追加、显式名称/徽章/颜色（`R`/`#DC382D`）、`SqlKinds`、SQL 遍历测试与徽标 4→5 适配、`DbProviderFactory` 拦截 Redis；`ConnectionDialog` Redis 表单显隐与校验（AC-001、AC-037）。验证：离线断言先 RED 后 GREEN。
- [x] **T1.2** `RedisCommandParser`：单/双引号、\xHH 与转义、空引号、未闭合/相邻粘连报错、多行引号外切分、四类危险命令识别、AUTH/HELLO AUTH 脱敏（AC-017、AC-018、AC-034、AC-035）。验证：纯函数断言先 RED 后 GREEN。
- [x] **T1.3** `RedisValueCodec` 与 `RedisCommandCatalog`：严格 UTF-8+NUL 二进制判定、\xHH 转义、HEX 只读、JSON 美化与失败回退、命令前缀补全与回复树格式化（AC-016、AC-026、AC-027）。验证：纯函数断言先 RED 后 GREEN。

### 阶段 2：会话契约与驱动实现
- [x] **T2.1** 定义 `IRedisSession`、`IRedisConsoleSession`、`IRedisSessionFactory` 与领域模型（`byte[]` 键值、`RedisWriteResult`、`RedisExpiryMode`、分页记录、回复树），`QueryTab` Redis 属性（AC 接口契约基础）。验证：接口桩先使测试 RED。
- [x] **T2.2** 抽取共享 `SshTunnel`（`SshDbProvider` 改委托且行为不变）+ `RedisSession` StackExchange 实现（共享多路复用、五类型读写、Lua 原子脚本、TTL KEEPTTL、SCAN 游标上限、错误状态映射）+ `RedisConsoleSession`（独占 SELECT 同步与取消重建）+ `RedisSessionFactory`（SSL `SslHost`、RESP2、ACL 用户名、缓存释放）。验证：Lua 脚本与参数映射单测/假执行器断言 + `FakeRedisSession` 离线测试支撑后续切片。

### 阶段 3：Key 浏览标签页端到端
- [x] **T3.1** `MainViewModel.Redis.cs` 与生命周期：逻辑库数量加载（回退 16）、树只到 dbN、浏览标签按库去重、连接断开/删除/修改释放会话、Redis PING 心跳、非全局 Busy 的版本代次防迟到（AC-002～AC-005、AC-021～AC-024）。验证：离线 ViewModel/VM 集成测试先 RED 后 GREEN。
- [x] **T3.2** `RedisBrowserPanel` 与 `MainWindow.Redis.cs`：Key 列表（搜索/类型筛选/分组开关/加载更多）、详情（五种类型表格与分页、字段/元素过滤、编辑按钮）、TTL 控件、值预览模式隔离、三选一草稿确认（`DialogUi.ConfirmDraftAsync`）、外部删改类型提示与刷新（AC-004～AC-015、AC-020、AC-023～AC-028、AC-032、AC-033、AC-037）。
- [x] **T3.3** 树交互/右键菜单/工作区面板互斥/SQL 菜单工具栏屏蔽/顶部连接下拉守卫接入（AC-003、AC-004、AC-032）。验证：Headless UI 点击与右键菜单断言 + 渲染截图。

### 阶段 4：命令行标签页端到端
- [x] **T4.1** `RedisConsolePanel` 与 `MainWindow.RedisConsole.cs`：当前库号显示、多行输入（Enter 执行 / Shift+Enter 换行 / 上下键历史）、命令名补全、多行顺序执行与结果格式化展示、耗时与成功失败汇总、停止取消恢复、SELECT 同步（AC-016～AC-019、AC-030、AC-031、AC-035）。
- [x] **T4.2** 危险命令批次汇总确认（FLUSHALL/FLUSHDB/SHUTDOWN/KEYS）、Ctrl+R/Ctrl+Q 上下文路由、ACL/连接菜单“新建命令行”、未支持类型“在命令行查看”预填 `TYPE key`（AC-025、AC-032、AC-034）。验证：Headless UI 断言 + 渲染截图。

### 阶段 5：全量回归、文档与归档
- [x] **T5.1** 运行完整 `build.ps1`（987 旧检查 + 新增全部 Redis 离线检查）并 Headless 截图复核浅色/深色效果。
- [x] 5.2 同步 `docs/用户手册.md`、`docs/架构说明.md`、`openspec/changes/add-redis-support/tasks.md` 勾选与本文档勾选，生成完成报告。