# DbMink

基于 Avalonia UI、AvaloniaEdit 和 .NET 8 的跨平台数据库桌面工作台。按《多数据库桌面管理工具需求文档》实现，采用数据库管理工具通用的连接树、查询页与结果表格布局，专注于常用数据库与简单便捷的日常操作，支持 MySQL、PostgreSQL、SQL Server、TDengine 3.x 和 Redis（五种基础类型浏览编辑、TTL 与独立命令行）。

当前版本 **0.1.0**。各功能范围与实库验收状态见 [功能进度](docs/功能进度.md)，完整使用说明见 [用户手册](docs/用户手册.md)，分层与扩展入口见 [架构说明](docs/架构说明.md)。

## 启动

安装版本：从 GitHub Releases 下载 macOS DMG 或 Windows 安装包（由发布流水线构建，详见 [自动更新与发布](docs/自动更新与发布.md)）。

从源码运行：双击根目录 `run.cmd`。脚本优先使用项目 `.tools/dotnet` 中的 SDK，也可使用系统 .NET 8 SDK。

```powershell
dotnet run --project src/DbMink/DbMink.csproj
dotnet run --project tests/DbMink.Checks/DbMink.Checks.csproj
```

完整构建和离线检查：`powershell -ExecutionPolicy Bypass -File build.ps1`；增加 `-Publish` 同时生成 Windows x64 自包含单文件程序（输出到 `artifacts/win-x64`）。其他平台可用 `publish.ps1 -Runtime <RID>` 本地发布。开发依赖通过 NuGet 还原，需要网络。

## 文档

- [用户手册](docs/用户手册.md)：面向终端用户的完整使用说明（应用内“帮助 → 使用手册”同源）。
- [功能进度](docs/功能进度.md)：模块实现范围、待验收项与已知限制。
- [架构说明](docs/架构说明.md)：分层、关键流程、扩展入口与设计边界。
- [更新记录](docs/更新记录.md)：版本变更摘要。
- [自动更新与发布](docs/自动更新与发布.md)：安装包、签名、Sparkle / WinSparkle 更新源与发布流程。
- [多数据库桌面管理工具需求文档](docs/多数据库桌面管理工具需求文档.md)：V1.0 需求与版本规划。
- [AGENTS.md](AGENTS.md)：构建测试命令与仓库协作约定。

## 项目结构

```text
src/DbMink/
  Models/       连接、对象、查询页、设置模型
  Providers/    统一接口、Provider 工厂、关系型驱动与 TDengine REST
  Services/     加密持久化、SQL 高亮 / 格式化 / 补全、结果适配、编辑会话与参数化命令生成
  ViewModels/   异步任务、查询执行、导航与分组业务
  Views/        Avalonia 窗口、交互与系统文件选择器
tests/DbMink.Checks/  可直接执行的回归检查和 Avalonia Headless UI 检查
```

核心业务位于 ViewModel / Provider / Service，文件选择、剪贴板和编辑器交互位于 View。后台任务支持取消，并统一记录中文错误前缀与数据库原始错误内容。

## 验证

默认离线检查包含 Avalonia Headless UI 检查，使用测试替身，不依赖真实数据库。可设置 `DBMINK_PREVIEW` 和 `DBMINK_TABLE_PREVIEW` 为 PNG 文件的绝对路径，让检查程序保存查询页和表浏览页的渲染图。

实库检查需显式传参并设置 `DBMINK_*` 环境变量：`--mysql-live`（可加 `--workbench-only`，需在隔离实例运行，会建删专用测试库）、`--pgsql-live`、`--sqlserver-live`、`--tdengine-live`、`--catalog-live`。运行示例：

```powershell
dotnet run --project tests/DbMink.Checks -- --mysql-live --workbench-only
```

发布脚本单测：`python3 -m unittest discover -s scripts/release -p 'test_*.py'`。

## 本地开发版

Debug 构建自动标记为开发版，使用独立数据目录 `DbMink Dev`，且不启用自动更新。macOS 可直接运行源码：

```sh
scripts/dev/run-macos.sh
```

需要独立的应用图标和菜单栏名称时，生成 `DbMink Dev.app`（bundle id 为 `com.dbmink.dbmink.dev`）：

```sh
scripts/dev/package-macos-dev.sh            # 输出到 artifacts/macos-dev/
scripts/dev/package-macos-dev.sh --install  # 同时安装到 ~/Applications
```

开发版永远不会写入 `/Applications/DbMink.app`；正式版仍通过发布流水线或 DMG 安装与更新。

## 安装包与自动更新

GitHub Actions（`发布生产版本` workflow）支持生成 macOS ARM64 / Intel DMG、Windows x64 EXE 安装包，并通过 Sparkle / WinSparkle 从 GitHub Releases 更新。签名密钥、Apple 公证配置与发布步骤见 [自动更新与发布](docs/自动更新与发布.md)。
