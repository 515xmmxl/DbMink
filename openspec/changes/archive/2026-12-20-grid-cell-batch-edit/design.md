# Design

## Context

- Avalonia 11.2.3 的 DataGrid 原生只有整行选择（`SelectionMode="Extended"`），没有单元格区域选择；编辑由 `ResultTextColumn` 与 `DataGrid.BeginEdit()` 驱动。
- 可编辑表会话集中在 `Services/TableEditSession.cs`，`_editable` 排除生成列、数组/二进制列与大字段预览列；`GetChanges` / `EditCommandBuilder` 负责事务提交与乐观校验。
- 表浏览页与查询结果共用 `MainWindow` 与 `Results` DataGrid；查询页的数据库上下文由 `QueryTab.Connection` 维护，顶部数据库选择器通过 `ChangeDatabase` / `MainViewModel.SelectDatabase` 切换。

## Decisions

### 1. 自建单元格选区层

在 `Views/MainWindow.CellSelection.cs` 维护 `_cellSelection`（`DataRow` + 逻辑列索引集合）、主锚点 `_cellAnchor`、范围终点 `_cellFocus` 与 `_cellSelectionMode`。因为 DataGrid 不支持单元格选区，点击单元格在 Tunnel 阶段拦截并自行更新 `SelectedItem` / `CurrentColumn`；行头点击切回整行模式并清空单元格选区；DataGrid 外部触发的选择变化也会清理单元格选区，兼容原有整行复制/删除逻辑。

- 选中单元格通过 DataGridCell 的 `cell-selected` / `cell-active` 样式类高亮，与新增绿色/修改黄色标记并存。
- 列头右键在 `ContextRequested` Tunnel 中识别列并选择当前页整列，使用 `PlacementMode.Pointer` 打开共享右键菜单。
- 键盘方向键 / `Shift+方向键` 移动或扩展选区；`Ctrl+A` 全选当前页；`Esc` 清空选区；`Ctrl+C` / `Ctrl+V` 非编辑态复制/粘贴选区。

### 2. 编辑手势与类型校验

- `F2` 通过快捷键目录动作 `data.editCell` 调用 `EditCurrentCell`；双击由单元格指针处理调用 `BeginEditingCell`；选中单元格后的 `TextInput` 进入编辑并将输入文本写入编辑控件。
- 编辑控件中 `Enter` / `Tab` / `Esc` 在 `Results` Tunnel 处理：先 `FlushGridEdits()` 提交，再移动活动单元格；无效输入不写入 DataRow。
- 只读列通过 `TableEditSession.ColumnReadOnlyReason` 给出统一中文原因，状态栏与日志复用。

### 3. 批量操作与原子校验

`TableEditSession` 新增 `SetValues`、`SetNullCells`、`FillDown`，使用 `DataValues.ForColumn` 按 `Kind` 转换；先完整校验所有单元格再通过 `Data.BeginLoadData()` 批量写入并一次性通知，避免半途修改。只读列跳过并计数；不可为 NULL 的字段在“设置值/粘贴”中作为整体失败返回，在“设为 NULL”中跳过并计数。`GridClipboard` 负责 TSV 引号、换行、空单元格与 `NULL` 占位解析/格式化。

### 4. 查询页数据库切换

`MainWindow.ChangeDatabase` 仅在当前处于表列表或表浏览页时调用 `ShowTableCatalog()`；查询页切换只调用 `SelectDatabase` 更新当前 `QueryTab.Connection` 并清空旧结果，停留在查询页，后续执行使用新数据库。
