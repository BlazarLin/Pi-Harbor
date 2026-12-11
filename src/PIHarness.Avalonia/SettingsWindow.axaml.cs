// Created: 2026-12-11
// Purpose: Cross-platform preferences editor dialog; validates idle recycle minutes and
//          persists shell preferences through MainViewModel.

using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PIHarness.App.ViewModels;

namespace PIHarness.Avalonia;

public partial class SettingsWindow : Window
{
    public const int MaxIdleRecycleMinutes = 240;

    private readonly MainViewModel? _viewModel;
    private readonly Action? _onSaved;
    private bool _saving;

    public bool CloseToTray { get; private set; }
    public bool ToastNotifications { get; private set; }
    public bool FlashWindow { get; private set; }
    public bool GlobalHotkey { get; private set; }
    public int IdleRecycleMinutes { get; private set; }

    public SettingsWindow()
        : this(closeToTray: true, toastNotifications: true, flashWindow: true, globalHotkey: true, idleRecycleMinutes: 10)
    {
    }

    public SettingsWindow(MainViewModel viewModel, Action? onSaved = null)
        : this(
            viewModel.CloseToTrayEnabled,
            viewModel.ToastNotificationsEnabled,
            viewModel.FlashWindowEnabled,
            viewModel.GlobalHotkeyEnabled,
            viewModel.IdleRecycleMinutes)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _onSaved = onSaved;
    }

    public SettingsWindow(
        bool closeToTray,
        bool toastNotifications,
        bool flashWindow,
        bool globalHotkey,
        int idleRecycleMinutes)
    {
        InitializeComponent();
        CloseToTrayCheck.IsChecked = closeToTray;
        ToastCheck.IsChecked = toastNotifications;
        FlashCheck.IsChecked = flashWindow;
        HotkeyCheck.IsChecked = globalHotkey;
        IdleRecycleBox.Text = Math.Clamp(idleRecycleMinutes, 0, MaxIdleRecycleMinutes).ToString();

        CloseToTray = closeToTray;
        ToastNotifications = toastNotifications;
        FlashWindow = flashWindow;
        GlobalHotkey = globalHotkey;
        IdleRecycleMinutes = Math.Clamp(idleRecycleMinutes, 0, MaxIdleRecycleMinutes);

        KeyDown += OnWindowKeyDown;
    }

    public static bool TryParseIdleRecycleMinutes(string? text, out int minutes, out string? errorMessage)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (!int.TryParse(trimmed, out var parsed))
        {
            minutes = 0;
            errorMessage = $"请输入 0 到 {MaxIdleRecycleMinutes} 之间的整数。";
            return false;
        }

        if (parsed < 0 || parsed > MaxIdleRecycleMinutes)
        {
            minutes = 0;
            errorMessage = $"空闲自动回收时间必须在 0 到 {MaxIdleRecycleMinutes} 分钟之间。";
            return false;
        }

        minutes = parsed;
        errorMessage = null;
        return true;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            Close(false);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs args)
    {
        if (!_saving)
        {
            Close(false);
        }
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs args)
    {
        if (_saving)
        {
            return;
        }

        if (!TryParseIdleRecycleMinutes(IdleRecycleBox.Text, out var minutes, out var errorMessage))
        {
            ValidationErrorText.Text = errorMessage;
            ValidationErrorText.IsVisible = true;
            IdleRecycleBox.Focus();
            IdleRecycleBox.SelectAll();
            return;
        }

        ValidationErrorText.IsVisible = false;
        ValidationErrorText.Text = string.Empty;

        CloseToTray = CloseToTrayCheck.IsChecked == true;
        ToastNotifications = ToastCheck.IsChecked == true;
        FlashWindow = FlashCheck.IsChecked == true;
        GlobalHotkey = HotkeyCheck.IsChecked == true;
        IdleRecycleMinutes = minutes;

        if (_viewModel is null)
        {
            Close(true);
            return;
        }

        _saving = true;
        SaveButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        try
        {
            await _viewModel.UpdateShellPreferencesAsync(
                CloseToTray,
                ToastNotifications,
                FlashWindow,
                GlobalHotkey,
                IdleRecycleMinutes);
            _onSaved?.Invoke();
            Close(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            ValidationErrorText.Text = $"保存设置失败：{error.Message}";
            ValidationErrorText.IsVisible = true;
        }
        finally
        {
            _saving = false;
            SaveButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
        }
    }
}
