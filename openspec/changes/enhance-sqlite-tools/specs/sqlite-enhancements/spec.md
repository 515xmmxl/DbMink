# Spec Delta

## Purpose

为 DbMink 的 SQLite 支持补齐 ATTACH 多文件、维护与备份、触发器与对象定义编辑、生成列支持，并验证单文件发布可用性。

## ADDED Requirements

### Requirement: 附加多个 SQLite 数据库文件

系统 SHALL 允许通过连接右键“附加数据库…”附加一个或多个本地 SQLite 文件，并将路径持久化到连接配置 `AttachedFiles`。连接打开时系统 MUST 校验主库与每个附加文件并执行 `ATTACH DATABASE`，按文件名生成唯一别名。存在附加库时，对象树 SHALL 显示主库与附加库数据库节点，顶部选择器可切换；元数据与数据操作 MUST 针对目标 schema 限定。只读连接 MUST 能以只读方式查询附加库；缺失或非法附加文件 MUST 给出中文错误。用户 SHALL 可右键附加库节点“卸载附加数据库”，仅移出配置而不删除磁盘文件。

#### Scenario: 附加并浏览附加库

- **WHEN** 用户将 `extra.db` 附加到当前 SQLite 连接并展开附加库节点
- **THEN** 对象树显示主库与 `extra` 节点，`extra` 下可读取表、列、索引并打开表数据
- **AND** 对附加库表的更新生成带 `"extra"` schema 前缀的 SQL 并提交成功

#### Scenario: 缺少附加文件

- **WHEN** 连接配置中的附加文件已不存在
- **THEN** 测试连接或打开连接失败并提示附加的 SQLite 数据库文件不存在

### Requirement: SQLite 维护与备份

SQLite 表右键“维护”SHALL 提供完整性检查、快速检查、重建索引、VACUUM 与 ANALYZE；完整性/快速检查结果 MUST 在结果对话框中展示并记录日志。连接右键“备份数据库…”SHALL 使用 `VACUUM INTO` 生成新数据库文件；备份目标 MUST NOT 与当前主库相同或覆盖已存在文件（需确认后删除）。

#### Scenario: 完整性检查

- **WHEN** 用户对健康表执行“完整性检查”
- **THEN** 系统执行 `PRAGMA integrity_check;` 并显示结果 `ok`

#### Scenario: 备份数据库

- **WHEN** 用户选择新路径执行数据库备份
- **THEN** 生成可独立打开且包含已提交数据的备份文件
- **AND** 选择当前数据库文件或已存在文件时被拦截或先确认

### Requirement: SQLite 触发器执行与对象定义编辑

SQL 脚本解析器 MUST 将 `CREATE TRIGGER ... BEGIN ... END;` 作为完整语句批次处理（正确处理嵌套 `CASE ... END`），SQL 编辑器 SHALL 可创建并执行触发器。SQLite 视图、触发器与索引节点右键“编辑定义…”SHALL 展示当前 DDL，保存前校验新定义必须以对应 `CREATE VIEW/TRIGGER/INDEX` 开头，并在单个事务中删除旧对象并按新定义重建，失败 MUST 回滚。

#### Scenario: 编辑触发器定义

- **WHEN** 用户通过“编辑定义…”修改触发器动作并在编辑器中保存
- **THEN** 原触发器被替换，后续触发器事件按新逻辑生效

#### Scenario: 错误定义被拒绝

- **WHEN** 用户对视图提交不是 `CREATE VIEW` 开头的文本
- **THEN** 界面提示定义格式错误且不执行任何语句

### Requirement: SQLite 生成列

系统 SHALL 从 `sqlite_master` 解析生成列的表达式与 STORED/VIRTUAL 属性并在字段元数据中暴露。表设计器 SHALL 提供“生成表达式”与“存储”输入；重建表时生成列 MUST 不参与数据复制并由 SQLite 重新计算；新建表与重建表 MUST 支持生成列，生成列 MUST NOT 同时为主键、自增或带默认值。附加数据库中的表 MUST NOT 在表设计器中修改，并提示使用 SQL 编辑器。

#### Scenario: 重建表保留并更新生成列

- **WHEN** 用户修改生成列表达式并保存设计器重建表
- **THEN** 新表保留生成列定义，原有行按新表达式重新计算
- **AND** 数据复制 INSERT 语句不包含生成列

### Requirement: 单文件发布包含 SQLite 原生库

win-x64 自包含单文件发布产物 MUST 包含 `e_sqlite3` 原生库并可在目标环境启动应用。

#### Scenario: 单文件发布验证

- **WHEN** 使用发布脚本参数生成 win-x64 单文件包
- **THEN** 产物中包含 SQLite 原生库且应用可正常启动
