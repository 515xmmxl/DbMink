# Tasks

## 1. 规格与基础模型

- [x] 1.1 生成 `add-sqlite-support` 规格文档（proposal / design / tasks / spec）。
- [x] 1.2 在 `DbMink.csproj` 添加 `Microsoft.Data.Sqlite 8.0.11` 依赖并验证离线/在线还原与 Release 构建。
- [x] 1.3 `DatabaseKind` 末尾追加 `SQLite`（=5），补全 `DisplayName`（SQLite）、`BadgeLetter`（L）、`DefaultColor`；`ConnectionProfile` 增加 `FilePath`、`ReadOnly`、`ForeignKeys`。
- [x] 1.4 `ConnectionDialog` 增加 SQLite 表单分支：隐藏主机/端口/库名/用户/密码/SSL/连接池/时区/SSH，显示文件路径 + 浏览/新建按钮、只读模式与超时，校验路径并支持测试连接。

## 2. SqliteProvider 元数据与查询

- [x] 2.1 新建 `Providers/SqliteProvider.cs`：连接创建/打开、只读与 `PRAGMA foreign_keys`/`busy_timeout`、错误中文映射、`TestAsync`。
- [x] 2.2 实现 `DatabasesAsync`、`ObjectsAsync`/`ILiteObjectProvider`、`ColumnsAsync`、`IndexesAsync`、`ForeignKeysAsync`、`DefinitionAsync`、`TableInfoAsync`。
- [x] 2.3 实现 `Quote`/`Qualified`/`PageSql`/`BuildBrowse`/`QueryAsync`/`QueryMultipleAsync`（`SqlScript` 拆分）/`ExplainAsync`/`StreamAsync`；`DbProviderFactory` 接入。

## 3. 在线编辑与写入

- [x] 3.1 实现 `IEditableDbProvider.ApplyChangesAsync`：主键定位、无主键 `rowid` 兜底、`WITHOUT ROWID` 仅主键、无键禁编辑；只读拒绝写入。
- [x] 3.2 实现 `ReadValuesAsync`、`InsertRowsAsync`、`Readonly` DML 拦截与导入导出流式写入。
- [x] 3.3 适配 `EditCommandBuilder` / `RelationalBatchWriter` / `TableEditSession` 对 SQLite 键定位与隐藏键列的处理。

## 4. 表设计器重建表

- [x] 4.1 `Services/TableDesign.cs` 增加 SQLite 方言：列类型、DDL 生成、原生 `ALTER` 判定。
- [x] 4.2 实现重建表流程（保存索引/触发器定义、建新表、复制转换数据、替换旧表、恢复自增序列、外键检查、事务回滚、SQL 预览），并在 `ObjectDesignerWindow` 接入 SQLite 表单与危险确认。

## 5. ViewModel / View 适配与 SQL 编辑体验

- [x] 5.1 对象树/数据库选择器/标签上下文对 SQLite 单文件适配，无库与 Schema 层级。
- [x] 5.2 SQL 编辑器补全、关键字高亮、多语句、`EXPLAIN QUERY PLAN`、只读写拦截、右键菜单与对象设计器类型建议适配。
- [x] 5.3 `WorkspaceStore` 与连接修改/删除/刷新流程验证新字段持久化与兼容。

## 6. 测试与文档

- [x] 6.1 在 `tests/DbMink.Checks` 新增 SQLite 离线检查（临时文件库）覆盖元数据、查询、编辑、只读、重建表、错误场景与 UI 头部断言。
- [x] 6.2 更新 `docs/用户手册.md`、`docs/功能进度.md`（如涉及发布流程说明则同步 `docs/自动更新与发布.md`）。
- [x] 6.3 运行 `powershell -ExecutionPolicy Bypass -File build.ps1` 离线检查全部通过，并更新 `openspec` 任务勾选。
