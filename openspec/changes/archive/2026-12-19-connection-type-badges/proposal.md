# Proposal

## Why

连接树此前对所有连接使用同一个数据库圆柱图标，仅靠右上角色块区分类型；MySQL 的绿色与 TDengine 的青绿色接近，同时存在多个类型连接时不易一眼分辨。需要在不复制第三方品牌图标的前提下，让不同数据库类型的连接在连接树中明显可辨。

## What Changes

- 连接节点徽标改为类型颜色圆角方块 + 白色类型字母：M（MySQL）、P（PostgreSQL）、S（SQL Server）、T（TDengine）。
- 在连接名称右侧增加类型名称标签（MySQL / PostgreSQL / SQL Server / TDengine），与状态点并列；悬停显示“<类型> 连接”。
- 调整默认类型颜色：MySQL 绿色、PostgreSQL 蓝色、SQL Server 橙色、TDengine 改用紫色，避免与 MySQL 混淆；白字对比度均不低于约 4:1。
- 保留右键“颜色”自定义徽标背景色；自定义颜色不改变类型字母与类型标签。
- 连接信息与搜索路径使用统一的数据库类型显示名。
