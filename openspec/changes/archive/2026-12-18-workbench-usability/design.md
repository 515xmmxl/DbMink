# Design

## Context

- 查询工具栏位于 `MainWindow.axaml` 的 `ConnectionBar` 内，`QueryActions` 与 `TableActions` 随编辑器/表浏览切换；`RunSql`、`RunSelectionSql`、`RunCurrentStatement`、`ExplainSql` 已存在。
- 表浏览的 `BrowseBar` 原本是结果区底部第 4 行，包含条件面板与分页控件；筛选草稿、整表筛选服务端查询与排序逻辑集中在 `MainWindow.Filter.cs`、`MainWindow.Browse.cs`。
- 对象树数据库节点的子节点全部来自 `IDbProvider.ObjectsAsync` 按 Schema/Kind 分组的结果；TDengine 走按需分页骨架。工作区持久化由 `WorkspaceStore` 负责，历史/模板 SQL 使用 AES-GCM 加密后写入 JSON。
- 应用图标同时用于 csproj `ApplicationIcon`、窗口图标、macOS icns、Windows Inno Setup 与“关于”窗口。

## Goals / Non-Goals

**Goals:**

- 让查询与表浏览的高频操作更贴近主流数据库工具的通用布局，但不复制其专有美术资产。
- 为已保存查询提供可发现、可持久化、可编辑的树内入口，并与现有查询标签页的未保存标记、保存快捷键和连接删除流程一致。
- 图标在小尺寸（16/32px）仍可辨认数据库圆柱，并保持简洁克制的抽象造型。

**Non-Goals:**

- 不引入任何第三方产品的视觉皮肤、图标素材或像素级复刻。
- 不把已保存查询写入数据库、不实现跨连接同步或查询版本历史。
- 不改变查询历史、SQL 模板、外部 `.sql` 脚本读写语义。
- 不将已保存查询纳入加密配置备份 `PortableWorkspace`（后续独立变更）。

## Decisions

### 1. “运行”组使用相邻双按钮 + MenuFlyout

主按钮 `ExecuteSqlButton` 点击运行全部 SQL；右侧窄按钮 `RunMenuButton` 以 `MenuFlyout` 提供“运行全部 / 运行选中 / 运行当前语句”，禁用状态在 `UpdateMenuState` 中随编辑器文本、选区、连接与忙碌状态同步。保留 `ExecuteSqlButton` 为主 `Button`，避免依赖 `SplitButton` 主题模板，也保持现有键盘/无头检查路径稳定。`ExplainSqlButton` 的可用状态与菜单“执行计划”一致。

`ExplainSql` 在无选区时先用 `SqlTools.StatementAt` 取光标所在语句，解析失败再退回整段文本；`ExplainAsync` 仍要求单个批次。

### 2. 结果区五行布局与折叠筛选栏

`ResultsPane` 行定义改为 `Auto,Auto,Auto,*,Auto`：结果标题栏、编辑工具栏、`BrowseBar`（筛选入口 + 可折叠条件面板 `FilterEditor`）、数据表格、`PaginationBar`。`BrowseBar` 名称与原过滤逻辑保持，`FilterEditor` 由窗口级 `_filterExpanded` 控制默认折叠；`FilterSummary` 常驻标题行显示未筛选/已应用/待应用状态。`FocusWhereFilter` 与 `AddCellCondition` 自动展开面板；`SyncPageControls` 与 `UpdateEditControls` 同步 `PaginationBar` 的可见与可用状态。原固定条件的草稿保存、应用与错误回显逻辑不变。

### 3. 已保存查询的持久化、树节点与标签页关联

- 模型：`SavedQuery(Id, ConnectionId, Database, Name, Sql, UpdatedAt)`；`QueryTab.DefaultSql` 作为新建默认脚本，`QueryTab.SavedQueryId` 关联来源查询。
- 存储：`WorkspaceStore.LoadSavedQueriesAsync/SaveSavedQueriesAsync` 读写 `queries.json`，仅对 `Sql` 字段复用现有 AES-GCM `Encrypt/Decrypt`；读取时不存在文件返回空列表。
- 树：`ObjectNodeKind.QueryFolder/SavedQuery`，`ObjectNode.IsQueryFolder/IsSavedQuery/IsQueryHint` 与 `SavedQuery` 引用；数据库展开（关系型与 TDengine 骨架）末尾追加“查询”文件夹，空文件夹含“右键新建查询”提示节点；`RefreshSavedQueryNodes` 在 CRUD 后就地重建文件夹子节点，名称不区分大小写排序，默认名称“查询 N”自动去重。
- 交互：文件夹右键“新建查询”（创建并打开关联标签页）与“刷新”；查询节点右键“打开 / 重命名… / 删除 / 刷新”；单击或回车可打开，存在相同 `SavedQueryId` 的标签页时直接复用；重名校验限定同连接同数据库且忽略大小写；删除时取消打开标签页的关联并保留其文本。
- 保存：`SaveScript` 对带 `SavedQueryId` 的标签页直接写回工作区并更新 `SavedSql`（不弹出文件选择框）；外部脚本维持原文件选择流程；持久化失败记录错误并保持未保存状态。
- 清理：删除连接时同时移除该连接下的已保存查询并持久化；确认对话框在有已保存查询时补充说明。打开标签页与搜索沿用现有对象树/对象搜索机制。

### 4. 原创应用图标制作流程

图标采用“开口环抱数据库”的原创抽象构图，呼应自用、轻量、常见数据库与开源友好的项目定位：深松绿渐变底（`#1E4C47 → #0A2123`，左上带 11% 高光与右下弱光），奶油色开口圆环在右上最粗、向左下渐细，两端为圆头，环心嵌琥珀色数据库圆柱（`#FFCB76 → #EC882C`）作为数据库品类符号。圆环由沿圆弧中心线生成的渐变宽度轮廓绘制，圆柱由椭圆与弧线路径绘制，均为项目从零编写的矢量路径，不含动物形象；小尺寸帧另用加粗圆环与更大的圆柱，48/64/128 帧按像素尺寸放大圆柱分隔线，圆环与圆柱作为整体居中。所有图形由 SVG 绘制、Edge 无头渲染、Pillow 合成，不使用任何第三方品牌素材或现有图标资源。

- `AppIcon.png`：1024×1024 画布，内容为 824px squircle、四周 100px 透明留白，并带 macOS 模板投影。
- `AppIcon.ico`：16/24/32 帧使用加粗圆环、加大圆柱与单条粗分隔线（16/24 帧改用更亮的琥珀色并去掉投影）；48/64/128 帧沿用主构图但放大圆柱分隔线；256 帧使用主图的 LANCZOS 缩放。
