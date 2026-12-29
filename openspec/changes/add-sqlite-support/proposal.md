# Proposal

## Why

DbMink 目前支持 MySQL、PostgreSQL、SQL Server、TDengine 与 Redis，缺少轻量的本地文件数据库 SQLite。SQLite 是桌面应用、移动端与本地开发中最常见的嵌入式数据库之一，用户查看、修改和调试本地 `.db` 文件时不得不切换到其他工具。将其接入现有连接、对象树、数据网格与 SQL 编辑器，可以复用已有的标签页、事务编辑、导入导出与 SSH 之外的本地工作流。

## What Changes

- 连接类型在 `DatabaseKind` 末尾追加 `SQLite`（值为 5），显示名 `SQLite`，徽标字母 `L`，默认色 `#0F80CC`；不将 SQLite 加入 `SqlKinds` 以外的破坏性位置，不改动既有枚举数值。
- `ConnectionProfile` 新增 `FilePath`、`ReadOnly`、`ForeignKeys`（默认开启）字段，旧配置文件反序列化自动取默认值。
- 连接对话框选择 SQLite 后切换为单文件表单：连接名、数据库文件路径 + 「浏览…」/「新建…」、只读模式、超时（映射 `busy_timeout`）、测试连接；隐藏主机、端口、用户名、密码、SSL、连接池、时区与 SSH 隧道。
- 新增独立 `Providers/SqliteProvider.cs` 实现 `IDbProvider`、`IEditableDbProvider`、`ILiteObjectProvider`，使用 `Microsoft.Data.Sqlite`，常量版本 `8.0.11`；不复用 `RelationalProvider` 的 SQL Server 兜底分支。
- 对象树、数据库选择器、标签上下文对 SQLite 只呈现单一逻辑库（文件名），不显示库/Schema 层级；对象来源 `sqlite_master`，列、索引、外键与表信息来自 `PRAGMA`。
- 表数据支持 `LIMIT/OFFSET` 分页、筛选、排序、在线编辑与批量写入；有主键按主键定位，无主键表使用 `rowid` 兜底，`WITHOUT ROWID` 表仅按主键，无可用键时禁编辑并说明原因；只读连接拒绝所有写入并在 Provider 层拦截。
- 表设计器支持 SQLite 方言：新增/删除/重命名列走原生 `ALTER TABLE`，修改列类型、约束、列顺序等通过标准「重建表」流程执行，保存前提供 SQL 预览与危险确认，事务内复制数据并重建索引与触发器，保留自增序列。
- SQL 编辑器支持多语句拆分执行、`EXPLAIN QUERY PLAN`、`PRAGMA`、`VACUUM`/`ANALYZE` 与 SQLite 关键字补全。
- 导入导出通过流式读取与事务批量写入工作。
- 非目标：ATTACH 多文件聚合、SQLCipher 等加密数据库、SSH 隧道、连接池、时区转换、远程 SQLite 服务。

## Impact

- 受影响能力：连接管理与凭据、对象树、元数据、数据浏览与编辑、表设计器、SQL 编辑器与 UI 状态。
- 受影响代码：`Models/Models.cs`、`Views/ConnectionDialog.cs`、`Providers/`、`ViewModels/MainViewModel*.cs`、`Services/TableDesign.cs`、`Views/ObjectDesignerWindow.cs`、`Services/SqlScript.cs`、`Services/SqlCompletion*`、`Services/WorkspaceStore.cs`、离线检查与文档。
- 新增依赖：`Microsoft.Data.Sqlite` `8.0.11`（携带 `SQLitePCLRaw.bundle_e_sqlite3` 本机库），需确认 win-x64 单文件发布可自解压运行。
