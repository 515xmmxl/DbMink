# AGENTS.md

This file provides guidance to the AI agent when working with code in this repository.

## 项目约定

- .NET 8 + Avalonia 11 跨平台数据库桌面工作台。界面文案、文档、注释、提交信息统一使用简体中文。
- 业务核心放在 `ViewModels/`、`Providers/`、`Services/`；`Views/` 只负责界面交互、文件选择、剪贴板。`MainWindow`、`MainViewModel` 按功能拆分 partial 文件，新功能沿用此方式。
- 数据库访问统一走 `Providers/IDbProvider` 及可选能力接口（`IPagedObjectProvider`、`ILiteObjectProvider`、`ISchemaProvider`、`IEditableDbProvider`）；新增方言优先实现接口，不要在 View 中拼数据库方言 SQL。
- 表格在线编辑统一走 `Services/TableEditSession.cs` 本地暂存，再由 `EditCommandBuilder` / `RelationalBatchWriter` 在一个事务中提交；View 不直接执行 UPDATE / DELETE。

## 构建与测试

- 完整构建 + 离线检查：`powershell -ExecutionPolicy Bypass -File build.ps1`（Release；加 `-Publish` 同时生成 win-x64 单文件）。脚本优先使用仓库 `.tools/dotnet/dotnet.exe`。
- 检查程序是自定义控制台断言器，不是 xUnit，`dotnet test` 无效：`dotnet run --project tests/DbMink.Checks/DbMink.Checks.csproj`。默认离线运行，包含 Avalonia Headless UI 检查，使用测试替身，不依赖真实数据库。
- 发布脚本单测：`python3 -m unittest discover -s scripts/release -p 'test_*.py'`（本机没有 `python3` 时用 `python`）。appcast / 更新说明可单独跑 `python -m unittest scripts.release.test_appcasts`；`test_dmg` 依赖 macOS 符号链接与系统工具，Windows 本地失败通常与改动无关。
- 实库检查需显式传参并设置 `DBMINK_*` 环境变量：`--mysql-live`（可加 `--workbench-only`，需在隔离实例运行，会建删专用测试库）、`--pgsql-live`、`--sqlserver-live`、`--tdengine-live`、`--catalog-live`、`--redis-live`（读 `DBMINK_REDIS_HOST/PORT/USERNAME/PASSWORD/DB/SSL`，仅清理自建前缀测试键）。

## 界面与交互约定

- 弹窗统一使用 `Views/DialogUi.cs`，不要另行拼原生消息框。表单弹窗优先聚焦第一个可编辑输入框；普通确认框的主按钮设置 `IsDefault` 支持 Enter 确认；删除、放弃等危险确认默认聚焦“取消”，避免误按回车。
- 结果表格列使用 `Views/ResultTextColumn.cs`。编辑输入框必须铺满单元格：`GenerateEditingElementDirect` 已清除 Fluent TextBox 的默认内边距/边框，编辑时临时把 `DataGridCell.Padding` 置 0，退出编辑后恢复；不要改回“单元格内再套一个小输入框”的样式。
- 对象树中表/视图的字段收纳在懒加载“字段”子层级：`ObjectNode.IsColumnCategory` + `ColumnTable`，加载逻辑在 `ViewModels/MainViewModel.Columns.cs`。展开表或视图时不得直接查询列。
- 表数据刷新、翻页、排序、筛选使用 `MainViewModel.PageLoading` 与独立 `_pageOperation`，不得用全局 `Busy` 禁用标签栏、连接栏、筛选栏和结果区；用户开始编辑、执行 SQL、切换数据库或发起其他操作时调用 `CancelPageLoad()` 放弃旧请求。`Busy` 仅用于必须阻塞的全局操作（执行 SQL、DDL、导入等）。

## 版本与发布

- 发布只通过 `.github/workflows/release.yml` 手动触发（preflight 校验仓库必须是 `515xmmxl/DbMink`），流水线自动创建 `vX.Y.Z` 标签并发布；标签/发布不可复用，版本号必须递增，不要手工覆盖已有 Release。
- 提交信息遵循 Conventional Commits：`type(scope): 中文描述`（如 `feat(workbench): ...`）。发布更新说明由标签间提交汇总，仅 `feat`/`fix`/`perf`/`refactor`/`style`/`build` 类型会展示给用户。
- `BuildChannel`：Debug 默认 `Development`，数据目录为 `DbMink Dev` 且不检查更新；Release 默认 `Production`。可用 `DBMINK_DATA_DIR` 覆盖数据目录。
- 自动更新：macOS 使用 Sparkle 2.x，Windows 使用 WinSparkle；初始化与未保存内容拦截在 `Services/ApplicationUpdates.cs`，Windows 正式包携带 `updates.json` 与 `WinSparkle.dll`。开发版不检查更新。
- 更新源由 `scripts/release/generate-appcasts.py` 生成并签名：macOS appcast 内嵌 Markdown 更新说明；Windows appcast 的 `releaseNotesLink` 指向 GitHub Pages 上的 `release-notes-v版本号.html`，由 WinSparkle 在更新窗口内直接显示，并声明最低 Windows 10。不要改回跳转 GitHub Release 页面。
- 发布流水线会校验更新说明非空、Pages 上的 appcast 与版本说明页和 Release 资产一致；不要手工覆盖已发布资产或复用标签。发布相关说明同步维护 `docs/自动更新与发布.md`。

## 其他

- 规格变更使用 `openspec/`（spec-driven）：产物用 zh-CN，保留 `SHALL`/`MUST` 等英文结构关键字。
- 功能或交互变更需同步 `docs/用户手册.md` 和 `docs/功能进度.md`；涉及发布/更新流程时同步 `docs/自动更新与发布.md`。优先修改现有文档，不新增一次性说明文件。

## 透明加密文件处理（%TSD-Header-###%）

本机装有透明加密软件（按进程白名单解密），部分文件 Read 工具读到的是密文（`%TSD-Header-###%` 头），但 head/xxd/git show 渠道可读到明文。处理规则：

- **验证渠道**：用 `head -c 999999 <file> | tr -d '\r' | md5sum` 与 `git show HEAD:<file> | tr -d '\r' | md5sum` 对比，确认能读到明文且内容一致；
- **生成明文副本**：经解密渠道把全文读入上下文，再用 Write 工具全新写出（Write 写出的文件不会被加密）；
- **禁止用 cp/重定向从原文件“复制”**——加密驱动会识别数据来源并把新文件重新加密（防解密外流）；
- 仅适用于文本文件且体量可控；二进制文件（图片/压缩包/office 文档）无法经上下文无损重写，需在授权应用内另存。
