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
- 更新源由 `scripts/release/generate-appcasts.py` 生成并签名：macOS appcast 内嵌 Markdown 更新说明；Windows appcast 的 `releaseNotesLink` 指向 GitHub Pages 上的 `release-notes-v版本号.html`，由 WinSparkle 在更新窗口内直接显示，并声明最低 Windows 10。不要改回跳转 GitHub Release 页面。配置 `GITEE_OWNER` 变量后，流水线额外生成 Gitee 版 appcast（安装包与说明页链接指向 Gitee Release）并维护固定 `stable` 发行版；安装包内置 Gitee 更新源。
- 发布流水线会校验更新说明非空、Pages 上的 appcast 与版本说明页和 Release 资产一致；不要手工覆盖已发布资产或复用标签。发布相关说明同步维护 `docs/自动更新与发布.md`。

## 其他

- 规格变更使用 `openspec/`（spec-driven）：产物用 zh-CN，保留 `SHALL`/`MUST` 等英文结构关键字。
- 功能或交互变更需同步 `docs/用户手册.md` 和 `docs/功能进度.md`；涉及发布/更新流程时同步 `docs/自动更新与发布.md`。优先修改现有文档，不新增一次性说明文件。

## 透明加密文件处理（%TSD-Header-###%）

本机装有透明加密软件（按进程白名单 + 文件扩展名加解密）。目标：**AI 生成/修改的交付文件落在本机磁盘上必须是明文**（资源管理器无锁图标，原始字节不是 `%TSD-Header-###%`），换到没有加密软件的电脑也能正常使用。

注意：bash/python/powershell 等程序读取时会被驱动透明解密，某个渠道读到明文**不代表**磁盘上是明文。验证必须用未经透明解密的原始视角：
- **文本文件**：用 Read 工具读取应直接显示正常明文（不能是 `%TSD-Header-###%` 或 NUL/乱码警告）；git 仓库内可辅以 `git diff -- <file>` 不应出现 `Binary files differ`；
- **Office / 二进制文件**：`cmd //c type <file> | xxd | head -1` 首字节应为真实格式头（如 xlsx 为 `50 4b 03 04` / `PK`），不能是 `%TSD-Header-###%`；`cmd //c dir <file>` 字节数应与实际大小一致（密文会按 4KB 对齐膨胀，如 6805 字节变成 12288 字节）；资源管理器无锁图标。

### 文本文件（.md/.java/.vue/.yml/.sql 等）

- **读取密文**：用 `head -c 999999 <file> | tr -d '\r'` 或 `git show HEAD:<file>` 读取，并可用 `md5sum` 核对一致；
- **生成明文**：经解密渠道把全文读入上下文，再用 **Write 工具全新写出**（只有 Write 工具重写能稳定保持明文；实测 python/bash/cmd 直接写 `.md` 会被驱动延迟重新加密，禁止使用）；旧文件是密文时 Write 会因 NUL 字节拒绝覆盖，先 `rm` 再 Write；
- **禁止用 `cp`/重定向从加密原文件“复制”**——加密驱动会识别数据来源并把新文件重新加密；也**不要用 `cmd echo` / `cmd copy` 生成 `.md`**（实测会把 `.md` 加密成密文）。

### 二进制 / Office 文件（.xlsx/.xls/.docx 等）

- 无法经文本上下文无损重写；也**不能**直接用 python/openpyxl 写到 `.xlsx`——加密驱动按扩展名加密，磁盘上会变成 `%TSD-Header-###%` 密文（有锁图标、体积按 4KB 膨胀）；
- **正确做法**：先生成到未受保护扩展名的临时文件（如 `.zip`；xlsx 本身就是 zip 容器，openpyxl 直接 `wb.save('.build.zip')`），再用 `cmd.exe` 复制改名为目标文件（cmd 对 `.xlsx` 写盘不经加密），最后删除临时文件：

  ```bash
  cmd //c copy /y .build.zip 目标文件.xlsx
  ```

- 其他二进制文件（图片/压缩包等）同理：先在非受控扩展名生成明文，再用 `cmd //c copy` 改为目标名，或在授权应用内另存；
- 完成后必须按上面的 `cmd //c type` / `cmd //c dir` 方式验证原始字节与大小，确认磁盘上确实是明文。
