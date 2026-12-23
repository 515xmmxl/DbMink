# Redis 支持 — 开发完成报告

**切片（阶段）**：阶段 1～5 全部切片（连接与基础工具 / 会话驱动 / Key 浏览页 / 命令行标签页 / 全量验收与文档）
**完成时间**：2026-12-23 23:00
**切片完成标准**：用户可在 DbMink 中创建并测试 Redis 连接（密码/ACL、SSL、SSH），在左侧树查看逻辑库并打开按库 Key 浏览页安全浏览和编辑五种基础类型与 TTL，并在独立命令行标签页执行 Redis 命令（含切库同步、多行容错、危险确认、历史补全、停止恢复与密码脱敏）；全量离线检查与单文件发布验证通过。

---

## 完成的任务

| 任务 | 测试 | 验收方式 | 状态 |
|------|------|---------|------|
| Task-1.1 枚举/表单兼容 | 新增断言通过 + 全量旧测试通过 | TDD + Avalonia Headless UI | ✅ |
| Task-1.2 命令解析/多行切分/脱敏 | 新增纯函数断言通过 | TDD 单元断言 | ✅ |
| Task-1.3 值编解码/JSON 预览/补全格式化 | 新增纯函数断言通过 | TDD 单元断言（中文 JSON 保留原字已验证） | ✅ |
| Task-2.1/2.2 会话契约与 StackExchange 驱动 | 映射/参数组装/SCAN 边界/工厂生命周期断言通过 | TDD + 编译期真实客户端 API 契约校验 + 共享 SSH 回归 | ✅ |
| Task-3.1/3.2/3.3 Key 浏览页与树/菜单集成 | VM 66 项 + UI 25 项断言通过 | TDD + Avalonia Headless UI 点击/菜单/真实确认对话框验收 + 浅色/深色渲染截图核对 | ✅ |
| Task-4.1/4.2 命令行标签页与快捷键 | VM + Headless UI 断言全部通过 | TDD + Headless UI 多行执行/SELECT/危险弹窗/补全/历史/停止/Ctrl+R 验收 + 渲染截图核对 | ✅ |
| Task-5.1/5.2 全量回归与文档归档 | **build.ps1 共 1175 项检查全部通过**（原 987 项零回归，新增 188 项）；主程序新增代码 0 警告 | 完整 Release 构建 + 离线检查；纯 dotnet publish win-x64 单文件自包含发布验证通过（未使用 Inno） | ✅ |

---

## 手动与界面验收汇总

> 本项目为 Avalonia 桌面应用，验收采用项目既定的 Avalonia Headless UI 交互检查（模拟按钮点击、输入框输入、列表选择、右键菜单触发、OwnedWindows 模态框按钮点击、快捷键触发）与 `CaptureRenderedFrame` 渲染截图人工核对。

| 范围 | 验收清单 | 结果 |
|------|---------|------|
| Key 浏览页（浅色） | 左侧树仅显示 db0～db15；`:` 分组与类型徽标清晰；String 详情、TTL 区、保存按钮与提示布局无重叠；Hash 表格与编辑条清晰 | ✅ 全部通过 |
| Key 浏览页（深色） | 深色背景下面板、输入框、按钮与徽标对比度正常，中文清晰 | ✅ 全部通过 |
| 命令行面板 | 顶部当前库徽标与批次摘要；结果列表序号数组与红色错误项区分；底部输入提示与输入框布局正常 | ✅ 全部通过 |
| 真实模态交互 | 删除确认弹窗取消/确认、危险命令确认弹窗取消/确认、三选一草稿弹窗（含“放弃修改”按钮、取消保留草稿） | ✅ 全部通过 |

**实库联调说明**：本机未运行 Redis 服务（按约定未安装）。已交付 `--redis-live` 实库检查脚本（`tests/DbMink.Checks/RedisLiveChecks.cs`），在具备 Redis 6.0+ 的环境设置 `DBMINK_REDIS_*` 环境变量即可验证真实 `SCAN`、`KEEPTTL`、`RENAME` 保留 TTL、List Lua 原子增删与独占命令行 `SELECT`；清理阶段只删除本次生成的带 `dbmink-check:<guid>:` 前缀的确切 Key，绝不执行 `FLUSHDB`/`FLUSHALL`。

**期望调整汇总**：无已知 AC 偏差（一期范围外项均按需求文档列为后续迭代）。

---

## 文件变更

### 新增（生产代码 21 个）
- `src/DbMink/Providers/IRedisSession.cs` — 会话与工厂接口、二进制安全领域模型与枚举
- `src/DbMink/Providers/RedisConnectionHandle.cs` — 多路复用器与 SSH 隧道懒加载句柄及释放
- `src/DbMink/Providers/RedisScripts.cs` — 原子写/TTL/List 下标增删等 Lua 脚本
- `src/DbMink/Providers/RedisSession.cs` — 浏览共享会话 StackExchange 实现
- `src/DbMink/Providers/RedisConsoleSession.cs` — 命令行独占会话实现与取消后重建
- `src/DbMink/Providers/RedisSessionFactory.cs` — 共享缓存与独占会话工厂
- `src/DbMink/Providers/RedisOptionsBuilder.cs`、`RedisResultMapper.cs`、`RedisScanCollector.cs` — 配置组装、回复映射与游标收集纯组件
- `src/DbMink/Providers/SshTunnel.cs` — 抽取的共享 SSH 隧道与指纹校验组件
- `src/DbMink/Services/RedisCommandParser.cs`、`RedisCommandCatalog.cs`、`RedisValueCodec.cs` — 命令解析/脱敏、命令目录/回复格式化、值编解码
- `src/DbMink/ViewModels/MainViewModel.Redis.cs`、`MainViewModel.RedisConsole.cs`、`RedisBrowserState.cs`、`RedisConsoleState.cs` — Redis ViewModel 与状态模型
- `src/DbMink/Views/MainWindow.Redis.cs`、`MainWindow.RedisConsole.cs` — 浏览页与命令行界面交互

### 新增（测试与规格文档）
- 测试：`tests/DbMink.Checks/FakeRedisSession.cs`（内存替身）及 `RedisChecks.cs`、`RedisDriverChecks.cs`、`RedisBrowserChecks.cs`、`RedisUiChecks.cs`、`RedisConsoleChecks.cs`、`RedisExtraChecks.cs`、`RedisLiveChecks.cs`
- 文档与规格：`specs/features/redis-support.md`、`specs/features/redis-support_技术方案.md`、`specs/features/redis-support_任务规划.md`、`openspec/changes/add-redis-support/`、`docs/开发记录/Redis支持_完成报告.md`

### 修改
- `src/DbMink/DbMink.csproj` — 新增 `StackExchange.Redis 2.13.26` 包引用
- `src/DbMink/Models/Models.cs` — `DatabaseKind.Redis=4`、显式类型显示分支、`SqlKinds`、`QueryTab` Redis 标签/脏标记属性
- `src/DbMink/Providers/IDbProvider.cs`、`SshDbProvider.cs` — 工厂拦截 Redis 防误入 SQL；SSH Provider 改委托共享隧道
- `src/DbMink/ViewModels/MainViewModel.cs` — Redis 会话工厂注入、Redis 连接/心跳/断开/替换/删除生命周期钩子
- `src/DbMink/Views/ConnectionDialog.cs`、`DialogUi.cs`、`MainWindow.axaml` 及多个 `MainWindow.*.cs` partial — 连接表单显隐、三选一对话框、Redis 面板接入与 SQL 隔离
- 既有测试 SQL 遍历收敛为 `SqlKinds`，连接徽标独立计数断言由 4 更新为 5，注册 `--redis-live`
- `README.md`、`AGENTS.md`、`docs/用户手册.md`、`docs/架构说明.md`、`docs/功能进度.md`

---

## AC 覆盖进度

| AC 编号 | 状态 | 说明 |
|---------|------|------|
| AC-001～AC-007 | ✅ 已满足 | 连接表单、连接成功、逻辑库树、按库标签复用、分批扫描、通配与类型筛选、分组折叠均已测 |
| AC-008～AC-015 | ✅ 已满足 | 五类型查看编辑、TTL 保留/修改/永久、重命名/复制/删除、新建同名保护均经 VM 与 UI 测试 |
| AC-016～AC-020 | ✅ 已满足 | 命令行结果/耗时/当前库、引号解析、多行容错、SELECT 同步、未保存三选一均已测 |
| AC-021～AC-031 | ✅ 已满足 | 连接失败、库数回退、外部删键/改类型/不支持类型降级、二进制、预览隔离、分页保护、TTL 校验、停止恢复、错误展示均已测 |
| AC-032～AC-037 | ✅ 已满足 | 即时生效无 SQL 栏、危险二次确认、AUTH 脱敏、凭据与备份加密、双主题中文界面均已测 |

---

## 问题与决策

### StackExchange.Redis 2.13 API 类型与 RESP2
**情况**：2.13.26 中异步方法位于 `IDatabaseAsync`，`ExecuteAsync` 接受 `object[]`，`RedisResult` 使用 `Resp2Type`（`Type` 已标记过时）且 `ResultType.Array` 与 `MultiBulk` 同值。
**处理**：显式配置 `RedisProtocol.Resp2`，用 `Resp2Type` 和 `if` 分支映射回复，直接显式转换 `byte[]`/`string`/`RedisResult[]`；`SCAN/HSCAN/SSCAN` 用原始命令读取游标字符串保证精度与游标一致。
**影响**：新 Redis 生产代码编译零警告。

### 多行 TextBox 拦截回车与修饰键位判断
**情况**：`KeyModifiers.None=0` 导致 `HasFlag(KeyModifiers.None)` 恒真；同时多行 `TextBox` 在文本处理阶段消费普通 Enter 插入换行，默认 XAML `KeyDown` 处理器会被跳过。
**处理**：修饰键判断改为位运算 `(e.KeyModifiers & KeyModifiers.Shift) != 0`；回车拦截改在代码中以 `RoutingStrategies.Tunnel` + `handledEventsToo:true` 挂载（去掉 XAML 重复挂载），在 TextBox 插换行前消费 Enter。
**影响**：真实键盘与 Headless `KeyPress` 行为一致，单条回车执行稳定、`Shift+Enter` 正常换行。

## 技术债务

- 实库 `--redis-live` 需在有 Redis 实例的环境手动执行一次，验证真实服务器上的 Lua 脚本执行与 TLS/SSH 握手细节（离线替身与客户端 API 编译契约已验证）。
- 原有 `MainWindow.CellSelection.cs:390` 存在 1 条与本功能无关的 `ContextMenu.PlacementMode` 过时警告，本次未改动无关模块。
