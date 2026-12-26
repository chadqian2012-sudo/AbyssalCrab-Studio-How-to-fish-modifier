#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;

namespace HowToFishTrainer.App;

public abstract class SaveBackupViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly SaveBackupService _backup;
    private readonly bool _fileStorage;
    private readonly DispatcherTimer? _timer;
    protected bool Disposed { get; private set; }
    private bool _busy, _tickBusy;
    private int _backupContext;
    private string? _backupSignature;
    private DateTimeOffset _lastAutoAttempt = DateTimeOffset.MinValue;
    private SaveBackupEntry? _selectedBackup;

    protected SaveBackupViewModel(string? directory, Func<bool>? gameRunning, bool startTimer, string? writerLockPath = null)
    {
        _fileStorage = directory != null;
        _backup = new(Path.Combine(directory ?? Path.GetTempPath(), "save-backups"), gameRunning, writerLockPath);
        if (startTimer && _fileStorage)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
            _timer.Tick += TimerTick;
        }
    }
    protected void StartTimer() => _timer?.Start();
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Busy { get => _busy; protected set { Set(ref _busy, value); Changed(nameof(CanEdit)); } }
    public virtual bool Writable => !Disposed;
    public bool CanEdit => Writable && !Busy;
    public abstract string SaveRoot { get; set; }
    public abstract bool AutoBackup { get; set; }
    public ObservableCollection<SaveBackupEntry> Backups { get; } = new();
    public SaveBackupEntry? SelectedBackup { get => _selectedBackup; set => Set(ref _selectedBackup, value); }
    public string BackupStatus { get; private set; } = "自动备份每 10 分钟检测磁盘存档变化；恢复只覆盖备份里的同名文件，其余文件保留。";
    public ICommand CreateBackupCommand => new RelayCommand(() => _ = CreateBackupAsync());
    public ICommand RefreshBackupsCommand => new RelayCommand(() => _ = RefreshBackupsAsync());

    protected void BackupSettingsChanged([CallerMemberName] string? name = null)
    {
        _backupContext++;
        _backupSignature = null;
        _lastAutoAttempt = DateTimeOffset.MinValue;
        Changed(name);
    }
    public async Task CreateBackupAsync(string reason = "手动备份")
    {
        if (!CanEdit || !_fileStorage || string.IsNullOrWhiteSpace(SaveRoot)) return;
        string root = SaveRoot; _backupContext++; Busy = true;
        try
        {
            var entry = await Task.Run(() => _backup.Create(root, reason));
            _backupSignature = entry.SourceSignature;
            // Only the current comparison baseline needs this potentially large metadata string.
            entry = entry with { SourceSignature = null };
            Backups.Insert(0, entry); SelectedBackup = entry; BackupStatus = "备份完成 · " + entry.Display;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { BackupStatus = "备份失败，游戏存档未改动 · " + e.Message; }
        finally { Busy = false; Changed(nameof(BackupStatus)); }
    }
    public async Task RefreshBackupsAsync()
    {
        if (Busy || Disposed || !_fileStorage) return; Busy = true;
        try { var list = await Task.Run(() => _backup.List()); Backups.Clear(); foreach (var b in list) Backups.Add(b); SelectedBackup = Backups.FirstOrDefault(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { BackupStatus = "备份列表读取失败 · " + e.Message; Changed(nameof(BackupStatus)); }
        finally { Busy = false; }
    }
    public async Task RestoreSelectedAsync(Func<SaveBackupEntry, string, bool> confirm)
    {
        if (!CanEdit || SelectedBackup is not { } selected || !_fileStorage || string.IsNullOrWhiteSpace(SaveRoot)) return;
        string root = SaveRoot;
        Busy = true;
        try
        {
            if (!confirm(selected, root)) return;
            _backupContext++;
            var recovery = await Task.Run(() => _backup.Restore(selected, root));
            Backups.Insert(0, recovery); _backupSignature = null;
            BackupStatus = "恢复完成；当前存档已另存为「恢复前自动备份」。Steam 云同步若提示冲突，请核对本地存档时间。";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { BackupStatus = "恢复未完成 · " + e.Message; }
        finally { Busy = false; Changed(nameof(BackupStatus)); }
    }

    protected virtual Task BeforeBackupTickAsync(DateTimeOffset now) => Task.CompletedTask;
    private async void TimerTick(object? sender, EventArgs e)
    {
        try { await TickAsync(DateTimeOffset.UtcNow); }
        catch (Exception error) { BackupStatus = "后台检查暂停 · " + error.Message; Changed(nameof(BackupStatus)); }
    }
    public async Task TickAsync(DateTimeOffset now)
    {
        if (Disposed || _tickBusy || Busy) return;
        _tickBusy = true;
        try
        {
            await BeforeBackupTickAsync(now);
            if (!Disposed && AutoBackup && Writable && now - _lastAutoAttempt >= TimeSpan.FromMinutes(10))
            {
                _lastAutoAttempt = now;
                string root = SaveRoot; int context = _backupContext;
                bool CurrentCheck() => !Disposed && AutoBackup && Writable && context == _backupContext && root == SaveRoot;
                string sig; try { sig = await Task.Run(() => _backup.Signature(root)); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { if (CurrentCheck()) { BackupStatus = "自动备份未执行 · " + e.Message; Changed(nameof(BackupStatus)); } return; }
                if (!CurrentCheck()) return;
                if (sig != _backupSignature) await CreateBackupAsync("自动备份");
            }
        }
        finally { _tickBusy = false; }
    }
    public virtual void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        _backupContext++;
        _timer?.Stop();
        if (_timer != null) _timer.Tick -= TimerTick;
        Changed(nameof(CanEdit));
    }
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Changed(name); return true; }
}
