# Design

## Context

- 标签模型集中在 `Models/QueryTab`，包含查询/脚本、已保存查询、表数据、表结构、表列表、Redis 浏览与 Redis 命令行；未保存状态由 `IsDirty`、`Edits.PendingCount/CommitUncertain` 与 Redis `IsAuxDirty` 表达。
- 视图层 `MainWindow` 按功能拆分 partial 文件；对话框属于 Views，业务状态与数据访问属于 `MainViewModel`/`Providers`。现有 Redis 草稿三选一通过 `DialogUi.ConfirmDraftAsync` 与 `UnsavedDraftChoice` 实现。
- 表结构加载逻辑在 `MainWindow.Structure.cs`，使用 15 秒取消令牌、版本号与 `ConditionalWeakTable<QueryTab, StructureTabData>` 按标签缓存；表数据页通过 `QueryTab.TableColumns` 已加载完整 `ColumnInfo`。

## Decisions

### 1. 统一关闭流程与未保存三选一

- 新增 `MainWindow.Closing.cs`：`HasUnsavedChanges`、`BuildUnsavedMessage`、`ResolveUnsavedTabsAsync`、`SaveQueryTabSqlAsync`、`RemoveTabs`、`CloseConnectionAsync`。
- “保存”语义：SQL 查询优先写回已保存查询或原 `.sql` 文件，无路径时弹出另存为；表数据调用 `MainViewModel.CommitEditsAsync(QueryTab)` 提交事务并刷新；Redis 调用现有 `SaveRedisDraftTabAsync`。保存失败、取消另存为或事务结果未知时中止关闭。`UpdateConnectionNodes` 清理连接节点时同时把 `IsExpanded` 置为 false，保证对象树箭头与关闭状态一致。
- 删除连接复用 `CloseConnectionAsync(profile, deletingConnection: true)`：已保存查询记录将随连接删除，相关 SQL 标签的保存动作改为另存为 `.sql` 文件；`DeleteProfileAsync` 额外清理任何残留标签并释放 Redis 浏览状态。
- 关闭数据库节点语义保持不变（仅折叠对象树并切换当前数据库），与关闭连接区分。

### 2. 标签类型徽标

- 在 `QueryTab` 增加 `IsRedisTab`、`IsSavedQueryTab`、`TypeLabel`；`SavedQueryId` 与 `Table` 变更时发出属性通知。
- `MainWindow.axaml` 定义共享 `TabTypeBadgeTemplate`：按类型显示 16×16 彩色圆角徽标（蓝文档、琥珀网格、绿字段、紫列表、红底 R），主标签栏与“所有标签”列表复用；对象树表数据图标改为琥珀色，与标签保持一致；表结构页子标签压缩为紧凑下划线样式。

### 3. 表数据右侧详情抽屉

- 布局：将原 `ResultsPane` 包入 `ResultsArea` 三列网格（结果区、4px 分隔条、抽屉列）；抽屉仅在表数据标签且 `AppSettings.TableDrawerOpen` 为真时显示，非表数据标签自动隐藏。默认宽度 440px，宽度限制 320–640px，与显隐、当前页签一起写入 `AppSettings`。
- 工具栏调整：`TableInfoButton` 精简为纯图标按钮放在右侧 `ResultToolsPanel`（`ResultSearchHost` 之后、`ColumnSizeButton` 之前，即原排序按钮位置，仅在表数据页显示）；`SortMenuButton` 移入左侧 `TableActions`，位于 `FilterTableButton` 与条件摘要之后、刷新按钮之前。抽屉页签顺序为“表详情 / DDL / 字段信息”（设置值 0=表详情、1=DDL、2=字段信息）。
- 数据加载：新增 `MainWindow.TableDrawer.cs`，使用 `ConditionalWeakTable<QueryTab, TableDrawerData>` 按标签缓存字段、DDL、表详情；首次打开或刷新时顺序调用 `ColumnsAsync`、`DefinitionAsync`、`TableInfoAsync`，各部分独立容错并显示原因；15 秒超时、取消与版本号防止过期结果覆盖。字段信息优先使用已加载的 `TableColumns`，表详情与 DDL 并行于数据页独立读取。
- `IDbProvider.TableInfoAsync` 返回 `TableInfo(Entries, Comment)`：MySQL 读取 `information_schema.TABLES`（对象类型、估算行数、引擎、自增、行格式、创建/修改/检查时间、数据/索引长度、最大数据长度、可用空间、排序规则、注释）；PostgreSQL 读取 `pg_class`/`pg_stat_user_tables`（对象类型、估算行数、总/表/索引大小、所有者、表空间、持久化、ANALYZE 时间、注释）；SQL Server 读取 `sys.objects`/`sys.partitions`/`sys.allocation_units`（对象类型、行数、数据/索引/总/未使用空间、创建/修改时间、注释）；TDengine 返回对象类型、所属超级表、列数/标签数并尝试读取创建时间；不支持的类型抛出 `NotSupportedException`，由抽屉显示说明。格式化集中在 `TableInfoFormat`。
- 抽屉底部“统计精确行数”通过 `MainViewModel.Guard` 执行 `SELECT COUNT(*) FROM <qualified>`，不阻塞其他校验；DDL 页使用 AvaloniaEdit 只读编辑器并复用 `SqlHighlighting`，支持复制 DDL。
- 通过 `RefreshTableDrawerForTableAsync` 挂到表结构刷新流程，设计器改动表结构后已加载的表数据抽屉同步刷新。

### 4. 测试

- 离线检查覆盖 `TableInfoFormat`、`QueryTab.TypeLabel`、`DeleteProfileAsync` 标签清理。
- 无头 UI 检查覆盖抽屉打开/三页签/复制 DDL/统计行数/刷新、五类标签徽标与所有标签列表、关闭连接三选一（取消/保存/不保存）、已保存查询写回、脚本文件写回、表数据提交与不确定提交保护。
