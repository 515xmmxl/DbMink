using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DbMink.Models;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private QueryTab? _shownRedisConsoleTab;
    private bool _renderingRedisConsole;
    private readonly HashSet<RedisConsoleState> _subscribedRedisConsoleStates = new();
    private readonly Dictionary<QueryTab, int> _redisHistoryCursors = new();

    private bool _redisConsoleInputHooked;
    private void ShowRedisConsoleTab(QueryTab tab)
    {
        if (RedisConsolePanel is null || !tab.IsRedisConsoleTab) return;
        _shownRedisConsoleTab = tab;
        if (!_redisConsoleInputHooked)
        {
            _redisConsoleInputHooked = true;
            RedisConsoleInput.AddHandler(InputElement.KeyDownEvent, RedisConsoleInputKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        var state = _vm.GetRedisConsole(tab);
        if (_subscribedRedisConsoleStates.Add(state))
            state.Changed += () =>
            {
                if (ReferenceEquals(_shownRedisConsoleTab, tab) && RedisConsolePanel.IsVisible)
                    RenderRedisConsole(tab);
            };

        _renderingRedisConsole = true;
        try
        {
            if (RedisConsoleInput.Text != state.Input) RedisConsoleInput.Text = state.Input;
        }
        finally { _renderingRedisConsole = false; }
        RenderRedisConsole(tab);
    }

    private void RenderRedisConsole(QueryTab tab)
    {
        if (_renderingRedisConsole) return;
        _renderingRedisConsole = true;
        try
        {
            var state = _vm.GetRedisConsole(tab);
            RedisConsoleTitle.Text = tab.Title;
            RedisConsoleDbText.Text = $"db{state.CurrentDb}";
            RedisConsoleSummary.Text = state.LastSummary;
            if (!ReferenceEquals(RedisConsoleOutputList.ItemsSource, state.Entries))
                RedisConsoleOutputList.ItemsSource = state.Entries;
            RedisConsoleRunButton.IsEnabled = !state.Running;
            RedisConsoleStopButton.IsEnabled = state.Running;
            RedisConsoleClearButton.IsEnabled = state.Entries.Count > 0;
            if (state.Entries.Count > 0)
            {
                try { RedisConsoleOutputList.ScrollIntoView(state.Entries[^1]); } catch { }
            }
        }
        finally { _renderingRedisConsole = false; }
    }

    private async Task RunRedisConsoleFromUiAsync()
    {
        var tab = _shownRedisConsoleTab ?? (_vm.Tab is { IsRedisConsoleTab: true } t ? t : null);
        if (tab is null) return;
        var state = _vm.GetRedisConsole(tab);
        if (state.Running)
        {
            state.LastSummary = "当前有命令正在执行，可先点击“停止”或等待完成后再运行";
            state.Notify();
            return;
        }
        state.Input = RedisConsoleInput.Text ?? "";
        HideRedisSuggestions();
        await _vm.ExecuteRedisConsoleAsync(tab);
        _redisHistoryCursors[tab] = state.History.Count;
        RenderRedisConsole(tab);
        UpdateConnectionControls();
        _ = RefreshDatabasePicker();
    }

    private async void RedisConsoleRunClick(object? sender, RoutedEventArgs e) => await RunRedisConsoleFromUiAsync();
    private void RedisConsoleStopClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisConsoleTab is { } tab) _vm.StopRedisConsole(tab);
    }
    private void RedisConsoleClearClick(object? sender, RoutedEventArgs e)
    {
        if (_shownRedisConsoleTab is { } tab) _vm.ClearRedisConsole(tab);
    }

    private void RedisConsoleInputTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_renderingRedisConsole || _shownRedisConsoleTab is not { } tab) return;
        var state = _vm.GetRedisConsole(tab);
        state.Input = RedisConsoleInput.Text ?? "";
        UpdateRedisSuggestions(state);
    }

    private void UpdateRedisSuggestions(RedisConsoleState state)
    {
        string text = state.Input ?? "";
        string trimmed = text.TrimStart();
        int leading = text.Length - trimmed.Length;
        int ws = trimmed.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
        int caret = RedisConsoleInput.CaretIndex;
        bool typingFirstToken = caret <= leading + (ws < 0 ? trimmed.Length : ws) || ws < 0;

        _renderingRedisConsole = true;
        try
        {
            if (!typingFirstToken || trimmed.Length == 0)
            {
                HideRedisSuggestions();
                return;
            }
            var suggestions = RedisCommandCatalog.Suggest(trimmed, 8);
            RedisConsoleSuggestList.ItemsSource = suggestions;
            RedisConsoleSuggestList.SelectedIndex = suggestions.Count > 0 ? 0 : -1;
            RedisConsoleSuggestList.IsVisible = suggestions.Count > 0;
            RedisConsoleHintText.Text = suggestions.Count > 0 ? suggestions[0].Usage : "";
        }
        finally { _renderingRedisConsole = false; }
    }

    private void HideRedisSuggestions()
    {
        if (RedisConsoleSuggestList is null) return;
        RedisConsoleSuggestList.IsVisible = false;
        if (RedisConsoleHintText is not null) RedisConsoleHintText.Text = "";
    }

    private void AcceptRedisSuggestion(string command)
    {
        if (_shownRedisConsoleTab is not { } tab) return;
        string text = RedisConsoleInput.Text ?? "";
        string trimmedStart = text.TrimStart();
        int ws = trimmedStart.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
        string newText = ws < 0 ? command + " " : command + trimmedStart[ws..];
        _renderingRedisConsole = true;
        try
        {
            RedisConsoleInput.Text = newText;
            int insertAt = ws < 0 ? command.Length + 1 : command.Length;
            RedisConsoleInput.CaretIndex = insertAt;
        }
        finally { _renderingRedisConsole = false; }
        var state = _vm.GetRedisConsole(tab);
        state.Input = newText;
        HideRedisSuggestions();
    }

    private void RedisConsoleSuggestSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_renderingRedisConsole) return;
        if (RedisConsoleSuggestList.SelectedItem is ValueTuple<string, string> tuple) AcceptRedisSuggestion(tuple.Item1);
        else if (RedisConsoleSuggestList.SelectedItem is not null && RedisConsoleSuggestList.SelectedItem.GetType().GetProperty("Command") is { } prop)
            AcceptRedisSuggestion(prop.GetValue(RedisConsoleSuggestList.SelectedItem)?.ToString() ?? "");
    }

    private async void RedisConsoleInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (_shownRedisConsoleTab is not { } tab) return;
        var state = _vm.GetRedisConsole(tab);

        if (e.Key == Key.Tab)
        {
            if (RedisConsoleSuggestList.IsVisible && RedisConsoleSuggestList.Items.Count > 0)
            {
                e.Handled = true;
                var items = RedisCommandCatalog.Suggest((state.Input ?? "").TrimStart(), 8);
                if (items.Count > 0) AcceptRedisSuggestion(items[0].Command);
            }
            return;
        }

        if (e.Key == Key.Escape && RedisConsoleSuggestList.IsVisible)
        {
            e.Handled = true;
            HideRedisSuggestions();
            return;
        }

        if (e.Key == Key.Enter)
        {
            if ((e.KeyModifiers & KeyModifiers.Shift) != 0) return; // Shift+Enter 换行
            e.Handled = true;
            await RunRedisConsoleFromUiAsync();
            return;
        }

        if (e.Key is Key.Up or Key.Down)
        {
            string text = state.Input ?? "";
            bool firstLine = !text[..Math.Clamp(RedisConsoleInput.CaretIndex, 0, text.Length)].Contains('\n');
            if (!string.IsNullOrEmpty(text) && !firstLine) return; // 多行内部按普通光标移动
            int count = state.History.Count;
            if (count == 0) return;
            e.Handled = true;
            int cursor = _redisHistoryCursors.TryGetValue(tab, out var cur) ? cur : count;
            if (e.Key == Key.Up) cursor = Math.Max(0, cursor - 1);
            else cursor = Math.Min(count, cursor + 1);
            _redisHistoryCursors[tab] = cursor;
            string recalled = cursor >= count ? "" : state.History[cursor];
            _renderingRedisConsole = true;
            try
            {
                RedisConsoleInput.Text = recalled;
                RedisConsoleInput.CaretIndex = recalled.Length;
            }
            finally { _renderingRedisConsole = false; }
            state.Input = recalled;
            if (recalled.Contains("****"))
            {
                state.LastSummary = "该历史命令已按安全策略脱敏，执行前请先将 **** 替换为实际密码。";
                state.Notify();
            }
            HideRedisSuggestions();
        }
    }
}