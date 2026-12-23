# Spec Delta

## Purpose

为 DbMink 增加安全、可离线验证的 Redis 单机连接、Key 分页浏览与编辑以及命令行执行能力，与现有 SQL 工作台隔离而不互相干扰。

## ADDED Requirements

### Requirement: Redis 连接配置与逻辑库树

系统 SHALL 提供 `Redis` 连接类型（默认端口 `6379`），支持密码或 ACL 用户名密码、SSL 与 SSH 隧道连接，并沿用密码与 SSH 凭据的加密存储和加密备份。连接打开后左侧对象树 SHALL 只列出服务器支持的逻辑库（如 `db0`～`db15`），MUST NOT 在树中列出具体 Key。配置保存时 `DatabaseKind` 枚举数值 MUST 保持既有类型不变，新类型值 SHALL 追加在枚举末尾。

#### Scenario: Redis 连接表单默认值

- **WHEN** 用户在新建连接中选择 Redis 类型
- **THEN** 端口默认 `6379`，显示可留空的 ACL 用户名与密码输入，隐藏 Windows 身份验证、连接池上下限与 SQL 专属选项

#### Scenario: 逻辑库数量与回退

- **WHEN** 服务器逻辑库数量为 4，或服务器拒绝读取库数配置
- **THEN** 前者树中仅列出 `db0`～`db3`；后者安全回退列出 `db0`～`db15`

### Requirement: 按库 Key 浏览标签页与分批扫描

系统 SHALL 在双击逻辑库时打开或复用 `Key 浏览 · dbN` 工作区真标签页，页内左侧为 Key 列表、右侧为选中 Key 详情。Key 列表 MUST 使用非阻塞分批扫描（SCAN）按用户触发加载更多，MUST NOT 自动全量扫描或使用 `KEYS *` 扫库；列表 SHALL 支持通配匹配、类型筛选与按 `:` 分隔符分组折叠。

#### Scenario: 打开与复用浏览标签

- **WHEN** 用户连续两次双击 `db2` 逻辑库节点
- **THEN** 标签栏只存在一个“Key 浏览 · db2”标签并被聚焦，左侧显示 Key 列表

#### Scenario: 分批加载与过滤

- **WHEN** 用户输入匹配串并选择 Hash 类型筛选，随后点击“加载更多”
- **THEN** 列表仅追加符合匹配与类型条件的 Key，并显示已加载数量与是否还有未扫描数据

### Requirement: 五种基础类型与有效期的安全编辑

系统 SHALL 支持 String、Hash、List、Set、Sorted Set 的分页查看与增删改。集合类数据 MUST 按页读取而非一次拉取全量。覆盖写 String 时若用户未修改 TTL，系统 MUST 保留原有效期。修改 TTL 仅接受大于等于 1 的整数秒，设为永久使用独立操作；有效期显示 MUST 区分永久（-1）与不存在（-2）。

#### Scenario: 保留原有效期写值

- **WHEN** 一个剩余有效期 3600 秒的 Key 仅修改值并保存
- **THEN** 新值立即写入且原有效期保持不变成永久

#### Scenario: TTL 非法输入拦截

- **WHEN** 用户输入 0、负数或非数字作为有效期并点击应用
- **THEN** 界面提示需输入大于等于 1 的整数秒数，不向服务器发送修改

#### Scenario: List 下标原子操作

- **WHEN** 对含重复元素的 List 按指定下标插入或删除元素
- **THEN** 操作原子生效，其他元素相对顺序保持不变，不发生重复值误删或插错位置

### Requirement: 外部状态变化与不支持类型的降级

对已有 Key 的写操作 MUST 原子校验其仍存在且类型匹配，不得在 Key 已被外部删除时静默重建残缺新键。浏览到一期未支持的类型（如 Stream）时界面 MUST 降级展示类型说明并提供跳转命令行入口，不得报错中断。

#### Scenario: 外部删键后保存

- **WHEN** 查看中的 Key 被外部删除后用户点击保存
- **THEN** 界面提示该 Key 已不存在且不重新创建该 Key

#### Scenario: 外部改类型后操作

- **WHEN** 查看中的 Hash 被外部改为 String 后用户执行写操作或刷新
- **THEN** 界面提示键类型已变化并按最新 String 类型重新加载展示

### Requirement: 二进制与预览隔离

Key 和值包含非 UTF-8 二进制字节时，系统 SHALL 安全以转义文本提示并提供只读 HEX 预览，不得抛出异常。JSON 美化与 HEX 预览 MUST 为只读展示，仅切换预览格式 MUST NOT 将原值标记为未保存修改或把格式化字符写回 Redis。

#### Scenario: 切换预览格式

- **WHEN** 用户只在文本、JSON 美化和 HEX 预览之间切换而不编辑内容
- **THEN** 标签页不出现未保存脏标记，非 JSON 文本仅提示无法美化且保持原文本

### Requirement: Redis 命令行独占会话与执行

每个命令行标签页 MUST 使用独占会话连接执行命令，使其在当前库选择（SELECT）与多命令事务行为上与独立 CLI 一致。界面顶部 SHALL 显示当前库号，执行成功的 `SELECT n` 后 MUST 更新为 `dbn`。解析器 SHALL 支持单双引号、空字符串与转义参数；多行命令 SHALL 依次执行，单条失败 MUST NOT 中止后续命令执行；错误回复 SHALL 以错误样式展示原始错误信息。

#### Scenario: SELECT 切库同步

- **WHEN** 用户在命令行成功执行 `SELECT 3`
- **THEN** 当前标签后续命令在 `db3` 执行且界面顶部显示 `db3`

#### Scenario: 多行含失败继续执行

- **WHEN** 用户粘贴两行命令且第一行语法错误、第二行为 `PING`
- **THEN** 第一条显示错误原文，第二条仍执行并显示结果，标签页保持可用

### Requirement: 长耗时命令停止与危险命令保护

命令行执行中用户点击停止后，客户端 SHALL 立即停止等待并提示已取消，恢复后可继续执行下一条命令。执行 `FLUSHALL`、`FLUSHDB`、`SHUTDOWN` 或 `KEYS` 前 MUST 弹中文二次确认，取消时不得向服务器发送；普通只读命令 MUST NOT 弹确认。

#### Scenario: 取消长命令后继续

- **WHEN** 长耗时命令执行中用户点击停止，随后输入 `PING` 执行
- **THEN** 先提示已取消，随后 `PING` 正常返回结果，旧请求迟到结果不混入新结果

#### Scenario: 清库命令确认取消

- **WHEN** 用户输入 `FLUSHDB` 并在确认框点击取消
- **THEN** 不向服务器发送任何命令，库内数据不变

### Requirement: 密码脱敏、即时生效与草稿保护

`AUTH` 等命令的密码参数在界面回显、历史与消息日志（含持久化日志）中 MUST 以 `****` 掩码呈现。可视化修改 SHALL 立即写入 Redis，Redis 标签下 MUST NOT 显示 SQL 编辑器或“提交变更/撤销变更”批量按钮。详情存在未保存修改时切换选中 Key 或关闭/切换标签 MUST 提供“保存、放弃或取消”选择。

#### Scenario: AUTH 密码不落明文

- **WHEN** 用户执行 `AUTH secret123`
- **THEN** 执行历史、结果回显与本地消息日志均只显示 `AUTH ****`，不出现 `secret123`

#### Scenario: 未保存修改三选一

- **WHEN** 用户修改 String 文本未保存便点击另一个 Key
- **THEN** 弹出保存/放弃/取消选项；选取消时保持原 Key 与原输入内容，选保存且成功后切换到新 Key

### Requirement: 类型共存与 SQL 功能隔离

新增 Redis 后，既有四种 SQL/时序类型的连接徽标、类型名称与默认颜色 MUST 仍保持互不相同且新增 Redis 与其互不相同。SQL 专属分页、浏览、DDL、导出与 SQL 工具栏/菜单入口 MUST 只对 SQL 类型开放，不得对 Redis 连接或 Redis 标签生效。

#### Scenario: 五种连接类型标识

- **WHEN** 同时存在五种数据库类型连接节点
- **THEN** 五个徽标字母、类型名称与默认颜色互不相同（Redis 为 `R`、`Redis`、红色）

#### Scenario: Redis 标签隐藏 SQL 工具栏

- **WHEN** 用户打开 Redis Key 浏览或命令行标签
- **THEN** SQL 编辑器、SQL 运行/格式化按钮及批量提交栏均不显示，新建库/表等 SQL 菜单项禁用或隐藏
