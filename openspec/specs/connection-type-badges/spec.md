# connection-type-badges Specification

## Purpose

让对象树中的不同数据库连接一眼可区分，同时保留自定义连接颜色的能力。

## Requirements

### Requirement: 连接类型标识

对象树中的连接节点 SHALL 显示数据库类型专属标识：类型颜色徽标（含类型字母）、类型名称标签与连接状态点。类型字母、名称与默认颜色 MUST 在 MySQL、PostgreSQL、SQL Server、TDengine 之间互不相同；用户自定义连接颜色 MUST 只覆盖徽标背景色，不得隐藏类型字母与名称标签。徽标与类型标签 MUST 提供包含数据库类型的提示文本。

#### Scenario: 同时展示多个类型连接

- **WHEN** 连接树同时包含 MySQL 与 TDengine 连接
- **THEN** 两个连接分别显示绿色 M 徽标与紫色 T 徽标，以及 MySQL 与 TDengine 类型标签

#### Scenario: 自定义连接颜色

- **WHEN** 用户通过右键“颜色”为连接设置自定义颜色
- **THEN** 徽标背景使用自定义颜色，类型字母与类型标签保持不变

#### Scenario: 类型显示名

- **WHEN** 用户查看连接信息、命令列界面标题或在对象搜索中看到连接类型
- **THEN** 数据库类型显示为 MySQL、PostgreSQL、SQL Server 或 TDengine，而不是枚举名 SqlServer
