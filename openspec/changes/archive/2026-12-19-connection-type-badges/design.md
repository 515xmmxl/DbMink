# Design

## Context

- 对象树模板位于 `MainWindow.axaml` 的 `ObjectTree`，连接节点原模板是 18×18 颜色方块内放通用数据库圆柱路径，行布局为 `18,*,Auto`（图标、名称、状态点）。
- 连接默认颜色与标签由 `MainViewModel.Databases.cs` 的 `ConnectionIconColor`、`ConnectionNodeLabel` 计算；颜色修改通过 `SaveConnectionPreferencesAsync` 刷新 `IconColor` 并持久化。
- 开关及界面变化通过 Avalonia Headless 检查验证，不能引入新的图片资源或第三方品牌图形。

## Decisions

### 1. 类型字母徽标替代通用圆柱图标

`DatabaseKind` 增加扩展方法集中维护显示名、徽标字母与默认颜色：

| 类型 | 徽标字母 | 类型标签 | 默认颜色 |
| --- | --- | --- | --- |
| MySQL | M | MySQL | `#2A8F5F` |
| PostgreSQL | P | PostgreSQL | `#3E7FBF` |
| SqlServer | S | SQL Server | `#BF6618` |
| TDengine | T | TDengine | `#7C5CD6` |

徽标调整为 20×20、圆角 5，内含白色粗体 11.5px 字母；颜色仍绑定 `IconColor`，因此用户自定义颜色继续生效，类型字母由 `ObjectNode.ConnectionBadgeText` 从 `Profile.Kind` 计算。TDengine 默认色由青绿色改为紫色，拉开与 MySQL 绿色的色相差异；四个默认色均按白色字母对比度挑选。

### 2. 名称右侧类型标签与状态点

行布局改为 `20,*,Auto,Auto`：图标徽标、连接名称、类型标签、连接状态点。类型标签是高度 16 的圆角胶囊（`ChipBackground` 背景、`MutedText` 文字、9.5px SemiBold），绑定 `ConnectionKindLabel`，仅在连接节点可见；徽标与标签均带 `ConnectionTooltip`（如“TDengine 连接”）。名称过长时仍由名称列省略，标签保持可见。

### 3. 显示名统一

`ConnectionKindLabel`、连接信息对话框“连接类型”、命令列界面标题与对象搜索路径统一使用 `DatabaseKind.DisplayName()`（如“SQL Server”），不再直接暴露枚举名 `SqlServer`。已有 `Connections`/`Nodes` 的刷新路径仍更新 `Label` 与 `IconColor`，标签与类型字母随 `Profile.Kind` 计算，无需额外持久化字段。
