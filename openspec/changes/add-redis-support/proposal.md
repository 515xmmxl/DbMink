# Proposal

## Why

DbMink 目前支持 MySQL、PostgreSQL、SQL Server 与 TDengine，缺少 Redis 支持。用户在日常开发与运维中需要查看缓存键、修改五种基础类型与有效期、执行 Redis 命令；切换到独立 Redis 工具会重复维护连接凭据、SSH 隧道和两套桌面操作习惯。

## What Changes

- 连接类型新增 `Redis`（追加在 `DatabaseKind` 末尾值为 4，默认端口 `6379`、徽标 `R`、默认色 `#DC382D`），支持密码或 ACL 账号密码、SSL、SSH 隧道与凭据加密存储。
- 左侧连接树只展示逻辑库（如 `db0`～`db15`），不展示海量具体 Key；双击逻辑库打开或复用 `Key 浏览 · dbN` 真标签页。
- 新增 `Key 浏览` 工作区标签：分批扫描（`SCAN`）与加载更多、通配匹配与类型筛选、按 `:` 分隔符分组折叠；支持 String / Hash / List / Set / Sorted Set 分页查看与增删改、TTL 查看与修改、新建/重命名/复制名称/删除 Key、文本 / JSON 美化预览 / HEX 只读预览及未保存草稿三选一提醒。
- 新增 `命令行` 工作区标签：每个命令行标签独占专用会话连接，支持当前逻辑库显示与 `SELECT` 同步、标准引号解析、多行顺序执行、命令补全与历史、耗时与分类结果展示、停止等待后重建会话、危险命令确认与 `AUTH` 脱敏。
- 新增独立数据接口 `IRedisSession` / `IRedisConsoleSession` 与工厂 `IRedisSessionFactory`（StackExchange.Redis 2.13.26 实现），不进入关系型 `IDbProvider`；浏览操作使用共享多路复用会话且不占用全局单任务 `Busy`。
- 调整 SQL 专属菜单/工具栏/快捷键/测试遍历对 `DatabaseKind` 的假设，使 SQL 专属逻辑只作用于 `SqlKinds`；徽标断言由 4 类更新为 5 类。
- 非目标：Stream 可视化编辑、Pub/Sub、慢日志、MONITOR、哨兵/集群、Redis Stack 模块专属编辑器、MessagePack 解码与导入导出工具（详见 `specs/features/redis-support.md`）。
