# Proposal

## Why

首个 SQLite 版本只覆盖单文件基础浏览、编辑与表设计。用户在日常使用中仍需要 Navicat / DB Browser for SQLite 等工具的常用能力：同时附加多个数据库文件、数据库完整性检查与备份、在编辑器中创建触发器及修改视图/触发器/索引定义、以及设计器支持生成列。这些能力都基于现有 SQLite Provider，补全后可以覆盖本地 SQLite 维护的常见场景。

## What Changes

- **ATTACH 多文件**：`ConnectionProfile.AttachedFiles` 持久化附加文件列表；连接时按文件名生成唯一别名执行 `ATTACH DATABASE`；对象树在有附加库时显示主库与各附加库数据库节点，顶部选择器可切换；右键连接“附加数据库…”，右键附加库“卸载附加数据库”；元数据与编辑语句按 schema 限定附加库对象。
- **维护与备份**：SQLite 表维护菜单增加完整性检查、快速检查、重建索引（REINDEX）；检查结果在对话框中展示；连接右键“备份数据库…”使用 `VACUUM INTO` 生成备份文件并拒绝覆盖当前主库或已存在目标。
- **触发器与定义编辑**：`SqlScript` 对 SQLite `CREATE TRIGGER ... BEGIN ... END;` 保持完整批次，编辑器可创建并执行触发器；SQLite 视图/触发器/索引右键“编辑定义…”展示并校验 DDL，保存时在事务中 DROP + CREATE 替换，失败回滚。
- **生成列**：解析 `sqlite_master` 中的生成列表达式与 STORED/VIRTUAL 属性；表设计器增加“生成表达式”“存储”列；重建表时生成列不参与数据复制并由 SQLite 重新计算；新建表/重建表均可更新生成表达式。
- **单文件发布验证**：验证 win-x64 单文件自包含发布包可正常打包 `e_sqlite3` 原生库并启动应用。
- 非目标：加密 SQLite 数据库、SSH 隧道、附加库上的表设计器修改（SQL 编辑器仍可操作）。
