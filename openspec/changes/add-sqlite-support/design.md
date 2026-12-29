# Design

## 核心决策

1. **驱动**：`Microsoft.Data.Sqlite 8.0.11`，与 `net8.0` 对齐；显式引用 `SQLitePCLRaw.bundle_e_sqlite3` 随包提供 `e_sqlite3` 原生库，发布脚本已开启 `IncludeNativeLibrariesForSelfExtract=true`。
2. **独立 Provider**：新增 `SqliteProvider`，不复用 `RelationalProvider`。后者 `CreateConnection` 的 `_ => SqlConnection` 兜底、MySQL/PostgreSQL/SQL Server 专属分支会误伤 SQLite；`DbProviderFactory` 对 `SQLite` 直接返回 `SqliteProvider`。
3. **单文件语义**：`DatabasesAsync` 返回单一逻辑库 `main`（界面显示文件名）；`ObjectsAsync` 从 `sqlite_master` 读取 `table`/`view`/`index`/`trigger`，过滤 `sqlite_%` 内部对象；列来自 `PRAGMA table_xinfo`，索引来自 `PRAGMA index_list` + `PRAGMA index_info`，外键来自 `PRAGMA foreign_key_list`，定义来自 `sqlite_master.sql`，表信息由 `PRAGMA` 组合。
4. **标识符与分页**：标识符使用双引号转义（`"` 内双写）；`Qualified` 仅返回表名；分页 `LIMIT n OFFSET m` 并沿用 `probeNext` 探测下一页；排序/筛选复用现有 `TableFilter` / `BrowseSort` 机制。
5. **执行语义**：连接串 `Data Source=<path>;Mode=ReadWriteCreate|ReadOnly;Pooling=<bool>`；打开后对读写连接设置 `PRAGMA foreign_keys`（受配置控制）与 `PRAGMA busy_timeout`（`Timeout * 1000` 毫秒）；多语句经 `SqlScript` 拆分逐条执行；`ExplainAsync` 使用 `EXPLAIN QUERY PLAN`；取消查询通过 `SqliteConnection.Cancel()`/重开连接处理。
6. **只读与写入拦截**：只读连接在 `OpenAsync` 使用 `Mode=ReadOnly`，Provider 层在任何写操作（`ApplyChangesAsync`、`InsertRowsAsync`、DML 语句）前抛 `InvalidOperationException("当前连接为只读模式。")；SQL 编辑器对只读连接禁用写语句执行并由 Provider 兜底。
7. **在线编辑定位**：优先使用主键列生成 `WHERE` 定位；无主键普通表以隐藏 `rowid` 定位（浏览 SQL 追加 `rowid` 隐藏列或按查询取键值）；`WITHOUT ROWID` 表必须依赖主键；无主键且无 `rowid` 的表界面禁编辑并说明原因。批量写入与单表提交沿用 `EditCommandBuilder` / `RelationalBatchWriter` 生成的 UPDATE/DELETE/INSERT。
8. **表设计器重建表**：`ADD COLUMN` / `DROP COLUMN` / `RENAME COLUMN` / `RENAME TABLE` 原生执行；修改列类型、约束、主键、顺序，或删除被索引/约束引用列时走重建流程：
   - 先在事务外记录并关闭外键（`PRAGMA foreign_keys = OFF`），随后 `BEGIN IMMEDIATE`；
   - 依据 `PRAGMA table_xinfo` 与目标定义生成新表名（临时名），`CREATE TABLE` 新表；
   - `INSERT INTO 新表 SELECT 转换后列 FROM 旧表` 复制数据（列映射与类型转换，失败回滚并报告）；
   - `DROP TABLE` 旧表，`ALTER TABLE 新表 RENAME TO 旧名`；
   - 重建索引与触发器（从 `sqlite_master.sql` 保存的定义重建），保留 `sqlite_sequence` 中自增值；
   - 若表被其他表外键引用且 `PRAGMA foreign_keys` 先前开启，执行 `PRAGMA foreign_key_check`，检查失败则回滚；
   - 提交后恢复外键设置；整个流程封装为单个事务，失败全量回滚。
   - 保存前显示生成的 SQL 预览与危险确认（默认聚焦取消），提示类型转换可能造成数据截断或失败。
9. **UI 与上下文**：连接对话框按 `Kind` 显隐字段；对象树连接下直接显示对象分类，不显示逻辑库/Schema 节点；`ContextLabel` 使用连接名 + 文件名；数据库选择器固定显示文件名或「main」；SQL 菜单、工具项按 SQLite 能力显示（无统计信息更新等 SQL Server 专属项）；`QueryBuilder` 已用 `LIMIT` 保持兼容。
10. **错误处理**：打开前校验文件存在（读写/只读均要求存在；新建模式允许不存在并创建空文件），检查文件头 `SQLite format 3\0` 识别非数据库与加密库（`SqliteException` 消息含 "file is not a database"/"encrypted" 时给出「不支持加密的 SQLite 数据库文件」）；只读文件被外部占用、`database is locked`、只读目录等给出中文友好提示。
11. **持久化兼容**：`DatabaseKind.SQLite = 5` 追加枚举末尾；`ConnectionProfile` 新字段为普通属性并给默认值，旧 JSON 缺字段可正常加载；敏感字段沿用现有加密逻辑，SQLite 无密码字段。
12. **测试**：离线检查使用临时目录中真实 SQLite 文件（不依赖外部服务）验证连接、元数据、查询、编辑、重建表、只读与错误场景；UI Headless 检查覆盖连接对话框显隐、字段默认值与徽标/显示名断言。
