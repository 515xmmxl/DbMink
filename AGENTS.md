# AGENTS.md

This file provides guidance to the AI agent when working with code in this repository.

## 项目约定

- .NET 8 + Avalonia 11 跨平台数据库桌面工作台。界面文案、文档、注释、提交信息统一使用简体中文。
- 业务核心放在 `ViewModels/`、`Providers/`、`Services/`；`Views/` 只负责界面交互、文件选择、剪贴板。`MainWindow`、`MainViewModel` 按功能拆分 partial 文件，新功能沿用此方式。

## 构建与测试

- 完整构建 + 离线检查：`powershell -ExecutionPolicy Bypass -File build.ps1`（Release；加 `-Publish` 同时生成 win-x64 单文件）。脚本优先使用仓库 `.tools/dotnet/dotnet.exe`。
- 检查程序是自定义控制台断言器，不是 xUnit，`dotnet test` 无效：`dotnet run --project tests/DbMink.Checks/DbMink.Checks.csproj`。默认离线运行，包含 Avalonia Headless UI 检查，使用测试替身，不依赖真实数据库。
- 发布脚本单测：`python3 -m unittest discover -s scripts/release -p 'test_*.py'`（本机没有 `python3` 时用 `python`）。
- 实库检查需显式传参并设置 `DBMINK_*` 环境变量：`--mysql-live`（可加 `--workbench-only`，需在隔离实例运行，会建删专用测试库）、`--pgsql-live`、`--sqlserver-live`、`--tdengine-live`、`--catalog-live`、`--redis-live`（读 `DBMINK_REDIS_HOST/PORT/USERNAME/PASSWORD/DB/SSL`，仅清理自建前缀测试键）。

## 版本与发布

- 发布只通过 `.github/workflows/release.yml` 手动触发（preflight 校验仓库必须是 `515xmmxl/DbMink`），流水线自动创建 `vX.Y.Z` 标签并发布；标签/发布不可复用，版本号必须递增，不要手工覆盖已有 Release。
- 提交信息遵循 Conventional Commits：`type(scope): 中文描述`（如 `feat(workbench): ...`）。发布更新说明由标签间提交汇总，仅 `feat`/`fix`/`perf`/`refactor`/`style`/`build` 类型会展示给用户。
- `BuildChannel`：Debug 默认 `Development`，数据目录为 `DbMink Dev` 且不检查更新；Release 默认 `Production`。可用 `DBMINK_DATA_DIR` 覆盖数据目录。

## 其他

- 规格变更使用 `openspec/`（spec-driven）：产物用 zh-CN，保留 `SHALL`/`MUST` 等英文结构关键字。

## 透明加密文件处理（%TSD-Header-###%）

本机装有透明加密软件（按进程白名单解密），部分文件 Read 工具读到的是密文（`%TSD-Header-###%` 头），但 head/xxd/git show 渠道可读到明文。处理规则：

- **验证渠道**：用 `head -c 999999 <file> | tr -d '\r' | md5sum` 与 `git show HEAD:<file> | tr -d '\r' | md5sum` 对比，确认能读到明文且内容一致；
- **生成明文副本**：经解密渠道把全文读入上下文，再用 Write 工具全新写出（Write 写出的文件不会被加密）；
- **禁止用 cp/重定向从原文件“复制”**——加密驱动会识别数据来源并把新文件重新加密（防解密外流）；
- 仅适用于文本文件且体量可控；二进制文件（图片/压缩包/office 文档）无法经上下文无损重写，需在授权应用内另存。
