# Proposal

## Why

当前界面与主流数据库工具的常用操作习惯存在差距：查询工具栏把“运行全部”与“运行当前”拆成两个按钮，执行计划只存在于菜单；表浏览的整表筛选器位于结果表格下方且默认占位；对象树没有随数据库归类的已保存查询入口，常用 SQL 只能依赖查询历史或外部脚本文件。现有应用图标无法传达数据库工具品类。需要在不复制第三方美术素材的前提下对齐通用交互范式，并更新原创图标。

## What Changes

- 查询工具栏将“运行全部 / 运行当前”合并为“运行”主按钮与下拉菜单（运行全部、运行选中、运行当前语句）；新增“解释”按钮；停止按钮仅在任务运行时可点。
- “解释”优先解释选中的 SQL，未选中时解释光标所在语句；执行计划仍输出到独立的只读结果页。
- 表浏览页把整表筛选器移到结果表格上方：折叠时仅显示“筛选”入口与条件摘要，展开后显示条件面板；分页控件保留在表格下方。右键“添加到整表筛选”会自动展开面板。
- 对象树在每个数据库节点末尾追加“查询”文件夹，保存属于该连接与数据库的命名查询；支持新建、打开（复用已打开的关联标签页）、重命名、删除、刷新与搜索命中；查询 SQL 加密保存到工作区 `queries.json`；关联标签页保存时写回查询文件夹；删除连接时一并移除其已保存查询。
- 更新应用图标：改为原创的“开口圆环环抱数据库圆柱”抽象构图，同步更新 1024 PNG 与 7 个尺寸的 ICO。

无 **BREAKING** 变更。

## Capabilities

### New Capabilities

- `workbench-usability`: 查询工具栏快捷执行、表级筛选上置与折叠、对象树已保存查询文件夹、原创应用图标。

### Modified Capabilities

无。

## Impact

- Models：新增 `SavedQuery` 记录、`QueryTab.SavedQueryId`、对象树查询文件夹/已保存查询/查询提示节点类型。
- Services：`WorkspaceStore` 增加 `queries.json` 的加密读写。
- ViewModel：`MainViewModel` 新增 `MainViewModel.SavedQueries.cs`，负责已保存查询 CRUD、文件夹节点刷新与连接删除清理。
- Views：`MainWindow` 工具栏、结果区布局、对象树模板/搜索/快捷键/右键菜单；新增 `MainWindow.SavedQueries.cs`。
- 资源：替换 `src/DbMink/Assets/AppIcon.png` 与 `AppIcon.ico`。
- Tests：新增 `SavedQueryChecks`，更新 `DatabaseFeatureChecks` 与 `FilterChecks`。
- 文档：`docs/用户手册.md`、`docs/功能进度.md`。
