using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using HowToFishTrainer.App.Licensing;
using HowToFishTrainer.Core;

namespace HowToFishTrainer.App;

public sealed partial class FeatureItemViewModel : INotifyPropertyChanged
{
    internal const int MaxGenerationQuantity = 100;

    internal static string? CheckSpawnCount(JsonElement? applied, int requested, out int registered)
    {
        registered = 0;
        if (applied is not { ValueKind: JsonValueKind.Object } data ||
            !data.TryGetProperty("registered", out var count) || count.ValueKind != JsonValueKind.Number ||
            !count.TryGetInt32(out registered) || registered < 0)
            return $"请求 {requested} 个，游戏未返回有效登记数。";
        return registered == requested ? null : $"请求 {requested} 个，游戏实际登记 {registered} 个。";
    }

	private readonly IGameRuntimeClient? _runtime;

	private readonly CapabilitySet? _capabilities;

	private readonly Action<FeatureItemViewModel>? _stateChanged;

	private readonly Action? _playEnabledSound;

	private readonly ISponsorAccessGate _sponsorAccessGate;

	private bool _enabled;

	private bool _saveAfter;

	private bool _deadFish;

	private bool _suppressToggleExecution;

	private bool _isBusy;
    private int _operationEpoch;

	private bool _isSuccessful;

    private string _spinSpeedText = "4";
    private double _appliedSpinSpeed = 4d;
    private double _lastValidSpinSpeed = 4d;
    private bool _spinAutoJump;
    private bool _appliedSpinAutoJump;

    public bool SpinAutoJump
    {
        get => _spinAutoJump;
        set
        {
            if (_spinAutoJump == value) return;
            _spinAutoJump = value;
            Changed(nameof(SpinAutoJump));
            NotifyStateChanged();
        }
    }

    internal const int MaxSpinSpeed = 30;
    public bool IsSpin => Descriptor.Id == "player.spin.lock";
    public bool HasSpinSpeedError => IsSpin && !TrySpinSpeed(SpinSpeedText, out _);
    public string SpinSpeedText
    {
        get => _spinSpeedText;
        set
        {
            _spinSpeedText = value ?? string.Empty;
            if (TrySpinSpeed(_spinSpeedText, out var validSpeed)) _lastValidSpinSpeed = validSpeed;
            Changed(nameof(SpinSpeedText));
            Changed(nameof(SpinSpeedValidationMessage));
            Changed(nameof(HasSpinSpeedError));
            Changed(nameof(CanApplySpinSpeed));
            NotifyStateChanged();
        }
    }
    public string SpinSpeedValidationMessage => HasSpinSpeedError ? $"请输入每秒 2–{MaxSpinSpeed} 圈的转速" : string.Empty;
    public bool CanApplySpinSpeed => IsSpin && Enabled && CanInteract && TrySpinSpeed(SpinSpeedText, out _);
    private ICommand? _applySpinSpeedCommand;
    public ICommand ApplySpinSpeedCommand => _applySpinSpeedCommand ??= new RelayCommand(() =>
    {
        if (CanApplySpinSpeed) _ = ExecuteToggleAsync(true, true);
    });
    public static bool TrySpinSpeed(string text, out double speed)
    {
        return NumericInput.TryReadNumber(text, out speed) && speed is >= 2 and <= MaxSpinSpeed;
    }
    public static JsonElement SpinArguments(bool enabled, double speed, bool autoJump = false)
    {
        return enabled ? JsonSerializer.SerializeToElement(new { enabled, rotationsPerSecond = speed, autoJump }) :
            JsonSerializer.SerializeToElement(new { enabled });
    }

	private bool _rare;

	private string _status;

	private string _stateLabel;

	private CatalogOption? _selectedOption;

	private AttachmentOption? _selectedSight;

	private AttachmentOption? _selectedBarrel;

	private AttachmentOption? _selectedAmmo;

	private SkinOption? _selectedSkin;

	private bool _extendedMagazine;

	private bool _laserSight;

	private string _searchText = string.Empty;

	private string _selectedKind = "全部";

	public FeatureDescriptor Descriptor { get; }

    public NumericInput ValueInput { get; }
    private NumericInput? _quantityInput, _distanceInput, _weightInput, _xInput, _yInput, _zInput;
    public NumericInput QuantityInput => _quantityInput ??= new("数量", 1, 1, MaxGenerationQuantity, true);
    public NumericInput DistanceInput => _distanceInput ??= new("眼前距离（米）", Descriptor.Id == "generation.fish" ? 3.5 : 2.5, 1.5, 8);
    public NumericInput WeightInput => _weightInput ??= new("重量倍率", 1, 0.1, 20);
    public NumericInput XInput => _xInput ??= new("X 坐标", 0, -100000, 100000);
    public NumericInput YInput => _yInput ??= new("Y 坐标", 0, -100000, 100000);
    public NumericInput ZInput => _zInput ??= new("Z 坐标", 0, -100000, 100000);
    public NumericInput[] EditableNumericInputs => Descriptor.Control switch
    {
        FeatureControl.Number => new[] { ValueInput },
        FeatureControl.Generator => new[] { QuantityInput, DistanceInput, WeightInput },
        FeatureControl.Coordinates => new[] { XInput, YInput, ZInput },
        _ => Array.Empty<NumericInput>()
    };

	public bool Enabled
	{
		get
		{
			return _enabled;
		}
		set
		{
			if (_enabled != value)
			{
				_enabled = value;
				Changed("Enabled");
                Changed(nameof(CanApplySpinSpeed));
                Changed(nameof(CanApplyMagic));
				NotifyStateChanged();
				if (Descriptor.Control == FeatureControl.Toggle && !_suppressToggleExecution)
				{
					ExecuteToggleAsync(value);
				}
			}
		}
	}

	public bool SaveAfter
	{
		get
		{
			return _saveAfter;
		}
		set
		{
			_saveAfter = value;
			Changed("SaveAfter");
		}
	}

	public bool DeadFish
	{
		get
		{
			return _deadFish;
		}
		set
		{
			if (_deadFish != value)
			{
				_deadFish = value;
				Changed("DeadFish");
				Changed("AliveFish");
			}
		}
	}

	public bool AliveFish
	{
		get
		{
			return !DeadFish;
		}
		set
		{
			DeadFish = !value;
		}
	}

	public bool CanRequestNativeSave
	{
		get
		{
            return Descriptor.RequiredCapability == Capability.HostWorld &&
                Descriptor.Control is FeatureControl.Action or FeatureControl.Generator &&
                Descriptor.Id is not ("persistence.save" or "world.clear_drops");
		}
	}

	public double Value
	{
		get
		{
			return ValueInput.Value;
		}
		set
		{
			ValueInput.Value = value;
			Changed("Value");
		}
	}

	public int Quantity
	{
		get
		{
			return (int)QuantityInput.Value;
		}
		set
		{
			QuantityInput.Value = value;
			Changed("Quantity");
		}
	}

	public double Distance
	{
		get
		{
			return DistanceInput.Value;
		}
		set
		{
			DistanceInput.Value = value;
			Changed("Distance");
		}
	}

	public bool Rare
	{
		get
		{
			return _rare;
		}
		set
		{
			_rare = value;
			Changed("Rare");
		}
	}

	public double WeightMultiplier
	{
		get
		{
			return WeightInput.Value;
		}
		set
		{
			WeightInput.Value = value;
			Changed("WeightMultiplier");
		}
	}

	public IReadOnlyList<CatalogOption> Options { get; private set; }

	public IReadOnlyList<string> Kinds
	{
		get
		{
			List<string> list = new List<string>();
			list.Add("全部");
			list.AddRange(from kind in Options.Select((CatalogOption option) => option.Kind).Distinct(StringComparer.CurrentCultureIgnoreCase)
				orderby kind
				select kind);
            if (Options.Count == 0 && !list.Contains(SelectedKind)) list.Add(SelectedKind);
			return list.AsReadOnly();
		}
	}

	public string SearchText
	{
		get
		{
			return _searchText;
		}
		set
		{
			if (!(_searchText == value))
			{
				_searchText = value ?? string.Empty;
				Changed("SearchText");
				Changed("FilteredOptions");
				SelectFirstFiltered();
			}
		}
	}

	public string SelectedKind
	{
		get
		{
			return _selectedKind;
		}
		set
		{
			if (!(_selectedKind == value))
			{
				_selectedKind = (string.IsNullOrWhiteSpace(value) ? "全部" : value);
				Changed("SelectedKind");
				Changed("FilteredOptions");
				SelectFirstFiltered();
			}
		}
	}

	public IReadOnlyList<CatalogOption> FilteredOptions => FilterCatalogOptions();

	public bool ShowWeaponConfiguration
	{
		get
		{
			if (Descriptor.Id == "generation.item")
			{
				return SelectedOption?.IsWeapon ?? false;
			}
			return false;
		}
	}

	public bool ShowSkinConfiguration
	{
		get
		{
			if (Descriptor.Id == "generation.item")
			{
				return SelectedOption?.HasSkins ?? false;
			}
			return false;
		}
	}

	public bool ShowFishConfiguration => Descriptor.Id == "generation.fish";

	public bool RequiresSponsor => SponsorFeaturePolicy.RequiresSponsor(Descriptor.Id);

	public string ExecuteButtonText
	{
		get
		{
			if (!RequiresSponsor || _sponsorAccessGate.IsSponsor)
			{
				return "生成到眼前";
			}
			return "生成到眼前 · 赞助版";
		}
	}

	public CatalogOption? SelectedOption
	{
		get
		{
			return _selectedOption;
		}
		set
		{
			if (ReferenceEquals(_selectedOption, value)) return;
			_selectedOption = value;
			if (!_restoringParameters && value != null) _pendingCatalogParameters = null;
			if ((object)value != null)
			{
				Value = value.Id;
			}
			_selectedSight = null;
			_selectedBarrel = null;
			_selectedAmmo = null;
			_selectedSkin = null;
			if ((object)value == null || !value.SupportsExtendedMagazine)
			{
				_extendedMagazine = false;
			}
			if ((object)value == null || !value.SupportsLaserSight)
			{
				_laserSight = false;
			}
			Changed("SelectedOption");
			Changed("ShowWeaponConfiguration");
			Changed("ShowSkinConfiguration");
			Changed("SelectedSight");
			Changed("SelectedBarrel");
			Changed("SelectedAmmo");
			Changed("SelectedSkin");
			Changed("ExtendedMagazine");
			Changed("LaserSight");
			Changed(nameof(IsFavorite));
			Changed(nameof(FavoriteButtonText));
			Changed(nameof(CanGenerate));
		}
	}

	public AttachmentOption? SelectedSight
	{
		get
		{
			return _selectedSight;
		}
		set
		{
			RememberAttachmentSelection("sightId", value?.Id, _selectedSight?.Id);
			_selectedSight = value;
			Changed("SelectedSight");
			Changed(nameof(CanGenerate));
		}
	}

	public AttachmentOption? SelectedBarrel
	{
		get
		{
			return _selectedBarrel;
		}
		set
		{
			RememberAttachmentSelection("barrelId", value?.Id, _selectedBarrel?.Id);
			_selectedBarrel = value;
			Changed("SelectedBarrel");
			Changed(nameof(CanGenerate));
		}
	}

	public AttachmentOption? SelectedAmmo
	{
		get
		{
			return _selectedAmmo;
		}
		set
		{
			RememberAttachmentSelection("ammoId", value?.Id, _selectedAmmo?.Id);
			_selectedAmmo = value;
			Changed("SelectedAmmo");
			Changed(nameof(CanGenerate));
		}
	}

	public SkinOption? SelectedSkin
	{
		get
		{
			return _selectedSkin;
		}
		set
		{
			RememberAttachmentSelection("skinId", value?.Id, _selectedSkin?.Id);
			_selectedSkin = value;
			Changed("SelectedSkin");
			Changed(nameof(CanGenerate));
		}
	}

	public bool ExtendedMagazine
	{
		get
		{
			return _extendedMagazine;
		}
		set
		{
			_extendedMagazine = value && (SelectedOption?.SupportsExtendedMagazine ?? false);
			Changed("ExtendedMagazine");
		}
	}

	public bool LaserSight
	{
		get
		{
			return _laserSight;
		}
		set
		{
			_laserSight = value && (SelectedOption?.SupportsLaserSight ?? false);
			Changed("LaserSight");
		}
	}

	public double X
	{
		get
		{
			return XInput.Value;
		}
		set
		{
			XInput.Value = value;
			Changed("X");
		}
	}

	public double Y
	{
		get
		{
			return YInput.Value;
		}
		set
		{
			YInput.Value = value;
			Changed("Y");
		}
	}

	public double Z
	{
		get
		{
			return ZInput.Value;
		}
		set
		{
			ZInput.Value = value;
			Changed("Z");
		}
	}

	public string Status
	{
		get
		{
			return _status;
		}
		set
		{
			_status = value;
			Changed("Status");
			NotifyStateChanged();
		}
	}

	public string StateLabel
	{
		get
		{
			return _stateLabel;
		}
		private set
		{
			_stateLabel = value;
			Changed("StateLabel");
			Changed("VisualState");
			NotifyStateChanged();
		}
	}

	public bool IsBusy
	{
		get
		{
			return _isBusy;
		}
		private set
		{
			if (_isBusy != value)
			{
				_isBusy = value;
				Changed("IsBusy");
				Changed("CanInteract");
				Changed(nameof(CanGenerate));
                Changed(nameof(CanApplySpinSpeed));
                Changed(nameof(CanApplyMagic));
				Changed("VisualState");
			}
		}
	}

	public bool IsSuccessful
	{
		get
		{
			return _isSuccessful;
		}
		private set
		{
			_isSuccessful = value;
			Changed("IsSuccessful");
			Changed("VisualState");
			NotifyStateChanged();
		}
	}

	public string VisualState
	{
		get
		{
			if (!IsBusy)
			{
				if (!StateLabel.Contains("失败", StringComparison.Ordinal))
				{
					if (!StateLabel.Contains("等待", StringComparison.Ordinal))
					{
						if (!IsSuccessful)
						{
							return "off";
						}
						return "applied";
					}
					return "waiting";
				}
				return "failed";
			}
			return "busy";
		}
	}

	public bool CanInteract
	{
		get
		{
			if (IsAvailable)
			{
				return !IsBusy && _executionBlockReason?.Invoke() == null;
			}
			return false;
		}
	}

    private bool HasValidGeneratorSelection => SelectedOption != null && Options.Contains(SelectedOption) && FilteredOptions.Contains(SelectedOption);
    public bool CanGenerate => CanInteract && HasValidGeneratorSelection && !HasUnresolvedCatalogChoice;

	public bool IsStandardToggle => Descriptor.Control == FeatureControl.Toggle && !IsSpin && !IsMagicBullet;

	private ICommand? _executeCommand, _cleanupCommand;
	public ICommand ExecuteCommand => _executeCommand ??= new RelayCommand(() => Execute(_runtime, _capabilities));
	public ICommand CleanupCommand => _cleanupCommand ??= new RelayCommand(() => CleanupGeneratedAsync());

	public bool IsAvailable { get; private set; }

	public event PropertyChangedEventHandler? PropertyChanged;

	public FeatureItemViewModel(FeatureDescriptor descriptor, IGameRuntimeClient? runtime = null, CapabilitySet? capabilities = null, IReadOnlyList<CatalogOption>? options = null, FeatureToggleState? toggleState = null, Action<FeatureItemViewModel>? stateChanged = null, Action? playEnabledSound = null, ISponsorAccessGate? sponsorAccessGate = null, Action<string, string>? showFeatureNotice = null, NumericInput? entityOverlayDistanceInput = null)
	{
		EntityOverlayDistanceInput = entityOverlayDistanceInput ?? new NumericInput("显示距离（米）", 200, 1, 1000);
		Descriptor = descriptor;
        if (IsMagicBullet)
            foreach (var input in ParameterInputs.Values)
                input.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NumericInput.HasError)) Changed(nameof(CanApplyMagic)); };
		_runtime = runtime;
		_capabilities = capabilities;
		_stateChanged = stateChanged;
		_playEnabledSound = playEnabledSound;
		_sponsorAccessGate = sponsorAccessGate ?? AllowAllSponsorAccessGate.Instance;
		Options = options ?? Array.Empty<CatalogOption>();
		_selectedOption = Options.FirstOrDefault();
        double initialValue = _selectedOption?.Id ?? (!descriptor.Minimum.HasValue ? 1.0 : Math.Clamp(1.0, descriptor.Minimum.Value, descriptor.Maximum.Value));
        bool integerValue = descriptor.Control == FeatureControl.Generator || descriptor.Id.StartsWith("money.", StringComparison.Ordinal)
            || descriptor.Id == "fun.slot_machine.rarity" || descriptor.Id == "world.island.load";
        ValueInput = new NumericInput(descriptor.Title, initialValue, descriptor.Minimum, descriptor.Maximum, integerValue);
		bool flag = RuntimeFeatureSupport.ImplementedIds.Contains(descriptor.Id);
		IsAvailable = ((runtime != null && (capabilities?.CanExecute(descriptor.RequiredCapability) ?? false)) & flag) && (descriptor.Control != FeatureControl.Generator || Options.Count > 0);
		_status = ((!flag) ? "当前版本尚未完成安全验证" : ((runtime == null) ? "等待连接" : (((object)capabilities == null || !capabilities.CanExecute(descriptor.RequiredCapability)) ? "当前会话不允许" : ((descriptor.Control == FeatureControl.Generator && Options.Count == 0) ? "等待实时目录" : "准备就绪"))));
		_stateLabel = (IsAvailable ? "待命" : "不可用");
		if (descriptor.Control == FeatureControl.Toggle && (object)toggleState != null)
		{
			_enabled = toggleState.Enabled;
			_status = toggleState.Status;
			_stateLabel = toggleState.StateLabel;
			_isSuccessful = toggleState.IsSuccessful;
            _isBusy = toggleState.IsBusy;
            _magicTargetTeammates = toggleState.MagicTargetTeammates;
            // A cached offline label must not override current session availability.
            if (IsAvailable && !_enabled && _stateLabel == "不可用")
            {
                _status = "准备就绪";
                _stateLabel = "待命";
                _isSuccessful = false;
            }
            _appliedMagicArguments = toggleState.AppliedMagicArguments;
            if (IsSpin)
            {
                _spinSpeedText = toggleState.SpinSpeedText;
                _appliedSpinSpeed = toggleState.AppliedSpinSpeed;
                _spinAutoJump = toggleState.SpinAutoJump;
                _appliedSpinAutoJump = toggleState.AppliedSpinAutoJump;
            }
		}
	}

	private void SelectFirstFiltered()
	{
		if (_restoringParameters) return;
        var filtered = FilteredOptions;
		if (!filtered.Contains(SelectedOption))
		{
			SelectedOption = filtered.FirstOrDefault();
		}
	}

	public FeatureToggleState CaptureToggleState()
	{
		return new FeatureToggleState(Enabled, Status, StateLabel, IsSuccessful)
        {
            IsBusy = IsBusy,
            MagicTargetTeammates = MagicTargetTeammates,
            SpinSpeedText = SpinSpeedText,
            AppliedSpinSpeed = _appliedSpinSpeed,
            SpinAutoJump = SpinAutoJump,
            AppliedSpinAutoJump = _appliedSpinAutoJump,
            AppliedMagicArguments = _appliedMagicArguments
        };
	}

	public void RefreshSponsorAccess()
	{
		Changed("ExecuteButtonText");
		Changed("RequiresSponsor");
	}

	public void ApplyExternalToggleState(FeatureToggleState state)
	{
        _operationEpoch++;
		_suppressToggleExecution = true;
		try
		{
			_enabled = state.Enabled;
			_status = state.Status;
			_stateLabel = state.StateLabel;
			_isSuccessful = state.IsSuccessful;
            _isBusy = state.IsBusy;
            bool teammatesChanged = _magicTargetTeammates != state.MagicTargetTeammates;
            _magicTargetTeammates = state.MagicTargetTeammates;
            _appliedMagicArguments = state.AppliedMagicArguments;
            Changed(nameof(IsBusy));
            Changed(nameof(CanInteract));
            if (teammatesChanged) Changed(nameof(MagicTargetTeammates));
            if (IsSpin)
            {
                _appliedSpinSpeed = state.AppliedSpinSpeed;
                _appliedSpinAutoJump = state.AppliedSpinAutoJump;
                if (_spinAutoJump != state.SpinAutoJump)
                {
                    _spinAutoJump = state.SpinAutoJump;
                    Changed(nameof(SpinAutoJump));
                }
                if (_spinSpeedText != state.SpinSpeedText)
                {
                    _spinSpeedText = state.SpinSpeedText;
                    if (TrySpinSpeed(_spinSpeedText, out var validSpeed)) _lastValidSpinSpeed = validSpeed;
                    Changed(nameof(SpinSpeedText));
                    Changed(nameof(SpinSpeedValidationMessage));
                    Changed(nameof(HasSpinSpeedError));
                }
                Changed(nameof(CanApplySpinSpeed));
            }
			Changed("Enabled");
			Changed("Status");
            Changed(nameof(CanApplyMagic));
			Changed("StateLabel");
			Changed("IsSuccessful");
			Changed("VisualState");
		}
		finally
		{
			_suppressToggleExecution = false;
		}
		NotifyStateChanged();
	}

	private void NotifyStateChanged()
	{
		if (Descriptor.Control == FeatureControl.Toggle)
		{
			_stateChanged?.Invoke(this);
		}
	}

    internal Task SetEnabledAsync(bool enabled) => ExecuteToggleAsync(enabled, Enabled);

    private async Task ExecuteToggleAsync(bool desired, bool? previousState = null, JsonElement? argumentsOverride = null)
	{
        if (desired && _executionBlockReason?.Invoke() is string reason) { RevertToggle(false); Status=reason; StateLabel="待开启"; NotifyStateChanged(); return; }
		bool previous = previousState ?? !desired;
        if (IsMagicBullet && desired && !argumentsOverride.HasValue && NumericInput.FirstError(MagicAngleInput, MagicDistanceInput, MagicStrengthInput, MagicSplashRadiusInput, MagicWidthRadiusInput) is string magicError && magicError.Length > 0)
        { Status = magicError; RevertToggle(previous); return; }
        double spinSpeed = 4d;
        bool spinAutoJump = SpinAutoJump;
        if (IsSpin && desired && !TrySpinSpeed(SpinSpeedText, out spinSpeed))
        {
            Status = SpinSpeedValidationMessage;
            RevertToggle(previous);
            return;
        }
		if (!IsAvailable || _runtime == null || (object)_capabilities == null)
		{
			Status = "当前会话不可执行此功能";
			StateLabel = "不可用";
			RevertToggle(previous);
			return;
		}
		int operationEpoch=++_operationEpoch;
		IsBusy = true;
		IsSuccessful = false;
		StateLabel = "执行中";
		Status = (desired ? "正在开启并等待运行时确认…" : "正在关闭并恢复原始状态…");
		try
		{
            JsonElement arguments = argumentsOverride ?? (IsSpin ? SpinArguments(desired, spinSpeed, spinAutoJump) : IsMagicBullet ? MagicArguments(desired) : JsonSerializer.SerializeToElement(new
			{
				enabled = desired
            }));
			OperationReceipt operationReceipt = await new FeatureEngine(_runtime).ExecuteAsync(new FeatureCommand(Descriptor.Id, arguments, Descriptor.RequiredCapability), _capabilities, CancellationToken.None);
            if(operationEpoch!=_operationEpoch)return;
			bool succeeded = operationReceipt.Status is ReceiptStatus.Succeeded or ReceiptStatus.AppliedUnverified;
			if (succeeded) RevertToggle(desired);
			if (IsMagicBullet && desired && succeeded) _appliedMagicArguments = arguments.Clone();
			if (IsMagicBullet && argumentsOverride.HasValue && !succeeded)
			{
				_magicTargetTeammates = TargetingArguments.Teammates(_appliedMagicArguments);
				Changed(nameof(MagicTargetTeammates));
			}
			if (IsSpin && desired && succeeded)
			{
				_appliedSpinSpeed = spinSpeed;
				_appliedSpinAutoJump = spinAutoJump;
			}
			Status = operationReceipt.Message;
			var applied = operationReceipt.Applied;
			bool waiting = desired && succeeded && IsWaitingForCondition(applied);
			IsSuccessful = succeeded && !waiting;
			if (waiting)
			{
				StateLabel = WaitingLabel(applied.GetValueOrDefault().TryGetProperty("waitingFor", out var waitingFor) ? waitingFor.GetString() : null);
			}
			else
			{
				StateLabel = succeeded ? (desired ? "已开启" : "已关闭") : "执行失败";
			}
			if (succeeded && !waiting && desired && !Descriptor.Advanced) _playEnabledSound?.Invoke();
			if (!succeeded) RevertToggle(previous);
		}
		catch (Exception ex)
		{
            if(operationEpoch!=_operationEpoch)return;
			if (IsMagicBullet && argumentsOverride.HasValue)
			{ _magicTargetTeammates = TargetingArguments.Teammates(_appliedMagicArguments); Changed(nameof(MagicTargetTeammates)); }
			Status = "执行失败 · " + ex.Message;
			StateLabel = "执行失败";
			IsSuccessful = false;
			RevertToggle(previous);
		}
		finally
		{
            if(operationEpoch==_operationEpoch){IsBusy = false;NotifyStateChanged();}
		}
	}

	internal static bool IsWaitingForCondition(JsonElement? applied) =>
		applied is { ValueKind: JsonValueKind.Object } value &&
		value.TryGetProperty("applied", out var flag) && flag.ValueKind == JsonValueKind.False;

	private static string WaitingLabel(string? waitingFor)
	{
		return waitingFor switch
		{
			"Weapon" => "等待枪械", 
			"Melee" => "等待近战", 
			"FishingRod" => "等待钓竿", 
			"Bait" => "等待鱼饵", 
			"HookedFish" => "等待上鱼", 
			_ => "等待条件", 
		};
	}

	private void RevertToggle(bool value)
	{
		_suppressToggleExecution = true;
		try
		{
			Enabled = value;
		}
		finally
		{
			_suppressToggleExecution = false;
		}
	}

	internal async Task Execute(IGameRuntimeClient? runtime, CapabilitySet? capabilities)
	{
		if (IsBusy)
		{
			return;
		}
        if(_executionBlockReason?.Invoke() is string blocked){Status=blocked;StateLabel="不可用";return;}
        if (IsSpin) { await ExecuteToggleAsync(Enabled, Enabled); return; }
        if (Descriptor.Control == FeatureControl.Generator && HasUnresolvedCatalogChoice)
        {
            Status = "上次选择的物品或配件当前不可用，请重新选择后生成";
            StateLabel = "待选择"; IsSuccessful = false; return;
        }
        if (Descriptor.Control == FeatureControl.Generator && !HasValidGeneratorSelection)
        {
            Status = "请从当前目录选择有效的物品或鱼类后再生成";
            StateLabel = "待选择"; IsSuccessful = false; return;
        }
        string inputError = Descriptor.Control switch
        {
            FeatureControl.Number => NumericInput.FirstError(ValueInput),
            FeatureControl.Generator => NumericInput.FirstError(ValueInput, QuantityInput, DistanceInput,
                Descriptor.Id == "generation.fish" ? WeightInput : QuantityInput),
            FeatureControl.Coordinates => NumericInput.FirstError(XInput, YInput, ZInput),
            _ => string.Empty
        };
        if (inputError.Length != 0)
        {
            Status = inputError; StateLabel = "输入无效"; IsSuccessful = false;
            return;
        }
		if (!IsAvailable || runtime == null || (object)capabilities == null)
		{
			Status = "游戏连接并验证后可执行";
			StateLabel = "不可用";
			return;
		}
		if (!_sponsorAccessGate.TryAuthorize(Descriptor.Id))
		{
			Status = "此操作需要激活赞助版；未向游戏发送命令。";
			StateLabel = "需要激活";
			IsSuccessful = false;
			return;
		}
		IsBusy = true;
		IsSuccessful = false;
		StateLabel = "执行中";
		Status = "正在发送并等待游戏运行时返回…";
        var invokedParameters = Descriptor.Control == FeatureControl.Generator ? CaptureParameters() : null;
		try
		{
            if (Descriptor.Id == "world.clear_drops")
            {
                await ClearWorldDropsAsync(runtime, capabilities);
                return;
            }
			JsonElement arguments = JsonSerializer.SerializeToElement(Descriptor.Control switch
			{
				FeatureControl.Toggle => (object)new
				{
					enabled = Enabled
				},
				FeatureControl.Number when Descriptor.Id.EndsWith(".multiplier", StringComparison.Ordinal) => new
                {
                    value = Value,
                    enabled = true
                },
                FeatureControl.Number => new
                {
                    value = Value
                },
				FeatureControl.Generator => new
				{
					value = (int)Value,
					kind = SelectedOption?.Kind,
					quantity = Quantity,
					distance = Distance,
					dead = (Descriptor.Id == "generation.fish" && DeadFish),
					rare = Rare,
					weightMultiplier = WeightMultiplier,
					skin = SelectedSkin?.Id,
					attachments = new
					{
						sight = SelectedSight?.Id,
						barrel = SelectedBarrel?.Id,
						ammo = SelectedAmmo?.Id,
						extendedMag = ExtendedMagazine,
						laser = LaserSight
					}
				},
				FeatureControl.Coordinates => new
				{
					x = X,
					y = Y,
					z = Z
				},
				_ => new
				{
					value = Value
				},
			});
			OperationReceipt operationReceipt = await new FeatureEngine(runtime).ExecuteAsync(new FeatureCommand(Descriptor.Id, arguments, Descriptor.RequiredCapability, SaveAfter && CanRequestNativeSave), capabilities, CancellationToken.None);
			Status = operationReceipt.Message;
			IsSuccessful = operationReceipt.Status == ReceiptStatus.Succeeded;
			if (IsSuccessful && invokedParameters != null)
			{
				string? error = CheckSpawnCount(operationReceipt.Applied, arguments.GetProperty("quantity").GetInt32(), out _);
				if (error != null)
				{
					IsSuccessful = false;
					StateLabel = "未确认生成";
					Status = error;
					return;
				}
				_generated?.Invoke(this, invokedParameters);
				NotifyCatalogExperience();
			}
			StateLabel = operationReceipt.Status switch
			{
				ReceiptStatus.Succeeded => "已完成", 
				ReceiptStatus.AppliedUnverified => (Descriptor.Control != FeatureControl.Generator) ? "已调用" : "未确认生成", 
				ReceiptStatus.RolledBack => "已回滚", 
				_ => "执行失败", 
			};
		}
		catch (Exception ex)
		{
			Status = "执行失败 · " + ex.Message;
			StateLabel = "执行失败";
			IsSuccessful = false;
		}
		finally
		{
			IsBusy = false;
		}
	}

	private async Task CleanupGeneratedAsync()
	{
        if(IsBusy)return;
        if(_executionBlockReason?.Invoke() is string blocked){Status=blocked;StateLabel="不可用";return;}
		if (_runtime != null)
		{
			CapabilitySet? capabilities = _capabilities;
			if ((object)capabilities != null && capabilities.CanExecute(Capability.HostWorld))
			{
				if (!_sponsorAccessGate.TryAuthorize("generation.cleanup"))
				{
					Status = "此操作需要激活赞助版；未向游戏发送命令。";
					StateLabel = "需要激活";
					IsSuccessful = false;
					return;
				}
				IsBusy = true;
				StateLabel = "清理中";
				try
				{
					RuntimeCommandResult runtimeCommandResult = await _runtime.ExecuteAsync(new FeatureCommand("generation.cleanup", JsonSerializer.SerializeToElement(new { }), Capability.HostWorld), CancellationToken.None);
					Status = runtimeCommandResult.Message;
					StateLabel = (runtimeCommandResult.Succeeded ? "已清理" : "清理失败");
					IsSuccessful = runtimeCommandResult.Succeeded;
					return;
				}
				catch (Exception ex)
				{
					Status = "清理失败 · " + ex.Message;
					StateLabel = "清理失败";
					IsSuccessful = false;
					return;
				}
				finally
				{
					IsBusy = false;
				}
			}
		}
		Status = "当前会话不允许清理生成实体";
	}

	private void Changed([CallerMemberName] string? name = null)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
	}
}
