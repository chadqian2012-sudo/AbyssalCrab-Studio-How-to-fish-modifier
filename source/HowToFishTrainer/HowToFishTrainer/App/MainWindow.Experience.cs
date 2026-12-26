using System;
using System.ComponentModel;
using System.Windows.Threading;

namespace HowToFishTrainer.App;

public partial class MainWindow
{
    private StatusWidget? _statusWidget;
    private DispatcherTimer? _experienceTimer;
    private bool _experienceTickBusy;

    private void InitializeExperienceUi()
    {
        if (_viewModel.WidgetVisible) CreateWidget();
        else _viewModel.PropertyChanged += OnFirstWidgetEnable;

        if (ProductIdentity.IsPreview) return;
        _experienceTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _experienceTimer.Tick += ExperienceTick;
        _experienceTimer.Start();
    }

    private void OnFirstWidgetEnable(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(MainViewModel.WidgetVisible) || !_viewModel.WidgetVisible) return;
        _viewModel.PropertyChanged -= OnFirstWidgetEnable;
        CreateWidget();
    }

    private void CreateWidget() => _statusWidget = new StatusWidget(_viewModel, this, () => AttachedProcessId, OpenBackups);

    private async void ExperienceTick(object? sender, EventArgs args)
    {
        if (_experienceTickBusy || _appearanceClosing || _refreshingMode || _pendingAttach != null) return;
        _experienceTickBusy = true;
        try { await _viewModel.TickExperienceAsync(DateTimeOffset.UtcNow); }
        finally { _experienceTickBusy = false; }
    }

    private void CloseExperienceUi()
    {
        _viewModel.PropertyChanged -= OnFirstWidgetEnable;
        if (_experienceTimer != null)
        {
            _experienceTimer.Stop();
            _experienceTimer.Tick -= ExperienceTick;
        }
        _statusWidget?.Dispose();
        _viewModel.CloseExperience();
    }
}
