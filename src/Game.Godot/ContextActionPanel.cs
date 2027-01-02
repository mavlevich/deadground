using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Godot;

namespace DeadGround.Client;

public enum ContextTargetingMode
{
    None = 0,
    BoardTransport = 1,
    Disembark = 2,
    LandAt = 3,
    FastRope = 4,
    SlingPickup = 5,
    SlingDrop = 6,
    FireMission = 7,
    AttackGround = 8,
    EnterBuilding = 9,
    DeployBridge = 10
}

/// <summary>
/// Contextual action panel displaying boarding, disembarking, smoke, and rotorcraft flight/cargo controls.
/// Zero heap allocations in steady-state frames with unchanged selection and unit state.
/// </summary>
internal sealed partial class ContextActionPanel : PanelContainer
{
    private readonly Button _boardButton;
    private readonly Button _disembarkHereButton;
    private readonly Button _disembarkButton;
    private readonly Button _smokeButton;
    private readonly Button _flightToggleButton;
    private readonly Button _landAtButton;
    private readonly Button _altitudeBandButton;
    private readonly Button _fastRopeButton;
    private readonly Button _slingButton;
    private readonly Button _fireMissionButton;
    private readonly Button _attackGroundButton;
    private readonly Button _enterBuildingButton;
    private readonly Button _exitBuildingButton;
    private readonly Button _garrisonRoofButton;
    private readonly Button _flareButton;
    private readonly Button _autoFlareButton;
    private readonly Button _bridgeButton;
    private readonly Label _passengerLabel;
    private readonly Label _statusLabel;
    private UnitCatalog _catalog;

    public ContextTargetingMode TargetingMode { get; private set; } = ContextTargetingMode.None;

    internal Button BoardButton => _boardButton;
    internal Button DisembarkHereButton => _disembarkHereButton;
    internal Button DisembarkButton => _disembarkButton;
    internal Button SmokeButton => _smokeButton;
    internal Button FlightToggleButton => _flightToggleButton;
    internal Button LandAtButton => _landAtButton;
    internal Button AltitudeBandButton => _altitudeBandButton;
    internal Button FastRopeButton => _fastRopeButton;
    internal Button SlingButton => _slingButton;
    internal Button FireMissionButton => _fireMissionButton;
    internal Button AttackGroundButton => _attackGroundButton;
    internal Button EnterBuildingButton => _enterBuildingButton;
    internal Button ExitBuildingButton => _exitBuildingButton;
    internal Button GarrisonRoofButton => _garrisonRoofButton;
    internal Button FlareButton => _flareButton;
    internal Button AutoFlareButton => _autoFlareButton;
    internal Button BridgeButton => _bridgeButton;
    internal Label PassengerLabel => _passengerLabel;
    internal Label StatusLabel => _statusLabel;

    public event Action<ContextTargetingMode>? TargetingModeChanged;
    public event Action? DisembarkHereRequested;
    public event Action? DeploySmokeRequested;
    public event Action? HelicopterToggleFlightRequested;
    public event Action? HelicopterToggleAltitudeRequested;
    public event Action? CancelFireMissionRequested;
    public event Action? DeployFlaresRequested;
    public event Action? ToggleAutoFlaresRequested;
    public event Action? ExitBuildingRequested;
    public event Action? ToggleGarrisonRoofRequested;
    public event Action? RetrieveBridgeRequested;

    // Cached state for zero-allocation steady-state updates
    private int _cachedSelectionCount = -1;
    private uint _cachedSelectionHash;
    private ContextTargetingMode _cachedTargetingMode = (ContextTargetingMode)(-1);
    private int _cachedPassengerCount = -1;
    private int _cachedPassengerCapacity = -1;
    private EntityId _cachedTransportId;
    private int _cachedSmokeCapableCount = -1;
    private int _cachedSmokeReadyCount = -1;
    private int _cachedSmokeActiveCount = -1;
    private int _cachedSmokeChargesTotal = -1;
    private int _cachedSmokeMinCooldownSec = -1;
    private int _cachedHeliCount = -1;
    private int _cachedHeliAirborneCount = -1;
    private int _cachedHeliLowBandCount = -1;
    private int _cachedHeliCrashingCount = -1;
    private int _cachedHeliFastRopeCapable = -1;
    private int _cachedHeliFastRopeActive = -1;
    private int _cachedHeliSlingCapable = -1;
    private int _cachedHeliSlingLoaded = -1;
    private int _cachedArtilleryCount = -1;
    private int _cachedArtilleryActiveCount = -1;
    private int _cachedArtillerySettingUpCount = -1;
    private int _cachedArtilleryAmmoTotal = -1;
    private int _cachedArtilleryMinReloadSec = -1;
    private int _cachedFlareCapableCount = -1;
    private int _cachedFlareReadyCount = -1;
    private int _cachedFlareActiveCount = -1;
    private int _cachedFlareChargesTotal = -1;
    private int _cachedFlareMinCooldownSec = -1;
    private int _cachedAutoFlaresOnCount = -1;
    private int _cachedMissileWarningCount = -1;
    private int _cachedAttackGroundCapableCount = -1;
    private int _cachedAttackGroundAmmoTotal = -1;
    private int _cachedGarrisonableInfantryCount = -1;
    private int _cachedGarrisonedCount = -1;
    private int _cachedGarrisonedRoofCount = -1;
    private int _cachedBridgeLayerCount = -1;
    private BridgeLayerPhase _cachedBridgePhase = (BridgeLayerPhase)255;
    private int _cachedBridgeProgress = -1;
    private bool _cachedAllBoardable;

    public ContextActionPanel(UnitCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        Theme = HudTheme.Shared;
        MouseFilter = MouseFilterEnum.Stop;
        CustomMinimumSize = new Vector2(HudLayout.CardWidth, HudLayout.ContextHeight);

        StyleBoxFlat style = HudTheme.CreatePanel(padding: 4, topRail: true);
        style.ContentMarginLeft = 10;
        style.ContentMarginRight = 10;
        AddThemeStyleboxOverride("panel", style);

        VBoxContainer column = new() { MouseFilter = MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 2);
        AddChild(column);
        HBoxContainer hbox = new()
        {
            MouseFilter = MouseFilterEnum.Ignore
        };
        hbox.AddThemeConstantOverride("separation", 6);
        column.AddChild(hbox);

        _boardButton = new Button
        {
            Text = "BOARD TRANSPORT",
            ThemeTypeVariation = "CompactButton",
            ToggleMode = true,
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(110, 22)
        };
        _boardButton.Pressed += OnBoardButtonPressed;
        hbox.AddChild(_boardButton);

        _disembarkHereButton = new Button
        {
            Text = "UNLOAD HERE",
            ThemeTypeVariation = "CompactButton",
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(88, 22)
        };
        _disembarkHereButton.Pressed += () => DisembarkHereRequested?.Invoke();
        hbox.AddChild(_disembarkHereButton);

        _disembarkButton = new Button
        {
            Text = "UNLOAD AT...",
            ThemeTypeVariation = "CompactButton",
            ToggleMode = true,
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(88, 22)
        };
        _disembarkButton.Pressed += OnDisembarkButtonPressed;
        hbox.AddChild(_disembarkButton);

        _smokeButton = new Button
        {
            Text = "SMOKE [G]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(86, 22)
        };
        _smokeButton.Pressed += () => DeploySmokeRequested?.Invoke();
        hbox.AddChild(_smokeButton);

        _flightToggleButton = new Button
        {
            Text = "TAKE OFF [L]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(86, 22)
        };
        _flightToggleButton.Pressed += () => HelicopterToggleFlightRequested?.Invoke();
        hbox.AddChild(_flightToggleButton);

        _landAtButton = new Button
        {
            Text = "LAND AT...",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(78, 22)
        };
        _landAtButton.Pressed += OnLandAtButtonPressed;
        hbox.AddChild(_landAtButton);

        _altitudeBandButton = new Button
        {
            Text = "ALT: HIGH [H]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(86, 22)
        };
        _altitudeBandButton.Pressed += () => HelicopterToggleAltitudeRequested?.Invoke();
        hbox.AddChild(_altitudeBandButton);

        _fastRopeButton = new Button
        {
            Text = "FAST-ROPE [F]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(88, 22)
        };
        _fastRopeButton.Pressed += OnFastRopeButtonPressed;
        hbox.AddChild(_fastRopeButton);

        _slingButton = new Button
        {
            Text = "SLING PICKUP [K]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(96, 22)
        };
        _slingButton.Pressed += OnSlingButtonPressed;
        hbox.AddChild(_slingButton);

        _fireMissionButton = new Button
        {
            Text = "FIRE BARRAGE [B]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(106, 22)
        };
        _fireMissionButton.Pressed += OnFireMissionButtonPressed;
        hbox.AddChild(_fireMissionButton);

        _attackGroundButton = new Button
        {
            Text = "ATTACK GROUND [T]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(118, 22),
            TooltipText = "T: direct-fire HE/cannon onto a building floor or ground point."
        };
        _attackGroundButton.Pressed += OnAttackGroundButtonPressed;
        hbox.AddChild(_attackGroundButton);

        _enterBuildingButton = new Button
        {
            Text = "GARRISON [N]",
            ThemeTypeVariation = "CompactButton",
            ToggleMode = true,
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(96, 22),
            TooltipText = "N (or RMB on building): garrison selected infantry inside a building section."
        };
        _enterBuildingButton.Pressed += OnEnterBuildingButtonPressed;
        hbox.AddChild(_enterBuildingButton);

        _exitBuildingButton = new Button
        {
            Text = "EXIT BLDG [U]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(96, 22),
            TooltipText = "U: exit selected infantry from their current building."
        };
        _exitBuildingButton.Pressed += () => ExitBuildingRequested?.Invoke();
        hbox.AddChild(_exitBuildingButton);

        _garrisonRoofButton = new Button
        {
            Text = "TO ROOF [Y]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(88, 22),
            TooltipText = "Y: move garrisoned infantry between interior floors and rooftop (intact buildings only)."
        };
        _garrisonRoofButton.Pressed += () => ToggleGarrisonRoofRequested?.Invoke();
        hbox.AddChild(_garrisonRoofButton);

        _flareButton = new Button
        {
            Text = "FLARES [G]",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(88, 22)
        };
        _flareButton.Pressed += () => DeployFlaresRequested?.Invoke();
        hbox.AddChild(_flareButton);

        _autoFlareButton = new Button
        {
            Text = "AUTO: ON",
            ThemeTypeVariation = "CompactButton",
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(78, 22)
        };
        _autoFlareButton.Pressed += () => ToggleAutoFlaresRequested?.Invoke();
        hbox.AddChild(_autoFlareButton);

        _bridgeButton = new Button
        {
            Text = "LAY BRIDGE [B]",
            ThemeTypeVariation = "CompactButton",
            ToggleMode = true,
            MouseFilter = MouseFilterEnum.Stop,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(114, 22),
            TooltipText = "B: deploy a floating pontoon bridge across a river bank, or retrieve a deployed bridge."
        };
        _bridgeButton.Pressed += OnBridgeButtonPressed;
        hbox.AddChild(_bridgeButton);

        _passengerLabel = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            VerticalAlignment = VerticalAlignment.Center
        };
        HudTheme.ApplyMono(_passengerLabel);
        _passengerLabel.AddThemeFontSizeOverride("font_size", 10);
        _passengerLabel.AddThemeColorOverride("font_color", HudTheme.Accent);
        hbox.AddChild(_passengerLabel);

        _statusLabel = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _statusLabel.AddThemeFontSizeOverride("font_size", 10);
        _statusLabel.AddThemeColorOverride("font_color", HudTheme.Muted);
        column.AddChild(_statusLabel);

        Visible = false;
        _boardButton.Visible = false;
        _disembarkHereButton.Visible = false;
        _disembarkButton.Visible = false;
        _smokeButton.Visible = false;
        _flightToggleButton.Visible = false;
        _landAtButton.Visible = false;
        _altitudeBandButton.Visible = false;
        _flareButton.Visible = false;
        _autoFlareButton.Visible = false;
        _fastRopeButton.Visible = false;
        _slingButton.Visible = false;
        _fireMissionButton.Visible = false;
        _attackGroundButton.Visible = false;
        _enterBuildingButton.Visible = false;
        _exitBuildingButton.Visible = false;
        _garrisonRoofButton.Visible = false;
        _bridgeButton.Visible = false;
        _passengerLabel.Visible = false;
        _statusLabel.Visible = false;
    }

    public void SetCatalog(UnitCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        CancelTargeting();
        _cachedSelectionCount = -1;
        _cachedSelectionHash = 0;
        _cachedTargetingMode = (ContextTargetingMode)(-1);
        _cachedPassengerCount = -1;
        _cachedPassengerCapacity = -1;
        _cachedTransportId = default;
        Visible = false;
        _boardButton.Visible = false;
        _disembarkHereButton.Visible = false;
        _disembarkButton.Visible = false;
        _smokeButton.Visible = false;
        _flightToggleButton.Visible = false;
        _landAtButton.Visible = false;
        _altitudeBandButton.Visible = false;
        _flareButton.Visible = false;
        _autoFlareButton.Visible = false;
        _fastRopeButton.Visible = false;
        _slingButton.Visible = false;
        _fireMissionButton.Visible = false;
        _attackGroundButton.Visible = false;
        _enterBuildingButton.Visible = false;
        _exitBuildingButton.Visible = false;
        _garrisonRoofButton.Visible = false;
        _bridgeButton.Visible = false;
        _cachedBridgeLayerCount = -1;
        _cachedBridgePhase = (BridgeLayerPhase)255;
        _cachedBridgeProgress = -1;
        _passengerLabel.Visible = false;
        _statusLabel.Visible = false;
    }

    private void OnBoardButtonPressed()
    {
        SetTargetingMode(TargetingMode == ContextTargetingMode.BoardTransport
            ? ContextTargetingMode.None
            : ContextTargetingMode.BoardTransport);
    }

    private void OnDisembarkButtonPressed()
    {
        SetTargetingMode(TargetingMode == ContextTargetingMode.Disembark
            ? ContextTargetingMode.None
            : ContextTargetingMode.Disembark);
    }

    private void OnLandAtButtonPressed()
    {
        SetTargetingMode(TargetingMode == ContextTargetingMode.LandAt
            ? ContextTargetingMode.None
            : ContextTargetingMode.LandAt);
    }

    private void OnFastRopeButtonPressed()
    {
        SetTargetingMode(TargetingMode == ContextTargetingMode.FastRope
            ? ContextTargetingMode.None
            : ContextTargetingMode.FastRope);
    }

    private void OnSlingButtonPressed()
    {
        ContextTargetingMode desired = _cachedHeliSlingLoaded > 0
            ? ContextTargetingMode.SlingDrop
            : ContextTargetingMode.SlingPickup;
        SetTargetingMode(TargetingMode == desired ? ContextTargetingMode.None : desired);
    }

    private void OnFireMissionButtonPressed()
    {
        if (_cachedArtilleryActiveCount > 0 && TargetingMode != ContextTargetingMode.FireMission)
        {
            CancelFireMissionRequested?.Invoke();
            return;
        }
        SetTargetingMode(TargetingMode == ContextTargetingMode.FireMission
            ? ContextTargetingMode.None
            : ContextTargetingMode.FireMission);
    }

    private void OnAttackGroundButtonPressed()
    {
        SetTargetingMode(TargetingMode == ContextTargetingMode.AttackGround
            ? ContextTargetingMode.None
            : ContextTargetingMode.AttackGround);
    }

    private void OnEnterBuildingButtonPressed()
    {
        SetTargetingMode(TargetingMode == ContextTargetingMode.EnterBuilding
            ? ContextTargetingMode.None
            : ContextTargetingMode.EnterBuilding);
    }

    private void OnBridgeButtonPressed()
    {
        if (_cachedBridgePhase is BridgeLayerPhase.Deployed or BridgeLayerPhase.MovingToRetrieve)
        {
            _bridgeButton.SetPressedNoSignal(false);
            RetrieveBridgeRequested?.Invoke();
            return;
        }
        SetTargetingMode(TargetingMode == ContextTargetingMode.DeployBridge
            ? ContextTargetingMode.None
            : ContextTargetingMode.DeployBridge);
    }

    private WeaponData? FindWeaponData(string? weaponId)
    {
        if (weaponId is null || _catalog.Weapons is null) return null;
        for (int i = 0; i < _catalog.Weapons.Length; i++)
        {
            if (string.Equals(_catalog.Weapons[i].Id, weaponId, StringComparison.Ordinal))
                return _catalog.Weapons[i];
        }
        return null;
    }

    public void SetTargetingMode(ContextTargetingMode mode)
    {
        if (TargetingMode == mode) return;
        TargetingMode = mode;
        _boardButton.SetPressedNoSignal(mode == ContextTargetingMode.BoardTransport);
        _disembarkButton.SetPressedNoSignal(mode == ContextTargetingMode.Disembark);
        _enterBuildingButton.SetPressedNoSignal(mode == ContextTargetingMode.EnterBuilding);
        _bridgeButton.SetPressedNoSignal(mode == ContextTargetingMode.DeployBridge);
        TargetingModeChanged?.Invoke(mode);
    }

    public void CancelTargeting()
    {
        SetTargetingMode(ContextTargetingMode.None);
    }

    public void UpdateContext(
        HashSet<EntityId> selectedUnits,
        ClientReplica replica)
    {
        int count = selectedUnits.Count;
        if (count == 0)
        {
            if (TargetingMode != ContextTargetingMode.None)
            {
                CancelTargeting();
            }
            if (_cachedSelectionCount != 0)
            {
                _cachedSelectionCount = 0;
                _cachedSelectionHash = 0;
                _cachedTargetingMode = ContextTargetingMode.None;
                _cachedPassengerCount = -1;
                _cachedPassengerCapacity = -1;
                _cachedTransportId = default;
                _cachedSmokeCapableCount = -1;
                _cachedSmokeReadyCount = -1;
                _cachedSmokeActiveCount = -1;
                _cachedSmokeChargesTotal = -1;
                _cachedSmokeMinCooldownSec = -1;
                _cachedHeliCount = -1;
                _cachedHeliAirborneCount = -1;
                _cachedHeliLowBandCount = -1;
                _cachedHeliCrashingCount = -1;
                _cachedHeliFastRopeCapable = -1;
                _cachedHeliFastRopeActive = -1;
                _cachedHeliSlingCapable = -1;
                _cachedHeliSlingLoaded = -1;
                _cachedArtilleryCount = -1;
                _cachedArtilleryActiveCount = -1;
                _cachedArtillerySettingUpCount = -1;
                _cachedArtilleryAmmoTotal = -1;
                _cachedArtilleryMinReloadSec = -1;
                _cachedFlareCapableCount = -1;
                _cachedFlareReadyCount = -1;
                _cachedFlareActiveCount = -1;
                _cachedFlareChargesTotal = -1;
                _cachedFlareMinCooldownSec = -1;
                _cachedAutoFlaresOnCount = -1;
                _cachedMissileWarningCount = -1;
                _cachedAttackGroundCapableCount = -1;
                _cachedAttackGroundAmmoTotal = -1;
                _cachedGarrisonableInfantryCount = -1;
                _cachedGarrisonedCount = -1;
                _cachedGarrisonedRoofCount = -1;
                _cachedBridgeLayerCount = -1;
                _cachedBridgePhase = (BridgeLayerPhase)255;
                _cachedBridgeProgress = -1;
                _cachedAllBoardable = false;
                Visible = false;
            }
            return;
        }

        uint hash = 17;
        bool allBoardable = true;
        bool allInfantry = true;
        bool hasTransport = false;
        OwnUnitObservation singleTransport = default;
        int smokeCapableCount = 0;
        int smokeReadyCount = 0;
        int smokeActiveCount = 0;
        int smokeChargesTotal = 0;
        int smokeMinCooldownTicks = int.MaxValue;
        int heliCount = 0;
        int heliAirborneCount = 0;
        int heliLowBandCount = 0;
        int heliCrashingCount = 0;
        int heliFastRopeCapable = 0;
        int heliFastRopeActive = 0;
        int heliSlingCapable = 0;
        int heliSlingLoaded = 0;
        int artilleryCount = 0;
        int artilleryActiveCount = 0;
        int artillerySettingUpCount = 0;
        int artilleryAmmoTotal = 0;
        int artilleryMinReloadTicks = int.MaxValue;
        int flareCapableCount = 0;
        int flareReadyCount = 0;
        int flareActiveCount = 0;
        int flareChargesTotal = 0;
        int flareMinCooldownTicks = int.MaxValue;
        int autoFlaresOnCount = 0;
        int missileWarningCount = 0;
        int attackGroundCapableCount = 0;
        int attackGroundAmmoTotal = 0;
        int garrisonableInfantryCount = 0;
        int garrisonedCount = 0;
        int garrisonedRoofCount = 0;
        int bridgeLayerCount = 0;
        BridgeLayerPhase bridgePhase = BridgeLayerPhase.Packed;
        int bridgeProgress = 0;

        foreach (EntityId id in selectedUnits)
        {
            hash = unchecked(hash * 31 + id.Value);
            if (!replica.TryGetOwnUnit(id, out OwnUnitObservation obs))
            {
                allInfantry = false;
                allBoardable = false;
                continue;
            }

            UnitDefinition? def = obs.Definition < _catalog.Units.Length
                ? _catalog.Units[obs.Definition]
                : null;
            string? classification = def?.Classification;
            bool isInfantry = string.Equals(classification, "infantry", StringComparison.OrdinalIgnoreCase);
            bool isGarrisoned = obs.GarrisonStructureId != default;
            if (isInfantry && obs.ContainerId == default && obs.SlungById == default)
            {
                if (isGarrisoned)
                {
                    garrisonedCount++;
                    if (obs.GarrisonSlotKind == GarrisonSlotKind.Roof)
                    {
                        garrisonedRoofCount++;
                    }
                }
                else
                {
                    garrisonableInfantryCount++;
                }
            }
            bool canBoard = (!isGarrisoned && isInfantry) || (!isGarrisoned && def?.CanInternalLoad == true);
            if (!isInfantry)
            {
                allInfantry = false;
            }
            if (!canBoard || obs.SlungById != default)
            {
                allBoardable = false;
            }

            if (obs.PassengerCapacity > 0)
            {
                hasTransport = true;
                if (count == 1)
                {
                    singleTransport = obs;
                }
            }

            if (obs.HasFlightCapability)
            {
                heliCount++;
                if (obs.FlightPhase == FlightPhase.Crashing)
                {
                    heliCrashingCount++;
                }
                else if (obs.FlightPhase != FlightPhase.Ground)
                {
                    heliAirborneCount++;
                }
                if (obs.AltitudeBand == AltitudeBand.Low)
                {
                    heliLowBandCount++;
                }
                if (def?.Flight?.CanFastRope == true)
                {
                    heliFastRopeCapable++;
                }
                if ((obs.FlightFlags & FlightStateFlags.FastRopeActive) != 0)
                {
                    heliFastRopeActive++;
                }
                if (def?.Flight?.MaxSlingWeightKg > 0f)
                {
                    heliSlingCapable++;
                }
                if (obs.SlingLoadId != default)
                {
                    heliSlingLoaded++;
                }
            }

            if (obs.HasSmokeCapability)
            {
                smokeCapableCount++;
                smokeChargesTotal += obs.SmokeCharges;
                if (obs.SmokeActive)
                {
                    smokeActiveCount++;
                }
                else if (obs.SmokeCharges > 0 && obs.SmokeCooldownTicks == 0)
                {
                    smokeReadyCount++;
                }
                else if (obs.SmokeCharges > 0 && obs.SmokeCooldownTicks > 0 && obs.SmokeCooldownTicks < smokeMinCooldownTicks)
                {
                    smokeMinCooldownTicks = obs.SmokeCooldownTicks;
                }
            }

            if ((obs.CountermeasureFlags & CountermeasureFlags.HasFlares) != 0)
            {
                flareCapableCount++;
                flareChargesTotal += obs.FlareCharges;
                if ((obs.CountermeasureFlags & CountermeasureFlags.AutoFlares) != 0)
                    autoFlaresOnCount++;
                if ((obs.CountermeasureFlags & CountermeasureFlags.MissileWarning) != 0)
                    missileWarningCount++;
                if ((obs.CountermeasureFlags & CountermeasureFlags.FlaresActive) != 0)
                {
                    flareActiveCount++;
                }
                else if (obs.FlightPhase is FlightPhase.Airborne or FlightPhase.TakingOff or FlightPhase.Landing &&
                         obs.FlareCharges > 0 && obs.FlareCooldownTicks == 0)
                {
                    flareReadyCount++;
                }
                else if (obs.FlareCharges > 0 && obs.FlareCooldownTicks > 0 && obs.FlareCooldownTicks < flareMinCooldownTicks)
                {
                    flareMinCooldownTicks = obs.FlareCooldownTicks;
                }
            }

            WeaponData? weaponData = FindWeaponData(def?.Weapon);
            if (weaponData is not null && weaponData.IsIndirectFire)
            {
                artilleryCount++;
                artilleryAmmoTotal += obs.Ammunition;
                if (obs.ArtilleryFlags != ArtilleryFlags.None)
                {
                    artilleryActiveCount++;
                    if ((obs.ArtilleryFlags & ArtilleryFlags.SettingUp) != 0)
                        artillerySettingUpCount++;
                }
                if (obs.Ammunition > 0 && obs.ReloadTicksRemaining > 0 && obs.ReloadTicksRemaining < artilleryMinReloadTicks)
                {
                    artilleryMinReloadTicks = obs.ReloadTicksRemaining;
                }
            }
            else if (obs.ContainerId == default && def is not null)
            {
                bool hasAgCapable = false;
                int unitAgAmmo = 0;
                if (weaponData is not null && !weaponData.AirTargetsOnly && weaponData.StructuralDamage > 0)
                {
                    hasAgCapable = true;
                    unitAgAmmo += obs.Ammunition;
                }
                if (def.SecondaryWeapons is not null)
                {
                    for (int s = 0; s < def.SecondaryWeapons.Length && s < 2; s++)
                    {
                        WeaponData? secW = FindWeaponData(def.SecondaryWeapons[s]);
                        if (secW is not null && !secW.IsIndirectFire && !secW.AirTargetsOnly)
                        {
                            // Secondary weapons like S-5M rockets (with structural damage) or YakB-12.7 support attack ground
                            if (secW.StructuralDamage > 0 || weaponData?.StructuralDamage > 0)
                            {
                                hasAgCapable = true;
                                unitAgAmmo += s == 0 ? obs.SecondaryAmmo1 : obs.SecondaryAmmo2;
                            }
                        }
                    }
                }
                if (hasAgCapable)
                {
                    attackGroundCapableCount++;
                    attackGroundAmmoTotal += unitAgAmmo;
                }
            }

            if (def?.BridgeLayer is not null && obs.ContainerId == default && obs.SlungById == default)
            {
                bridgeLayerCount++;
                if (bridgeLayerCount == 1)
                {
                    bridgePhase = obs.BridgeLayerPhase;
                    bridgeProgress = obs.BridgeLayerProgressPercent;
                }
            }
        }

        int passengerCount = hasTransport && count == 1 ? singleTransport.PassengerCount : -1;
        int passengerCapacity = hasTransport && count == 1 ? singleTransport.PassengerCapacity : -1;
        EntityId transportId = hasTransport && count == 1 ? singleTransport.Id : default;
        int smokeMinCooldownSec = smokeMinCooldownTicks < int.MaxValue
            ? (int)MathF.Ceiling(smokeMinCooldownTicks * Simulation.TickSeconds)
            : 0;
        int artilleryMinReloadSec = artilleryMinReloadTicks < int.MaxValue
            ? (int)MathF.Ceiling(artilleryMinReloadTicks * Simulation.TickSeconds)
            : 0;
        int flareMinCooldownSec = flareMinCooldownTicks < int.MaxValue
            ? (int)MathF.Ceiling(flareMinCooldownTicks * Simulation.TickSeconds)
            : 0;

        // Skip layout/string updates if unchanged
        if (_cachedSelectionCount == count &&
            _cachedSelectionHash == hash &&
            _cachedTargetingMode == TargetingMode &&
            _cachedPassengerCount == passengerCount &&
            _cachedPassengerCapacity == passengerCapacity &&
            _cachedTransportId == transportId &&
            _cachedSmokeCapableCount == smokeCapableCount &&
            _cachedSmokeReadyCount == smokeReadyCount &&
            _cachedSmokeActiveCount == smokeActiveCount &&
            _cachedSmokeChargesTotal == smokeChargesTotal &&
            _cachedSmokeMinCooldownSec == smokeMinCooldownSec &&
            _cachedHeliCount == heliCount &&
            _cachedHeliAirborneCount == heliAirborneCount &&
            _cachedHeliLowBandCount == heliLowBandCount &&
            _cachedHeliCrashingCount == heliCrashingCount &&
            _cachedHeliFastRopeCapable == heliFastRopeCapable &&
            _cachedHeliFastRopeActive == heliFastRopeActive &&
            _cachedHeliSlingCapable == heliSlingCapable &&
            _cachedHeliSlingLoaded == heliSlingLoaded &&
            _cachedArtilleryCount == artilleryCount &&
            _cachedArtilleryActiveCount == artilleryActiveCount &&
            _cachedArtillerySettingUpCount == artillerySettingUpCount &&
            _cachedArtilleryAmmoTotal == artilleryAmmoTotal &&
            _cachedArtilleryMinReloadSec == artilleryMinReloadSec &&
            _cachedFlareCapableCount == flareCapableCount &&
            _cachedFlareReadyCount == flareReadyCount &&
            _cachedFlareActiveCount == flareActiveCount &&
            _cachedFlareChargesTotal == flareChargesTotal &&
            _cachedFlareMinCooldownSec == flareMinCooldownSec &&
            _cachedAutoFlaresOnCount == autoFlaresOnCount &&
            _cachedMissileWarningCount == missileWarningCount &&
            _cachedAttackGroundCapableCount == attackGroundCapableCount &&
            _cachedAttackGroundAmmoTotal == attackGroundAmmoTotal &&
            _cachedGarrisonableInfantryCount == garrisonableInfantryCount &&
            _cachedGarrisonedCount == garrisonedCount &&
            _cachedGarrisonedRoofCount == garrisonedRoofCount &&
            _cachedBridgeLayerCount == bridgeLayerCount &&
            _cachedBridgePhase == bridgePhase &&
            _cachedBridgeProgress == bridgeProgress &&
            _cachedAllBoardable == allBoardable)
        {
            return;
        }

        _cachedSelectionCount = count;
        _cachedSelectionHash = hash;
        _cachedTargetingMode = TargetingMode;
        _cachedPassengerCount = passengerCount;
        _cachedPassengerCapacity = passengerCapacity;
        _cachedTransportId = transportId;
        _cachedSmokeCapableCount = smokeCapableCount;
        _cachedSmokeReadyCount = smokeReadyCount;
        _cachedSmokeActiveCount = smokeActiveCount;
        _cachedSmokeChargesTotal = smokeChargesTotal;
        _cachedSmokeMinCooldownSec = smokeMinCooldownSec;
        _cachedHeliCount = heliCount;
        _cachedHeliAirborneCount = heliAirborneCount;
        _cachedHeliLowBandCount = heliLowBandCount;
        _cachedHeliCrashingCount = heliCrashingCount;
        _cachedHeliFastRopeCapable = heliFastRopeCapable;
        _cachedHeliFastRopeActive = heliFastRopeActive;
        _cachedHeliSlingCapable = heliSlingCapable;
        _cachedHeliSlingLoaded = heliSlingLoaded;
        _cachedArtilleryCount = artilleryCount;
        _cachedArtilleryActiveCount = artilleryActiveCount;
        _cachedArtillerySettingUpCount = artillerySettingUpCount;
        _cachedArtilleryAmmoTotal = artilleryAmmoTotal;
        _cachedArtilleryMinReloadSec = artilleryMinReloadSec;
        _cachedFlareCapableCount = flareCapableCount;
        _cachedFlareReadyCount = flareReadyCount;
        _cachedFlareActiveCount = flareActiveCount;
        _cachedFlareChargesTotal = flareChargesTotal;
        _cachedFlareMinCooldownSec = flareMinCooldownSec;
        _cachedAutoFlaresOnCount = autoFlaresOnCount;
        _cachedMissileWarningCount = missileWarningCount;
        _cachedAttackGroundCapableCount = attackGroundCapableCount;
        _cachedAttackGroundAmmoTotal = attackGroundAmmoTotal;
        _cachedGarrisonableInfantryCount = garrisonableInfantryCount;
        _cachedGarrisonedCount = garrisonedCount;
        _cachedGarrisonedRoofCount = garrisonedRoofCount;
        _cachedBridgeLayerCount = bridgeLayerCount;
        _cachedBridgePhase = bridgePhase;
        _cachedBridgeProgress = bridgeProgress;
        _cachedAllBoardable = allBoardable;

        bool hasBridgeLayerUi = bridgeLayerCount > 0;
        _bridgeButton.Visible = hasBridgeLayerUi;
        if (hasBridgeLayerUi)
        {
            if (TargetingMode == ContextTargetingMode.DeployBridge)
            {
                _bridgeButton.Disabled = false;
                _bridgeButton.SetPressedNoSignal(true);
                _bridgeButton.Text = "CANCEL [Esc]";
            }
            else if (bridgePhase == BridgeLayerPhase.Deploying)
            {
                _bridgeButton.Disabled = true;
                _bridgeButton.SetPressedNoSignal(false);
                _bridgeButton.Text = $"DEPLOYING {bridgeProgress}%";
            }
            else if (bridgePhase == BridgeLayerPhase.Retrieving)
            {
                _bridgeButton.Disabled = true;
                _bridgeButton.SetPressedNoSignal(false);
                _bridgeButton.Text = $"RETRIEVING {bridgeProgress}%";
            }
            else if (bridgePhase is BridgeLayerPhase.Deployed or BridgeLayerPhase.MovingToRetrieve)
            {
                _bridgeButton.Disabled = false;
                _bridgeButton.SetPressedNoSignal(false);
                _bridgeButton.Text = "RETRIEVE [B]";
            }
            else if (bridgePhase == BridgeLayerPhase.Expended)
            {
                _bridgeButton.Disabled = true;
                _bridgeButton.SetPressedNoSignal(false);
                _bridgeButton.Text = "BRIDGE LOST";
            }
            else
            {
                _bridgeButton.Disabled = false;
                _bridgeButton.SetPressedNoSignal(false);
                _bridgeButton.Text = "LAY BRIDGE [B]";
            }
        }

        bool hasEnterBuildingUi = garrisonableInfantryCount > 0 || garrisonedCount > 0;
        bool hasGarrisonedUi = garrisonedCount > 0;
        _enterBuildingButton.Visible = hasEnterBuildingUi;
        if (hasEnterBuildingUi)
        {
            _enterBuildingButton.Disabled = false;
            _enterBuildingButton.Text = TargetingMode == ContextTargetingMode.EnterBuilding
                ? "CANCEL [Esc]"
                : (garrisonableInfantryCount > 0 ? "GARRISON [N]" : "MOVE / ASSAULT [N]");
        }
        _exitBuildingButton.Visible = hasGarrisonedUi;
        // Infantry auto-distributes inside buildings and auto-descends from rooftop after Fast-Rope;
        // hide manual roof/inside toggle for standard riflemen to keep controls clean.
        _garrisonRoofButton.Visible = false;
        if (hasGarrisonedUi)
        {
            _exitBuildingButton.Disabled = false;
        }

        bool hasAttackGroundUi = attackGroundCapableCount > 0;
        _attackGroundButton.Visible = hasAttackGroundUi;
        if (hasAttackGroundUi)
        {
            if (TargetingMode == ContextTargetingMode.AttackGround)
            {
                _attackGroundButton.Disabled = false;
                _attackGroundButton.Text = "CANCEL [Esc]";
            }
            else if (attackGroundAmmoTotal <= 0)
            {
                _attackGroundButton.Disabled = true;
                _attackGroundButton.Text = "NO AMMO (0)";
            }
            else
            {
                _attackGroundButton.Disabled = false;
                _attackGroundButton.Text = "ATTACK GROUND [T]";
            }
        }

        bool hasArtilleryUi = artilleryCount > 0;
        _fireMissionButton.Visible = hasArtilleryUi;
        if (hasArtilleryUi)
        {
            if (TargetingMode == ContextTargetingMode.FireMission)
            {
                _fireMissionButton.Disabled = false;
                _fireMissionButton.Text = "CANCEL TARGET [Esc]";
            }
            else if (artilleryActiveCount > 0)
            {
                _fireMissionButton.Disabled = false;
                _fireMissionButton.Text = "STOP BARRAGE [B]";
            }
            else if (artilleryAmmoTotal <= 0)
            {
                _fireMissionButton.Disabled = true;
                _fireMissionButton.Text = "NO ROCKETS (0)";
            }
            else
            {
                _fireMissionButton.Disabled = false;
                _fireMissionButton.Text = $"FIRE BARRAGE [B] ({artilleryAmmoTotal})";
            }
        }

        bool hasSmokeUi = smokeCapableCount > 0;
        _smokeButton.Visible = hasSmokeUi;
        if (hasSmokeUi)
        {
            if (smokeReadyCount > 0)
            {
                _smokeButton.Disabled = false;
                _smokeButton.Text = $"SMOKE [G] ({smokeChargesTotal})";
            }
            else if (smokeActiveCount > 0)
            {
                _smokeButton.Disabled = true;
                _smokeButton.Text = "LAYING SMOKE...";
            }
            else if (smokeChargesTotal > 0 && smokeMinCooldownSec > 0)
            {
                _smokeButton.Disabled = true;
                _smokeButton.Text = $"SMOKE CD {smokeMinCooldownSec}s";
            }
            else
            {
                _smokeButton.Disabled = true;
                _smokeButton.Text = "SMOKE (0)";
            }
        }

        bool hasHeliUi = heliCount > 0;
        bool allCrashing = hasHeliUi && heliCrashingCount == heliCount;

        bool hasFlareUi = flareCapableCount > 0;
        _flareButton.Visible = hasFlareUi;
        _autoFlareButton.Visible = hasFlareUi;
        if (hasFlareUi)
        {
            _autoFlareButton.Disabled = allCrashing;
            _autoFlareButton.Text = autoFlaresOnCount > 0 ? "AUTO: ON" : "AUTO: OFF";
            if (flareActiveCount > 0)
            {
                _flareButton.Disabled = true;
                _flareButton.Text = $"FLARES ACTIVE ({flareChargesTotal})";
            }
            else if (flareReadyCount > 0)
            {
                _flareButton.Disabled = false;
                _flareButton.Text = missileWarningCount > 0
                    ? $"! FLARES [G] ({flareChargesTotal}) !"
                    : $"FLARES [G] ({flareChargesTotal})";
            }
            else if (flareChargesTotal > 0 && flareMinCooldownSec > 0)
            {
                _flareButton.Disabled = true;
                _flareButton.Text = $"FLARES CD {flareMinCooldownSec}s";
            }
            else if (flareChargesTotal > 0 && heliAirborneCount == 0)
            {
                _flareButton.Disabled = true;
                _flareButton.Text = $"FLARES ({flareChargesTotal})";
            }
            else
            {
                _flareButton.Disabled = true;
                _flareButton.Text = "FLARES (0)";
            }
        }

        _flightToggleButton.Visible = hasHeliUi;
        _landAtButton.Visible = hasHeliUi;
        _altitudeBandButton.Visible = hasHeliUi;
        bool showFastRope = hasHeliUi && heliFastRopeCapable > 0 && (passengerCount > 0 || count > 1);
        bool showSling = hasHeliUi && heliSlingCapable > 0;
        _fastRopeButton.Visible = showFastRope;
        _slingButton.Visible = showSling;
        if (hasHeliUi)
        {
            _flightToggleButton.Disabled = allCrashing;
            _landAtButton.Disabled = allCrashing;
            _altitudeBandButton.Disabled = allCrashing;
            _flightToggleButton.Text = heliAirborneCount > 0 ? "LAND HERE [L]" : "TAKE OFF [L]";
            _landAtButton.Text = TargetingMode == ContextTargetingMode.LandAt ? "CANCEL LAND" : "LAND AT...";
            _altitudeBandButton.Text = heliLowBandCount > 0 ? "ALT: LOW [H]" : "ALT: HIGH [H]";
            if (showFastRope)
            {
                _fastRopeButton.Disabled = allCrashing;
                _fastRopeButton.Text = TargetingMode == ContextTargetingMode.FastRope
                    ? "CANCEL ROPE"
                    : (heliFastRopeActive > 0 ? "ROPING..." : "FAST-ROPE [F]");
            }
            if (showSling)
            {
                _slingButton.Disabled = allCrashing;
                if (heliSlingLoaded > 0)
                {
                    _slingButton.Text = TargetingMode == ContextTargetingMode.SlingDrop ? "CANCEL DROP" : "DROP SLING [K]";
                }
                else
                {
                    _slingButton.Text = TargetingMode == ContextTargetingMode.SlingPickup ? "CANCEL SLING" : "SLING PICKUP [K]";
                }
            }
        }

        if (hasGarrisonedUi && !allBoardable)
        {
            if (TargetingMode != ContextTargetingMode.None &&
                !(hasEnterBuildingUi && TargetingMode == ContextTargetingMode.EnterBuilding))
            {
                CancelTargeting();
            }
            Visible = true;
            _boardButton.Visible = false;
            _disembarkHereButton.Visible = false;
            _disembarkButton.Visible = false;
            _passengerLabel.Visible = false;
            _statusLabel.Visible = true;
            _statusLabel.Text = TargetingMode == ContextTargetingMode.EnterBuilding
                ? "Click adjacent section to transfer or assault (Esc to cancel)"
                : (garrisonedRoofCount >= garrisonedCount
                    ? $"Garrisoned on roof ({garrisonedCount}) - U: exit, Y: inside, N: adjacent"
                    : $"Garrisoned inside ({garrisonedCount}) - U: exit, Y: roof, N: adjacent");
        }
        else if (allBoardable && count > 0)
        {
            Visible = true;
            _boardButton.Visible = true;
            _boardButton.Text = TargetingMode == ContextTargetingMode.BoardTransport
                ? "CANCEL BOARDING"
                : (allInfantry ? "BOARD TRANSPORT" : "LOAD RAMP");
            _disembarkHereButton.Visible = false;
            _disembarkButton.Visible = false;
            _passengerLabel.Visible = false;
            _statusLabel.Visible = true;
            _statusLabel.Text = TargetingMode == ContextTargetingMode.EnterBuilding
                ? "Click a building section to garrison (Esc to cancel)"
                : TargetingMode == ContextTargetingMode.BoardTransport
                    ? (allInfantry
                        ? "Click friendly transport to board (Esc to cancel)"
                        : "Click landed cargo helicopter to drive up ramp (Esc to cancel)")
                    : (allInfantry
                        ? (count == 1 ? "1 infantry selected (RMB building to garrison)" : $"{count} infantry selected (RMB building to garrison)")
                        : "Light cargo vehicle (can load ramp)");
        }
        else if (hasTransport && count == 1)
        {
            Visible = true;
            _boardButton.Visible = false;
            _passengerLabel.Visible = true;
            _passengerLabel.Text = $"Passengers: {singleTransport.PassengerCount}/{singleTransport.PassengerCapacity}";

            if (singleTransport.PassengerCount > 0)
            {
                _disembarkHereButton.Visible = true;
                _disembarkButton.Visible = true;
                _disembarkButton.Text = TargetingMode == ContextTargetingMode.Disembark
                    ? "CANCEL UNLOAD"
                    : "UNLOAD AT...";
                _statusLabel.Visible = true;
                _statusLabel.Text = TargetingMode == ContextTargetingMode.LandAt
                    ? "Click clear terrain to land (Esc to cancel)"
                    : TargetingMode == ContextTargetingMode.FastRope
                        ? "Click drop zone for fast-rope insertion (forests OK, Esc to cancel)"
                        : TargetingMode == ContextTargetingMode.SlingPickup
                            ? "Click friendly light/APC vehicle to sling-load (Esc to cancel)"
                            : TargetingMode == ContextTargetingMode.SlingDrop
                                ? "Click clear ground to release sling cargo (Esc to cancel)"
                                : TargetingMode == ContextTargetingMode.Disembark
                                    ? "Click ground destination to unload at (Esc to cancel)"
                                    : hasHeliUi
                                        ? (allCrashing ? "Mayday - crashing"
                                            : heliFastRopeActive > 0 ? "Fast-roping troops"
                                            : heliSlingLoaded > 0 ? "Carrying sling cargo"
                                            : (heliAirborneCount > 0 ? "Airborne - land or fast-rope" : "Landed - ready for disembarkation"))
                                        : "Ready for disembarkation";
            }
            else
            {
                _disembarkHereButton.Visible = false;
                _disembarkButton.Visible = false;
                _statusLabel.Visible = true;
                _statusLabel.Text = TargetingMode == ContextTargetingMode.LandAt
                    ? "Click clear terrain to land (Esc to cancel)"
                    : TargetingMode == ContextTargetingMode.SlingPickup
                        ? "Click friendly light/APC vehicle to sling-load (Esc to cancel)"
                        : TargetingMode == ContextTargetingMode.SlingDrop
                            ? "Click clear ground to release sling cargo (Esc to cancel)"
                            : hasHeliUi
                                ? (allCrashing ? "Mayday - crashing"
                                    : heliSlingLoaded > 0 ? "Carrying external sling cargo"
                                    : (heliAirborneCount > 0 ? "Airborne hover / transit" : "Landed on LZ"))
                                : "Empty transport";
            }
        }
        else if (hasHeliUi)
        {
            if (TargetingMode != ContextTargetingMode.None &&
                TargetingMode != ContextTargetingMode.LandAt &&
                TargetingMode != ContextTargetingMode.FastRope &&
                TargetingMode != ContextTargetingMode.SlingPickup &&
                TargetingMode != ContextTargetingMode.SlingDrop)
            {
                CancelTargeting();
            }
            Visible = true;
            _boardButton.Visible = false;
            _disembarkHereButton.Visible = false;
            _disembarkButton.Visible = false;
            _passengerLabel.Visible = false;
            _statusLabel.Visible = true;
            _statusLabel.Text = TargetingMode == ContextTargetingMode.LandAt
                ? "Click clear terrain to land (Esc to cancel)"
                : TargetingMode == ContextTargetingMode.FastRope
                    ? "Click drop zone for fast-rope insertion (forests OK, Esc to cancel)"
                    : TargetingMode == ContextTargetingMode.SlingPickup
                        ? "Click friendly vehicle to sling-load (Esc to cancel)"
                        : TargetingMode == ContextTargetingMode.SlingDrop
                            ? "Click clear ground to release sling cargo (Esc to cancel)"
                            : allCrashing
                                ? "Mayday - crashing"
                                : heliAirborneCount > 0
                                    ? "Airborne rotorcraft (L: land, H: alt, F: rope, K: sling)"
                                    : "Landed rotorcraft (L: take off, H: alt, K: sling)";
        }
        else if (hasArtilleryUi)
        {
            if (TargetingMode != ContextTargetingMode.None &&
                TargetingMode != ContextTargetingMode.FireMission)
            {
                CancelTargeting();
            }
            Visible = true;
            _boardButton.Visible = false;
            _disembarkHereButton.Visible = false;
            _disembarkButton.Visible = false;
            _passengerLabel.Visible = false;
            _statusLabel.Visible = true;
            _statusLabel.Text = TargetingMode == ContextTargetingMode.FireMission
                ? "Click target area for rocket barrage (Esc to cancel)"
                : artillerySettingUpCount > 0
                    ? "Elevating launcher rack - preparing barrage..."
                    : artilleryActiveCount > 0
                        ? $"Firing rocket salvo ({artilleryAmmoTotal} rockets left)"
                        : artilleryAmmoTotal <= 0
                            ? "Rockets depleted (0 remaining)"
                            : artilleryMinReloadSec > 0
                                ? $"Reloading salvo ({artilleryMinReloadSec}s) - B to queue target"
                                : "Rocket artillery ready (press B to target barrage)";
        }
        else if (hasSmokeUi)
        {
            if (TargetingMode != ContextTargetingMode.None &&
                !(hasAttackGroundUi && TargetingMode == ContextTargetingMode.AttackGround))
            {
                CancelTargeting();
            }
            Visible = true;
            _boardButton.Visible = false;
            _disembarkHereButton.Visible = false;
            _disembarkButton.Visible = false;
            _passengerLabel.Visible = false;
            _statusLabel.Visible = true;
            _statusLabel.Text = TargetingMode == ContextTargetingMode.AttackGround
                ? "Click building floor or ground point to fire (Esc to cancel)"
                : smokeActiveCount > 0
                    ? "Smoke screen active (blocks sight)"
                    : smokeReadyCount > 0
                        ? (hasAttackGroundUi ? "G: smoke screen  |  T: attack ground/building" : "Press G to lay smoke screen")
                        : smokeChargesTotal > 0
                            ? $"Smoke recharging ({smokeMinCooldownSec}s)"
                            : "Smoke charges depleted";
        }
        else if (hasBridgeLayerUi)
        {
            if (TargetingMode != ContextTargetingMode.None &&
                TargetingMode != ContextTargetingMode.DeployBridge)
            {
                CancelTargeting();
            }
            Visible = true;
            _boardButton.Visible = false;
            _disembarkHereButton.Visible = false;
            _disembarkButton.Visible = false;
            _passengerLabel.Visible = false;
            _statusLabel.Visible = true;
            _statusLabel.Text = TargetingMode == ContextTargetingMode.DeployBridge
                ? "Click a riverbank to lay pontoon bridge (Esc to cancel)"
                : bridgePhase switch
                {
                    BridgeLayerPhase.MovingToDeploy => "Moving to riverbank launch point...",
                    BridgeLayerPhase.Deploying => $"Deploying pontoon bridge ({bridgeProgress}%) - move to abort",
                    BridgeLayerPhase.Deployed => "Pontoon bridge deployed - press B to retrieve",
                    BridgeLayerPhase.MovingToRetrieve => "Moving to bridge end for retrieval...",
                    BridgeLayerPhase.Retrieving => $"Retrieving pontoon bridge ({bridgeProgress}%)",
                    BridgeLayerPhase.Expended => "Pontoon bridge destroyed - kit expended",
                    _ => "Bridge kit packed - press B to lay across river"
                };
        }
        else if (hasAttackGroundUi)
        {
            if (TargetingMode != ContextTargetingMode.None &&
                TargetingMode != ContextTargetingMode.AttackGround)
            {
                CancelTargeting();
            }
            Visible = true;
            _boardButton.Visible = false;
            _disembarkHereButton.Visible = false;
            _disembarkButton.Visible = false;
            _passengerLabel.Visible = false;
            _statusLabel.Visible = true;
            _statusLabel.Text = TargetingMode == ContextTargetingMode.AttackGround
                ? "Click building floor or ground point to fire (Esc to cancel)"
                : "Press T to target a building floor or ground point";
        }
        else
        {
            if (TargetingMode != ContextTargetingMode.None)
            {
                CancelTargeting();
            }
            Visible = false;
        }
    }
}
