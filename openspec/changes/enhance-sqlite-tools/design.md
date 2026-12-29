# Design

1. **附加库**：`SqliteProvider.AttachedAliases` 根据文件名生成合法且不重复的别名（保留字母数字下划线，冲突追加 `_2`）；`OpenAsync` 校验主库与每个附加库文件头并执行参数化转义的 `ATTACH DATABASE`；`SchemaFor` 将 UI 数据库名（主库文件名或别名）映射到 SQLite schema（`main` 或别名）；`Qualified` 仅对非主库加 schema 前缀；元数据改用表值 PRAGMA 函数（`pragma_table_xinfo`、`pragma_index_list` 等）与 `schema.sqlite_master` 支持附加库。对象树在有附加库时展示数据库节点，无附加库保持单文件直接展开对象；ViewModel 负责附加/卸载后的配置保存与树重建。
2. **维护与备份**：`DatabaseDdl.Maintenance` 增加 `integrity`、`quick_check`、`reindex` 动作；`RunTableMaintenanceAsync` 对检查动作查询结果并在对话框中展示；`SqliteProvider.BackupToAsync` 使用 `VACUUM INTO '目标文件'` 并在入口拒绝主库路径或已存在文件。
3. **SQL 触发器与定义编辑**：`SqlScript` 增加 SQLite 触发器状态机：识别语句起始 `CREATE [TEMP] TRIGGER`，在 `BEGIN ... END` 体内（考虑嵌套 `CASE ... END`）不按分号拆分批次，结束时校验缺少 `END;`；`DatabaseDdl.EditSqliteDefinition` 校验新定义必须为对应 `CREATE VIEW/TRIGGER/INDEX` 开头，生成 `BEGIN TRANSACTION; DROP ... IF EXISTS ...; CREATE ...; COMMIT;` 脚本，由 `SqliteProvider.ExecuteScriptAsync` 事务执行并在提交前做外键检查。
4. **生成列**：从 `CREATE TABLE` DDL 解析每个列的 `GENERATED ALWAYS AS (...) [STORED|VIRTUAL]`；`ColumnInfo`/`FieldDefinition` 传递表达式与存储属性；`SchemaTools.ColumnSql` 输出 SQLite 生成列定义；重建表数据复制只包含非生成列；设计器对生成列禁止主键/自增/默认值并参与预览。
5. **发布验证**：使用正式发布参数（win-x64、self-contained、单文件、`IncludeNativeLibrariesForSelfExtract`）输出到临时目录，检查产物包含 `e_sqlite3` 原生库并启动运行无异常。
