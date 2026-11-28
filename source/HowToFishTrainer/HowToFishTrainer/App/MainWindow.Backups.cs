#nullable enable annotations
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace HowToFishTrainer.App;

public partial class MainWindow
{
    private SaveBackupViewModel? _backupModel;
    private Window? _backupWindow;

    private void OpenBackups()
    {
        if (_backupWindow != null) { _backupWindow.Show(); _backupWindow.Activate(); return; }
        bool preview = Environment.GetCommandLineArgs().Contains("--ui-preview", StringComparer.OrdinalIgnoreCase);
        _backupModel ??= _viewModel.CreateSaveBackups(preview ? null : ProductIdentity.AppDataDirectory);
        var window = new Window
        {
            Title = "AbyssalCrab Studio · 存档备份与恢复", Owner = this, DataContext = _backupModel,
            Width = 800, Height = 620, MinWidth = 520, MinHeight = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new SaveBackupPanel { Margin = new Thickness(18) }
        };
        window.SetResourceReference(Window.BackgroundProperty, "GlassCanvasBrush");
        window.SetResourceReference(Window.ForegroundProperty, "TextBrush");
        window.Loaded += async (_, _) => await _backupModel.RefreshBackupsAsync();
        window.Closing += (_, e) =>
        {
            if (!_backupModel.Busy) return;
            e.Cancel = true;
            MessageBox.Show(window, "正在读取、备份或恢复存档，请等待完成后关闭。", "任务进行中");
        };
        window.Closed += (_, _) => _backupWindow = null;
        _backupWindow = window;
        window.Show();
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exitRequested && _trayIcon != null)
        {
            e.Cancel = true;
            if (!_appearanceClosing) HideToTray();
        }
        else if (!_exitRequested && _backupModel?.Busy == true)
        { e.Cancel = true; MessageBox.Show(this, "正在读取、备份或恢复存档，请等待完成后关闭。", "任务进行中"); }
        base.OnClosing(e);
    }
}

public sealed partial class MainViewModel
{
    internal SaveBackupViewModel CreateSaveBackups(string? directory)
    {
        var root = _experience.BackupSaveRoot;
        var automatic = _experience.BackupAutomatically;
        if (root == null && directory != null)
        {
            // Import just the two saved backup settings. The independent journal owns its records.
            foreach (string file in new[] { "fishing-journal.json", "fishing-journal.json.bak" })
            {
                string path = Path.Combine(directory, file);
                if (!File.Exists(path)) continue;
                try
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length > 16 * 1024 * 1024) continue;
                    using var document = JsonDocument.Parse(stream);
                    var settings = document.RootElement;
                    if (settings.ValueKind != JsonValueKind.Object) continue;
                    if (settings.TryGetProperty("Version", out var version) &&
                        (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int schema) || schema != 1)) break;
                    root = settings.TryGetProperty("SaveRoot", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                    automatic = settings.TryGetProperty("AutoBackup", out var flag) && flag.ValueKind == JsonValueKind.True;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        return new TrainerBackups(directory, string.IsNullOrWhiteSpace(root) ? SaveBackupService.DefaultSaveRoot : root,
            automatic, (path, enabled) =>
            {
                _experience.BackupSaveRoot = path;
                _experience.BackupAutomatically = enabled;
                ScheduleExperienceSave();
            });
    }

    private sealed class TrainerBackups : SaveBackupViewModel
    {
        private readonly Action<string,bool> _saveSettings;
        private string _root;
        private bool _auto;
        public TrainerBackups(string? directory, string root, bool automatic, Action<string,bool> saveSettings)
            : base(directory, null, directory != null, directory == null ? null : Path.Combine(directory, "fishing-journal.json.lock"))
        { _root = root; _auto = automatic; _saveSettings = saveSettings; StartTimer(); }
        public override string SaveRoot
        {
            get => _root;
            set { if (!CanEdit || _root == value) return; _root = value; _saveSettings(_root, _auto); BackupSettingsChanged(); }
        }
        public override bool AutoBackup
        {
            get => _auto;
            set { if (!CanEdit || _auto == value) return; _auto = value; _saveSettings(_root, _auto); BackupSettingsChanged(); }
        }
    }
}
