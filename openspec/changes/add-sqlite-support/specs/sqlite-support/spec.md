# Spec Delta

## Purpose

为 DbMink 增加单文件 SQLite 数据库连接、对象树与元数据浏览、表数据在线编辑、表设计器重建表以及 SQL 编辑执行能力，离线可验证且不破坏既有数据库类型行为。

## ADDED Requirements

### Requirement: SQLite 连接类型与配置

系统 SHALL 在 `DatabaseKind` 末尾追加 `SQLite`（枚举值 5），显示名 MUST 为 `SQLite`，徽标字母 MUST 为 `L`。`ConnectionProfile` MUST 持久化 `FilePath`、`ReadOnly` 与默认开启的 `ForeignKeys`，旧配置文件缺少这些字段时 MUST 正常加载并取默认值。选择 SQLite 类型时连接对话框 MUST 只显示连接名、数据库文件（含「浏览…」「新建…」）、只读模式与超时，并 MUST 隐藏主机、端口、数据库名、用户名、密码、SSL、连接池、时区与 SSH 隧道。

#### Scenario: 新建 SQLite 连接表单

- **WHEN** 用户在新建连接中选择 SQLite 类型
- **THEN** 表单显示数据库文件输入框与「浏览…」「新建…」按钮、只读模式复选框与超时设置
- **AND** 主机、端口、用户名、密码、SSL、连接池、时区与 SSH 相关字段全部隐藏

#### Scenario: 测试连接与新建文件

- **WHEN** 用户指定不存在的文件路径并点击「新建…」或保存，或对有效 SQLite 文件点击测试连接
- **THEN** 前者在确认后创建空的 SQLite 数据库文件并通过连接测试
- **AND** 后者执行 `SELECT sqlite_version()` 并提示连接成功

#### Scenario: 连接标识展示

- **WHEN** 连接出现在对象树、连接选择器或标题中
- **THEN** 徽标显示蓝色 L 与 SQLite 类型标签，上下文显示连接名与数据库文件名

### Requirement: 对象树与元数据

SQLite 连接在对象树 MUST 仅呈现单一逻辑库（文件名），MUST NOT 显示库或 Schema 层级节点。对象 MUST 来自 `sqlite_master` 并过滤 `sqlite_%` 内部表；列、索引、外键、对象定义与表信息 MUST 通过 `PRAGMA` 与 `sqlite_master` 提供正确结果。

#### Scenario: 浏览表与视图

- **WHEN** SQLite 文件包含普通表 `users`、视图 `v_users` 与内部表 `sqlite_sequence`
- **THEN** 对象树只列出 `users` 与 `v_users` 且类型正确，不显示 `sqlite_sequence`

#### Scenario: 列、索引与外键

- **WHEN** 用户展开 `users` 的字段层级或查看其索引与外键
- **THEN** 字段包含名称、类型、非空、主键与默认值等真实信息
- **AND** 索引与外键与 `PRAGMA index_list` / `PRAGMA foreign_key_list` 一致

### Requirement: 表数据浏览与在线编辑

SQLite 表数据 MUST 使用 `LIMIT/OFFSET` 分页并支持排序与筛选。编辑提交 MUST 优先按主键定位行，无主键普通表 MUST 使用 `rowid` 定位，`WITHOUT ROWID` 表 MUST 仅按主键定位；无法定位行的表 MUST 禁止编辑并说明原因。只读连接 MUST 拒绝全部写入操作。

#### Scenario: 分页与筛选

- **WHEN** 用户打开含 250 行的表并将每页条数设为 100 后翻到第 3 页
- **THEN** 第 3 页只显示剩余 50 行且正确标识没有下一页

#### Scenario: 无主键表与 WITHOUT ROWID 表编辑

- **WHEN** 用户编辑无主键普通表的单元格并提交，或尝试编辑无主键的 `WITHOUT ROWID` 表
- **THEN** 前者通过 `rowid` 正确定位并成功更新
- **AND** 后者被禁止编辑并提示缺少可定位的主键

#### Scenario: 只读连接拦截写入

- **WHEN** 只读模式下尝试执行 UPDATE/DELETE/INSERT 或提交网格编辑
- **THEN** 操作被拒绝并提示当前连接为只读模式，文件内容不变

### Requirement: 表设计器与重建表

SQLite 表设计器 MUST 支持新增列、删除列、重命名列与重命名表等原生 `ALTER TABLE` 操作；修改列类型、约束、主键、列顺序等无法原生完成的操作 MUST 通过重建表流程实现：关闭外键后开启事务，创建新表、复制并转换数据、删除旧表、重命名新表、重建索引与触发器、保留自增序列并执行外键检查。保存前 MUST 展示生成的 SQL 预览与危险确认，事务失败 MUST 全量回滚。

#### Scenario: 修改列类型

- **WHEN** 用户将 `users.age` 从 `TEXT` 修改为 `INTEGER` 并确认 SQL 预览
- **THEN** 系统在单个事务内重建表并保留所有行数据与索引
- **AND** 新表列类型为 `INTEGER`，原有 `sqlite_sequence` 自增值不丢失

#### Scenario: 重建失败回滚

- **WHEN** 数据复制过程中因约束或类型转换失败
- **THEN** 事务回滚，原表结构与数据保持完全不变，并报告失败原因

### Requirement: SQL 执行与方言能力

SQLite 连接 SHALL 支持多语句拆分执行、`EXPLAIN QUERY PLAN`、`PRAGMA`、`VACUUM` 与 `ANALYZE`，标识符 MUST 使用双引号转义；SQL 编辑器补全与高亮 MUST 识别 SQLite 方言；只读连接执行写语句 MUST 被拦截。

#### Scenario: 多语句执行

- **WHEN** 用户在 SQL 编辑器输入两条以分号分隔的语句并执行
- **THEN** 两条语句按顺序执行并展示各自结果集或影响行数

#### Scenario: 执行计划

- **WHEN** 用户对查询执行 Explain
- **THEN** 系统执行 `EXPLAIN QUERY PLAN` 并以表格展示结果

### Requirement: 错误处理与兼容性

打开非 SQLite 文件或加密的 SQLite 文件 MUST 返回明确的中文错误且不崩溃；文件被占用或只读导致写入失败 MUST 给出可理解提示。SQLite 的接入 MUST NOT 改变既有 MySQL、PostgreSQL、SQL Server、TDengine 与 Redis 连接的行为与配置兼容性。

#### Scenario: 打开非数据库文件

- **WHEN** 用户选择扩展名为 `.db` 但内容不是 SQLite 格式的文件进行测试连接
- **THEN** 提示该文件不是有效的 SQLite 数据库或不受支持的加密数据库

#### Scenario: 旧配置兼容

- **WHEN** 应用加载升级前保存的连接配置文件
- **THEN** 原有连接全部正常显示与使用，SQLite 新字段取默认值
