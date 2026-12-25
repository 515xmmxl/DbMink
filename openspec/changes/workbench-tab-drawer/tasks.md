# Tasks

## 1. 关闭连接联动关闭标签与未保存三选一

- [x] 1.1 新增 `MainWindow.Closing.cs`，统一关闭标签、批量关闭、退出应用、关闭连接与删除连接的未保存三选一（保存/不保存/取消）流程。
- [x] 1.2 `MainViewModel` 增加 `DisconnectProfileAsync`、按标签提交的 `CommitEditsAsync(QueryTab)` 与删除连接残留标签清理。
- [x] 1.3 关闭连接入口（菜单、快捷键、树右键、Redis 树右键）统一走 `CloseConnectionAsync`，树右键关闭非当前连接不再额外新建标签；验证：离线与无头检查通过。

## 2. 标签类型图标与颜色

- [x] 2.1 新增 `QueryTab.TypeLabel`/`IsRedisTab`/`IsSavedQueryTab`，新增共享 `TabTypeBadgeTemplate` 并在主标签栏与“所有标签”列表复用。
- [x] 2.2 对象树表数据图标统一为琥珀色，表结构页子标签改为紧凑样式；验证：无头检查断言语义徽标可见。

## 3. 表数据右侧详情抽屉

- [x] 3.1 新增 `TableInfoEntry`/`TableInfo`、`IDbProvider.TableInfoAsync`、`TableInfoFormat`，并在 MySQL/PostgreSQL/SQL Server/TDengine 与 SshDbProvider 中实现或优雅降级。
- [x] 3.2 重构结果区为三列布局，新增抽屉 XAML（表详情/DDL/字段信息、刷新、复制 DDL、统计精确行数）与 `MainWindow.TableDrawer.cs` 加载/缓存/取消逻辑。
- [x] 3.3 增加 `AppSettings.TableDrawerOpen/TableDrawerWidth/TableDrawerTab` 持久化，挂接工作区切换、主题/字体设置与表结构刷新；验证：无头检查通过。

## 4. 文档与验证

- [x] 4.1 更新 `docs/用户手册.md`、`docs/功能进度.md`、`docs/更新记录.md` 与 openspec 变更文档。
- [x] 4.2 构建并运行离线检查；验证：0 错误，检查全部通过。
