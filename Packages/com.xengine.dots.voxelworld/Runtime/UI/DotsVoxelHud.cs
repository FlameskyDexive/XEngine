using System;
using System.Collections.Generic;
using System.Text;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>Live hang-glider flight &amp; anti-stutter streaming telemetry rendered on the flight HUD.</summary>
public readonly record struct GliderFlightHudState(
    string BiomeLabel,
    float AltitudeY,
    float AirspeedBlocksPerSec,
    float BankDegrees,
    double LiveFps,
    double RollingP95CpuMs,
    double RollingMaxCpuMs,
    int StreamedColsThisFrame,
    string TimeLabel);

/// <summary>
/// Authentic Minecraft Survival/Creative HUD + DOTS Large-World Telemetry Overlay built on XEngine's native
/// <see cref="GameCanvas"/>, <see cref="UIImage"/>, pixel-art <see cref="Sprite"/>s, and <see cref="TextComponent"/>:
/// - Classic 9-slot stone Hotbar with golden active slot border, color-coded pixel item icons &amp; live stack counts
/// - 10 crimson pixel-art Hearts, 10 golden Hunger Drumsticks, and emerald XP Level bar (in Survival mode)
/// - Interactive Crafting &amp; Furnace Smelting overlay ([E]/[C]) + status toast banner
/// - Toggleable DOTS telemetry &amp; Glider Flight HUD (throttled to 4 Hz -> 0 B on non-HUD frames)
/// </summary>
public sealed class DotsVoxelHud : IDisposable
{
    private readonly StringBuilder _sb = new(1024);
    private readonly List<Texture2D> _ownedTextures = new(8);
    private readonly List<Sprite> _ownedSprites = new(8);

    private GameObject? _canvasGo;
    private UIImage? _telemetryBackdrop;
    private TextComponent? _telemetryText;
    private TextComponent? _crosshairText;
    private TextComponent? _hotbarText;

    // Authentic MC Pixel-Art Survival Widgets
    private GameObject? _mcBarRoot;
    private GameObject? _survivalVitalsRoot;
    private GameObject? _craftingPanelRoot;
    private readonly UIImage[] _slotFrames = new UIImage[9];
    private readonly UIImage[] _slotIcons = new UIImage[9];
    private readonly TextComponent[] _slotCounts = new TextComponent[9];
    private readonly UIImage[] _heartIcons = new UIImage[10];
    private readonly UIImage[] _hungerIcons = new UIImage[10];
    private UIImage? _xpBarFill;
    private TextComponent? _xpLevelText;
    private TextComponent? _heldNameText;
    private TextComponent? _toastText;
    private TextComponent? _craftingPanelText;

    private Sprite? _solidSprite;
    private Sprite? _heartFullSprite;
    private Sprite? _heartHalfSprite;
    private Sprite? _heartEmptySprite;
    private Sprite? _hungerFullSprite;
    private Sprite? _hungerEmptySprite;

    private float _refreshTimer;
    private bool _disposed;

    // Dirty-tracking state to eliminate redundant retained-mode GameCanvas rebuilds on idle frames!
    private bool _widgetsInitialized;
    private bool _lastShowHotbar;
    private bool _lastShowVitals;
    private bool _lastShowCrafting;
    private string _lastCrosshair = string.Empty;
    private string _lastTelemetry = string.Empty;
    private string _lastHotbar = string.Empty;
    private int _lastSelectedSlot = -1;
    private readonly VoxelItemStack[] _lastSlotStacks = new VoxelItemStack[9];
    private bool _lastCreativeMode;
    private readonly sbyte[] _lastHeartStates = new sbyte[10];
    private readonly sbyte[] _lastHungerStates = new sbyte[10];
    private float _lastXpWidth = -1f;
    private int _lastXpLevel = -1;
    private string _lastHeldName = string.Empty;
    private string _lastToast = string.Empty;
    private string _lastCraftingText = string.Empty;

    public void AttachToScene(Scene scene)
    {
        _canvasGo = new GameObject("DotsVoxelHudCanvas");
        _canvasGo.AddComponent<GameCanvas>();

        BuildPixelSprites();

        // Single sleek translucent backdrop panel + 1 crisp TextComponent (halves retained-mode text rebuild cost vs dual-label drop shadow!)
        _telemetryBackdrop = CreatePanel(_canvasGo, "TelemetryBackdrop",
            new Float2(0f, 1f), new Float2(0f, 1f), new Float2(0f, 1f), new Float2(920f, 84f), new Float2(10f, -8f),
            new Color(0.03f, 0.05f, 0.09f, 0.56f));

        _telemetryText = CreateLabel(_canvasGo, "TelemetryLabel", 17, TextAlignment.Top | TextAlignment.Left,
            new Float2(0f, 1f), new Float2(0.84f, 1f), new Float2(0f, 1f), new Float2(0f, 240f), new Float2(18f, -14f),
            new Color(0.98f, 0.99f, 1.0f, 1f));

        _crosshairText = CreateLabel(_canvasGo, "CrosshairLabel", 22, TextAlignment.Center | TextAlignment.Middle,
            new Float2(0.5f, 0.5f), new Float2(0.5f, 0.5f), new Float2(0.5f, 0.5f), new Float2(32f, 32f), Float2.Zero,
            new Color(1f, 1f, 1f, 0.78f));
        _crosshairText.Text = "+";
        _lastCrosshair = "+";
        Array.Fill(_lastHeartStates, (sbyte)-1);
        Array.Fill(_lastHungerStates, (sbyte)-1);

        _hotbarText = CreateLabel(_canvasGo, "HotbarLabel", 15, TextAlignment.Bottom | TextAlignment.Middle,
            new Float2(0f, 0f), new Float2(1f, 0f), new Float2(0.5f, 0f), new Float2(-32f, 44f), new Float2(0f, 12f),
            new Color(1f, 0.97f, 0.84f, 1f));

        BuildMinecraftSurvivalWidgets(_canvasGo);
        SetSurvivalWidgetsVisible(false, false, false);

        scene.Add(_canvasGo);
    }

    private void BuildPixelSprites()
    {
        _solidSprite = CreatePixelSprite("McUiWhite", 2, 2, (_, _) => (255, 255, 255, 255));

        // 9x9 crisp MC Heart pixel art (Full, Half, Empty)
        string[] heartArt =
        [
            "..XX.XX..",
            ".XFFXFXX.",
            "XFFWFFFFX",
            "XFFFFFFFX",
            "XFFFFFFFX",
            ".XFFFFFX.",
            "..XFFFX..",
            "...XFX...",
            "....X....",
        ];
        _heartFullSprite = BuildMaskedSprite("McHeartFull", heartArt, (c, x) => c switch
        {
            'X' => (28, 12, 16, 255),
            'W' => (255, 198, 204, 255),
            'F' => (228, 34, 42, 255),
            _ => (0, 0, 0, 0),
        });
        _heartHalfSprite = BuildMaskedSprite("McHeartHalf", heartArt, (c, x) => c switch
        {
            'X' => Rgba(28, 12, 16, 255),
            'W' => x < 5 ? Rgba(255, 198, 204, 255) : Rgba(52, 42, 46, 255),
            'F' => x < 5 ? Rgba(228, 34, 42, 255) : Rgba(52, 42, 46, 255),
            _ => Rgba(0, 0, 0, 0),
        });
        _heartEmptySprite = BuildMaskedSprite("McHeartEmpty", heartArt, (c, _) => c switch
        {
            'X' => (26, 22, 26, 230),
            'W' or 'F' => (54, 48, 52, 200),
            _ => (0, 0, 0, 0),
        });

        // 9x9 crisp MC Hunger Drumstick pixel art
        string[] shankArt =
        [
            "....XXX..",
            "...XMMMX.",
            "..XMMHMWX",
            "..XMMMMMX",
            ".XMMMMMX.",
            ".XMMMX...",
            "..XBX....",
            ".XBBX....",
            ".XX......",
        ];
        _hungerFullSprite = BuildMaskedSprite("McHungerFull", shankArt, (c, _) => c switch
        {
            'X' => (36, 22, 12, 255),
            'M' => (196, 114, 52, 255),
            'H' => (238, 168, 92, 255),
            'W' => (246, 212, 164, 255),
            'B' => (236, 228, 206, 255),
            _ => (0, 0, 0, 0),
        });
        _hungerEmptySprite = BuildMaskedSprite("McHungerEmpty", shankArt, (c, _) => c switch
        {
            'X' => (28, 24, 22, 220),
            'M' or 'H' or 'W' or 'B' => (62, 54, 48, 185),
            _ => (0, 0, 0, 0),
        });
    }

    private void BuildMinecraftSurvivalWidgets(GameObject root)
    {
        // 1. Classic 9-Slot MC Hotbar centered at bottom!
        _mcBarRoot = new GameObject("McHotbarRoot");
        _mcBarRoot.SetParent(root, false);
        var barRect = _mcBarRoot.AddComponent<RectTransform>();
        barRect.AnchorMin = new Float2(0.5f, 0f);
        barRect.AnchorMax = new Float2(0.5f, 0f);
        barRect.Pivot = new Float2(0.5f, 0f);
        barRect.SizeDelta = new Float2(486f, 58f);
        barRect.AnchoredPosition = new Float2(0f, 14f);

        CreatePanel(_mcBarRoot, "HotbarBg", new Float2(0f, 0f), new Float2(1f, 1f), new Float2(0.5f, 0.5f),
            Float2.Zero, Float2.Zero, new Color(0.10f, 0.11f, 0.14f, 0.86f));

        for (int i = 0; i < 9; i++)
        {
            float cx = -216f + i * 54f;
            _slotFrames[i] = CreatePanel(_mcBarRoot, $"SlotFrame_{i}", new Float2(0.5f, 0.5f), new Float2(0.5f, 0.5f),
                new Float2(0.5f, 0.5f), new Float2(48f, 48f), new Float2(cx, 0f), new Color(0.24f, 0.25f, 0.30f, 0.92f));

            CreatePanel(_mcBarRoot, $"SlotInner_{i}", new Float2(0.5f, 0.5f), new Float2(0.5f, 0.5f),
                new Float2(0.5f, 0.5f), new Float2(40f, 40f), new Float2(cx, 0f), new Color(0.13f, 0.14f, 0.17f, 0.95f));

            _slotIcons[i] = CreatePanel(_mcBarRoot, $"SlotIcon_{i}", new Float2(0.5f, 0.5f), new Float2(0.5f, 0.5f),
                new Float2(0.5f, 0.5f), new Float2(26f, 26f), new Float2(cx, 2f), Color.White);

            _slotCounts[i] = CreateLabel(_mcBarRoot, $"SlotCount_{i}", 13, TextAlignment.Bottom | TextAlignment.Right,
                new Float2(0.5f, 0.5f), new Float2(0.5f, 0.5f), new Float2(0.5f, 0.5f), new Float2(40f, 22f), new Float2(cx - 2f, -11f),
                new Color(1f, 0.98f, 0.90f, 1f));
        }

        _heldNameText = CreateLabel(_mcBarRoot, "HeldItemLabel", 15, TextAlignment.Center | TextAlignment.Middle,
            new Float2(0.5f, 1f), new Float2(0.5f, 1f), new Float2(0.5f, 0f), new Float2(460f, 24f), new Float2(0f, 42f),
            new Color(1f, 0.96f, 0.78f, 1f));

        _toastText = CreateLabel(_mcBarRoot, "ToastBanner", 15, TextAlignment.Center | TextAlignment.Middle,
            new Float2(0.5f, 1f), new Float2(0.5f, 1f), new Float2(0.5f, 0f), new Float2(680f, 26f), new Float2(0f, 68f),
            new Color(0.55f, 0.98f, 0.68f, 1f));

        // 2. Survival Vitals: 10 Hearts (left) + 10 Hunger Drumsticks (right) + Emerald XP Bar (center)
        _survivalVitalsRoot = new GameObject("McSurvivalVitals");
        _survivalVitalsRoot.SetParent(_mcBarRoot, false);
        var vitRect = _survivalVitalsRoot.AddComponent<RectTransform>();
        vitRect.AnchorMin = new Float2(0.5f, 1f);
        vitRect.AnchorMax = new Float2(0.5f, 1f);
        vitRect.Pivot = new Float2(0.5f, 0f);
        vitRect.SizeDelta = new Float2(486f, 42f);
        vitRect.AnchoredPosition = new Float2(0f, 4f);

        // XP Progress Bar
        CreatePanel(_survivalVitalsRoot, "XpBg", new Float2(0.5f, 0f), new Float2(0.5f, 0f), new Float2(0.5f, 0f),
            new Float2(476f, 8f), new Float2(0f, 2f), new Color(0.08f, 0.12f, 0.08f, 0.90f));
        _xpBarFill = CreatePanel(_survivalVitalsRoot, "XpFill", new Float2(0.5f, 0f), new Float2(0.5f, 0f), new Float2(0f, 0f),
            new Float2(180f, 6f), new Float2(-237f, 3f), new Color(0.32f, 0.92f, 0.28f, 1f));
        _xpLevelText = CreateLabel(_survivalVitalsRoot, "XpLevel", 14, TextAlignment.Center | TextAlignment.Middle,
            new Float2(0.5f, 0f), new Float2(0.5f, 0f), new Float2(0.5f, 0f), new Float2(60f, 20f), new Float2(0f, 6f),
            new Color(0.56f, 1.0f, 0.36f, 1f));

        // 10 Crimson Pixel Hearts (left) & 10 Hunger Drumsticks (right)
        for (int i = 0; i < 10; i++)
        {
            _heartIcons[i] = CreateSpriteIcon(_survivalVitalsRoot, $"Heart_{i}", _heartFullSprite!,
                new Float2(18f, 18f), new Float2(-228f + i * 20f, 24f));
            _hungerIcons[i] = CreateSpriteIcon(_survivalVitalsRoot, $"Hunger_{i}", _hungerFullSprite!,
                new Float2(18f, 18f), new Float2(48f + i * 20f, 24f));
        }

        // 3. Interactive Crafting Table & Furnace Overlay ([E] / [C])
        _craftingPanelRoot = new GameObject("McCraftingPanel");
        _craftingPanelRoot.SetParent(root, false);
        var panelRect = _craftingPanelRoot.AddComponent<RectTransform>();
        panelRect.AnchorMin = new Float2(0.5f, 0.5f);
        panelRect.AnchorMax = new Float2(0.5f, 0.5f);
        panelRect.Pivot = new Float2(0.5f, 0.5f);
        panelRect.SizeDelta = new Float2(680f, 380f);
        panelRect.AnchoredPosition = new Float2(0f, 28f);

        CreatePanel(_craftingPanelRoot, "CraftBorder", new Float2(0f, 0f), new Float2(1f, 1f), new Float2(0.5f, 0.5f),
            Float2.Zero, Float2.Zero, new Color(0.54f, 0.56f, 0.62f, 0.94f));
        CreatePanel(_craftingPanelRoot, "CraftBg", new Float2(0f, 0f), new Float2(1f, 1f), new Float2(0.5f, 0.5f),
            new Float2(-8f, -8f), Float2.Zero, new Color(0.11f, 0.12f, 0.15f, 0.93f));

        _craftingPanelText = CreateLabel(_craftingPanelRoot, "CraftBody", 16, TextAlignment.Top | TextAlignment.Left,
            new Float2(0f, 0f), new Float2(1f, 1f), new Float2(0.5f, 0.5f), new Float2(-36f, -32f), Float2.Zero,
            new Color(0.96f, 0.96f, 0.92f, 1f));
    }

    private void SetSurvivalWidgetsVisible(bool showHotbar, bool showVitals, bool showCrafting)
    {
        bool effVitals = showHotbar && showVitals;
        if (_widgetsInitialized && showHotbar == _lastShowHotbar && effVitals == _lastShowVitals && showCrafting == _lastShowCrafting)
            return;
        _widgetsInitialized = true;
        _lastShowHotbar = showHotbar;
        _lastShowVitals = effVitals;
        _lastShowCrafting = showCrafting;
        if (_mcBarRoot is not null) _mcBarRoot.Enabled = showHotbar;
        if (_survivalVitalsRoot is not null) _survivalVitalsRoot.Enabled = effVitals;
        if (_craftingPanelRoot is not null) _craftingPanelRoot.Enabled = showCrafting;
    }

    private void SetCrosshair(string text)
    {
        if (_crosshairText is null || string.Equals(_lastCrosshair, text, StringComparison.Ordinal)) return;
        _lastCrosshair = text;
        _crosshairText.Text = text;
    }

    private void SetTelemetry(string text, float backdropHeight = 84f)
    {
        if (_telemetryText is null) return;
        bool hasText = !string.IsNullOrEmpty(text);
        if (_telemetryBackdrop is not null)
        {
            if (_telemetryBackdrop.GameObject.Enabled != hasText)
                _telemetryBackdrop.GameObject.Enabled = hasText;
            if (hasText)
            {
                var r = _telemetryBackdrop.GameObject.GetComponent<RectTransform>();
                if (r is not null && MathF.Abs(r.SizeDelta.Y - backdropHeight) > 1f)
                    r.SizeDelta = new Float2(920f, backdropHeight);
            }
        }
        if (string.Equals(_lastTelemetry, text, StringComparison.Ordinal)) return;
        _lastTelemetry = text;
        _telemetryText.Text = text;
    }

    private void SetHotbarText(string text)
    {
        if (_hotbarText is null || string.Equals(_lastHotbar, text, StringComparison.Ordinal)) return;
        _lastHotbar = text;
        _hotbarText.Text = text;
    }

    /// <summary>Updates the authentic pixel-art Minecraft Survival/Creative HUD (Hotbar, Hearts, Hunger, XP, Crafting/Furnace).</summary>
    public void UpdateSurvivalHud(DotsVoxelWorldHost host, in DotsVoxelTelemetrySnapshot snap, float fps, bool showTelemetry, float dt, bool force = false)
    {
        if (_telemetryText is null) return;
        SetCrosshair(host.CraftingPanelOpen ? string.Empty : "+");
        SetHotbarText(string.Empty);
        SetSurvivalWidgetsVisible(showHotbar: true, showVitals: !host.Inventory.CreativeMode, showCrafting: host.CraftingPanelOpen);

        // Refresh 9-slot Pixel Hotbar, Held Name, Toast, and Survival Vitals ONLY when a value actually changes!
        int sel = Math.Clamp(host.Inventory.SelectedHotbarIndex, 0, 8);
        bool creative = host.Inventory.CreativeMode;
        bool slotModeChanged = creative != _lastCreativeMode || sel != _lastSelectedSlot;
        for (int i = 0; i < 9; i++)
        {
            VoxelItemStack stack = host.Inventory.GetSlot(i);
            bool frameDirty = force || slotModeChanged;
            if (frameDirty && (i == sel || i == _lastSelectedSlot || force || _lastSelectedSlot < 0))
            {
                _slotFrames[i].Color = (i == sel)
                    ? new Color(0.98f, 0.84f, 0.28f, 1.0f)
                    : new Color(0.28f, 0.30f, 0.35f, 0.90f);
            }

            ref VoxelItemStack prev = ref _lastSlotStacks[i];
            if (force || _lastSelectedSlot < 0 || creative != _lastCreativeMode
                || prev.Item != stack.Item || prev.Count != stack.Count
                || prev.Durability != stack.Durability || prev.MaxDurability != stack.MaxDurability)
            {
                prev = stack;
                if (stack.IsEmpty)
                {
                    _slotIcons[i].Color = new Color(0f, 0f, 0f, 0f);
                    _slotCounts[i].Text = string.Empty;
                }
                else
                {
                    _slotIcons[i].Color = VoxelItemCatalog.GetItemIconColor(stack.Item);
                    _slotCounts[i].Text = stack.MaxDurability > 0
                        ? (creative ? string.Empty : $"{(stack.Durability * 100 / Math.Max(1, stack.MaxDurability))}%")
                        : (stack.Count > 1 ? stack.Count.ToString() : string.Empty);
                }
            }
        }
        _lastSelectedSlot = sel;
        _lastCreativeMode = creative;

        VoxelItemStack selStack = host.Inventory.SelectedStack;
        string heldLabel = selStack.IsEmpty
            ? "Empty Hand"
            : (host.Mining.IsMining
                ? $"{VoxelItemCatalog.GetDisplayName(selStack.Item)}  [Mining {host.Mining.Progress * 100f:F0}%]"
                : VoxelItemCatalog.GetDisplayName(selStack.Item));
        if (_heldNameText is not null && (force || !string.Equals(_lastHeldName, heldLabel, StringComparison.Ordinal)))
        {
            _lastHeldName = heldLabel;
            _heldNameText.Text = heldLabel;
        }
        string toast = host.StatusToast;
        if (_toastText is not null && (force || !string.Equals(_lastToast, toast, StringComparison.Ordinal)))
        {
            _lastToast = toast;
            _toastText.Text = toast;
        }

        // Refresh 10 Pixel Hearts, 10 Hunger Drumsticks, and Emerald XP Bar ONLY on change!
        if (!creative)
        {
            float hp = host.Vitals.Health;
            float hunger = host.Vitals.Hunger;
            for (int i = 0; i < 10; i++)
            {
                float hVal = hp - i * 2f;
                sbyte hState = hVal >= 1.5f ? (sbyte)2 : (hVal >= 0.5f ? (sbyte)1 : (sbyte)0);
                if (force || _lastHeartStates[i] != hState)
                {
                    _lastHeartStates[i] = hState;
                    _heartIcons[i].Sprite = hState == 2 ? _heartFullSprite! : (hState == 1 ? _heartHalfSprite! : _heartEmptySprite!);
                }
                sbyte fState = (hunger - i * 2f) >= 1.0f ? (sbyte)1 : (sbyte)0;
                if (force || _lastHungerStates[i] != fState)
                {
                    _lastHungerStates[i] = fState;
                    _hungerIcons[i].Sprite = fState == 1 ? _hungerFullSprite! : _hungerEmptySprite!;
                }
            }
            float xpW = MathF.Max(4f, MathF.Round(474f * Math.Clamp(host.Vitals.XpProgress, 0f, 1f)));
            if (_xpBarFill is not null && (force || MathF.Abs(xpW - _lastXpWidth) > 0.5f))
            {
                _lastXpWidth = xpW;
                var r = _xpBarFill.GameObject.GetComponent<RectTransform>();
                if (r is not null) r.SizeDelta = new Float2(xpW, 6f);
            }
            if (_xpLevelText is not null && (force || _lastXpLevel != host.Vitals.XpLevel))
            {
                _lastXpLevel = host.Vitals.XpLevel;
                _xpLevelText.Text = host.Vitals.XpLevel.ToString();
            }
        }

        // Throttle text telemetry + crafting panel updates to 2 Hz (eliminates retained-mode text rebuild spikes!)
        _refreshTimer -= dt;
        if (!force && _refreshTimer > 0f) return;
        _refreshTimer = 0.50f;

        // 1. Compact top-left status / telemetry
        if (showTelemetry)
        {
            _sb.Clear();
            _sb.Append("XEngine DOTS Minecraft  |  ")
               .Append(creative ? "CREATIVE" : "SURVIVAL")
               .Append("  |  Weather: ").Append(host.Weather.TargetWeather)
               .Append("  |  FPS: ").Append(fps.ToString("F0"))
               .Append(" (CPU ").Append(snap.TotalCpuStepMs.ToString("F2")).Append(" ms, ")
               .Append(snap.SteadyStateEcsAllocBytes).Append(" B)\n")
               .Append("World: ").Append(snap.LoadedColumns).Append(" cols (")
               .Append((snap.ActiveVoxels / 1_000_000.0).ToString("F1")).Append("M vox)  |  ECS: ")
               .Append(snap.TotalEcsEntities.ToString("N0")).Append(" ents  |  Saved Edits: ")
               .Append(host.SaveSystem.RecordedEditCount).Append('\n')
               .Append("[LMB] Mine/Attack  [RMB] Place/Door/Eat/Craft  [E] Craft/Furnace  [M] Survival/Creative  [R] Weather  [F6/F9] Save/Load  [G] Glider");
            SetTelemetry(_sb.ToString());
        }
        else
        {
            SetTelemetry(string.Empty);
        }

        // 4. Refresh Interactive Crafting & Furnace Smelting Panel when open!
        if (host.CraftingPanelOpen && _craftingPanelText is not null)
        {
            _sb.Clear();
            _sb.Append("MINECRAFT CRAFTING TABLE & FURNACE  (Press [1..9] to Craft  |  [Q] Smelt/Collect  |  [E] Close)\n")
               .Append("-------------------------------------------------------------------------------\n");
            for (int i = 0; i < 9 && i < VoxelCraftingBook.Recipes.Length; i++)
            {
                VoxelCraftingRecipe r = VoxelCraftingBook.Recipes[i];
                bool ok = VoxelCraftingBook.CanCraft(host.Inventory, r, nearCraftingTable: true);
                _sb.Append(ok ? " [READY] " : " [ --- ] ").Append(i + 1).Append(". ").Append(r.Name).Append("  <-  ");
                for (int k = 0; k < r.Ingredients.Length; k++)
                {
                    if (k > 0) _sb.Append(" + ");
                    var ing = r.Ingredients[k];
                    _sb.Append(ing.Count).Append('x').Append(VoxelItemCatalog.GetDisplayName(ing.Item))
                       .Append('(').Append(host.Inventory.CountOf(ing.Item)).Append(')');
                }
                _sb.Append('\n');
            }

            VoxelFurnaceState f = host.ActiveFurnace;
            _sb.Append("-------------------------------------------------------------------------------\n")
               .Append("FURNACE:  Input=").Append(f.InputSlot.IsEmpty ? "Empty" : $"{VoxelItemCatalog.GetDisplayName(f.InputSlot.Item)} x{f.InputSlot.Count}")
               .Append("  |  Fuel=").Append(f.FuelSlot.IsEmpty ? (f.IsLit ? "Burning" : "Empty") : $"{VoxelItemCatalog.GetDisplayName(f.FuelSlot.Item)} x{f.FuelSlot.Count}")
               .Append("  |  Progress=").Append((f.SmeltFraction * 100f).ToString("F0")).Append('%')
               .Append("  |  Output=").Append(f.OutputSlot.IsEmpty ? "Empty" : $"{VoxelItemCatalog.GetDisplayName(f.OutputSlot.Item)} x{f.OutputSlot.Count}")
               .Append("\nBACKPACK: Logs=").Append(host.Inventory.CountOf(VoxelItemId.OakLog))
               .Append("  Planks=").Append(host.Inventory.CountOf(VoxelItemId.OakPlanks))
               .Append("  Sticks=").Append(host.Inventory.CountOf(VoxelItemId.Stick))
               .Append("  Coal=").Append(host.Inventory.CountOf(VoxelItemId.Coal))
               .Append("  RawIron=").Append(host.Inventory.CountOf(VoxelItemId.RawIron))
               .Append("  Iron=").Append(host.Inventory.CountOf(VoxelItemId.IronIngot))
               .Append("  Diamond=").Append(host.Inventory.CountOf(VoxelItemId.Diamond));

            string craftStr = _sb.ToString();
            if (force || !string.Equals(_lastCraftingText, craftStr, StringComparison.Ordinal))
            {
                _lastCraftingText = craftStr;
                _craftingPanelText.Text = craftStr;
            }
        }
    }

    public void UpdateFlightHud(in DotsVoxelTelemetrySnapshot snap, in GliderFlightHudState flight, float dt, bool force = false)
    {
        if (_telemetryText is null) return;
        SetCrosshair(string.Empty);
        SetSurvivalWidgetsVisible(false, false, false);

        _refreshTimer -= dt;
        if (!force && _refreshTimer > 0f) return;
        _refreshTimer = 0.50f;

        _sb.Clear();
        _sb.Append("XEngine DOTS Hang-Glider Flight  |  Zone: ").Append(flight.BiomeLabel)
           .Append("  |  ").Append(flight.TimeLabel).Append('\n')
           .Append("Flight: Alt Y=").Append(flight.AltitudeY.ToString("F1"))
           .Append("  |  Speed=").Append(flight.AirspeedBlocksPerSec.ToString("F1")).Append(" blk/s")
           .Append("  |  Bank=").Append(flight.BankDegrees.ToString("+0.0;-0.0;0.0")).Append(" deg\n")
           .Append("Perf: ").Append(flight.LiveFps.ToString("F0")).Append(" FPS")
           .Append("  |  CPU=").Append(snap.TotalCpuStepMs.ToString("F2")).Append(" ms")
           .Append(" (P95=").Append(flight.RollingP95CpuMs.ToString("F2"))
           .Append(" / Max=").Append(flight.RollingMaxCpuMs.ToString("F2")).Append(" ms)\n")
           .Append("Stream & Lamps: Gen=").Append(snap.GenMs.ToString("F2"))
           .Append("  Light=").Append(snap.LightMs.ToString("F2"))
           .Append("  Mesh=").Append(snap.MeshMs.ToString("F2"))
           .Append("  Upload=").Append(snap.UploadMs.ToString("F2"))
           .Append(" ms  (+").Append(flight.StreamedColsThisFrame).Append(" cols)\n")
           .Append("World: ").Append(snap.LoadedColumns).Append(" cols (")
           .Append((snap.ActiveVoxels / 1_000_000.0).ToString("F1")).Append("M vox)  |  Vis=")
           .Append(snap.VisibleColumns).Append("  Culled=").Append(snap.CulledColumns)
           .Append("  |  Tris=").Append(((snap.OpaqueTriangles + snap.WaterTriangles) / 1000.0).ToString("F0")).Append("k\n")
           .Append("ECS: ").Append(snap.TotalEcsEntities.ToString("N0")).Append(" ents  |  DrawCalls=")
           .Append(snap.RenderDrawCalls).Append("  |  Slabs=").Append(snap.SlabPoolMB.ToString("F1")).Append(" MiB (Reuse ")
           .Append((snap.SlabReuseRatio * 100.0).ToString("F1")).Append("%)");

        SetTelemetry(_sb.ToString(), backdropHeight: 152f);
        SetHotbarText("20-BIOME GLIDER CONTINENT  |  Day Directional Sun (Plains..Mushroom) -> Sunset (Crystal/Snow) -> Moonlit Night & Lamps (Ice..Volcano..Dungeon)  |  [G] Glider [V] Cam [F5] Sun/Night [F7] Quality");
    }

    public void UpdateHud(in DotsVoxelTelemetrySnapshot snap, float fps, int selectedHotbar, bool visible, float dt, bool force = false)
    {
        if (_telemetryText is null) return;
        SetSurvivalWidgetsVisible(false, false, false);

        if (!visible)
        {
            SetTelemetry(string.Empty);
            SetHotbarText(string.Empty);
            return;
        }

        _refreshTimer -= dt;
        if (!force && _refreshTimer > 0f) return;
        _refreshTimer = 0.25f;

        _sb.Clear();
        _sb.Append("XEngine DOTS Voxel Large World  |  Tier: ").Append(snap.Tier)
           .Append(" (R=").Append(snap.ViewDistance).Append(")\n")
           .Append("FPS: ").Append(fps.ToString("F1"))
           .Append("  |  CPU Step: ").Append(snap.TotalCpuStepMs.ToString("F2")).Append(" ms")
           .Append("  |  ECS Alloc: ").Append(snap.SteadyStateEcsAllocBytes).Append(" B/frame\n")
           .Append("Terrain: ").Append(snap.LoadedColumns).Append(" cols (")
           .Append((snap.ActiveVoxels / 1_000_000.0).ToString("F1")).Append("M voxels)  |  Visible: ")
           .Append(snap.VisibleColumns).Append(" / Culled: ").Append(snap.CulledColumns).Append('\n')
           .Append("Mesh Tris: Opaque ").Append((snap.OpaqueTriangles / 1000.0).ToString("F0")).Append("k  Water ")
           .Append((snap.WaterTriangles / 1000.0).ToString("F1")).Append("k  |  Render Calls: ")
           .Append(snap.RenderDrawCalls).Append(" (Dyn Inst: ").Append(snap.DynamicBatches).Append(")\n")
           .Append("Dynamic ECS: ").Append(snap.TotalEcsEntities.ToString("N0"))
           .Append(" ents (Flora ").Append(snap.FloraEntities.ToString("N0"))
           .Append("  Mobs ").Append(snap.MobCount.ToString("N0"))
           .Append(" [").Append(snap.MobPartEntities.ToString("N0")).Append(" parts])\n")
           .Append("Slabs: ").Append(snap.ActiveBlockSlabs).Append(" blk / ").Append(snap.ActiveLightSlabs)
           .Append(" lit (").Append(snap.SlabPoolMB.ToString("F1")).Append(" MiB, Reuse ")
           .Append((snap.SlabReuseRatio * 100.0).ToString("F1")).Append("%)\n")
           .Append("Jobs: ").Append(snap.Jobs.WorkerCount).Append(" workers  |  Cull ")
           .Append(snap.CullMs.ToString("F3")).Append(" ms  |  MobSim ")
           .Append(snap.MobSimMs.ToString("F2")).Append(" ms  |  LTW ")
           .Append(snap.LtwMs.ToString("F2")).Append(" ms");

        SetTelemetry(_sb.ToString(), backdropHeight: 168f);

        _sb.Clear();
        VoxelId[] bar = VoxelCatalog.HotbarBlocks;
        for (int i = 0; i < bar.Length; i++)
        {
            if (i > 0) _sb.Append("  ");
            _sb.Append(i == selectedHotbar ? "[" : " ")
               .Append(i + 1).Append(':').Append(bar[i])
               .Append(i == selectedHotbar ? "]" : " ");
        }
        _sb.Append("   |   WASD/Mouse  LMB:Dig  RMB:Place  E:Craft  M:Survival  R:Weather  F6/F9:Save");
        SetHotbarText(_sb.ToString());
    }

    private UIImage CreatePanel(GameObject parent, string name, Float2 aMin, Float2 aMax, Float2 pivot, Float2 size, Float2 pos, Color color)
    {
        var go = new GameObject(name);
        go.SetParent(parent, false);
        var rect = go.AddComponent<RectTransform>();
        rect.AnchorMin = aMin; rect.AnchorMax = aMax; rect.Pivot = pivot;
        rect.SizeDelta = size; rect.AnchoredPosition = pos;
        var img = go.AddComponent<UIImage>();
        img.Sprite = _solidSprite!;
        img.Color = color;
        return img;
    }

    private UIImage CreateSpriteIcon(GameObject parent, string name, Sprite sprite, Float2 size, Float2 pos)
    {
        var go = new GameObject(name);
        go.SetParent(parent, false);
        var rect = go.AddComponent<RectTransform>();
        rect.AnchorMin = new Float2(0.5f, 0f); rect.AnchorMax = new Float2(0.5f, 0f);
        rect.Pivot = new Float2(0.5f, 0.5f); rect.SizeDelta = size; rect.AnchoredPosition = pos;
        var img = go.AddComponent<UIImage>();
        img.Sprite = sprite;
        img.Color = Color.White;
        return img;
    }

    private static (byte r, byte g, byte b, byte a) Rgba(int r, int g, int b, int a)
        => ((byte)r, (byte)g, (byte)b, (byte)a);

    private Sprite BuildMaskedSprite(string name, string[] rows, Func<char, int, (byte r, byte g, byte b, byte a)> map)
    {
        int h = rows.Length;
        int w = rows[0].Length;
        return CreatePixelSprite(name, w, h, (x, y) => map(rows[h - 1 - y][x], x));
    }

    private Sprite CreatePixelSprite(string name, int w, int h, Func<int, int, (byte r, byte g, byte b, byte a)> sampler)
    {
        byte[] rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (r, g, b, a) = sampler(x, y);
                int o = (y * w + x) * 4;
                rgba[o + 0] = r; rgba[o + 1] = g; rgba[o + 2] = b; rgba[o + 3] = a;
            }
        var tex = new Texture2D((uint)w, (uint)h, false, TextureImageFormat.Color4b) { Name = name };
        tex.SetData<byte>(rgba.AsMemory());
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        tex.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
        _ownedTextures.Add(tex);
        Sprite spr = Sprite.CreateFullTexture(tex);
        _ownedSprites.Add(spr);
        return spr;
    }

    private static TextComponent CreateLabel(
        GameObject parent,
        string name,
        int fontSize,
        TextAlignment align,
        Float2 anchorMin,
        Float2 anchorMax,
        Float2 pivot,
        Float2 sizeDelta,
        Float2 anchoredPos,
        Color color)
    {
        var go = new GameObject(name);
        go.SetParent(parent, worldPositionStays: false);
        var txt = go.AddComponent<TextComponent>();
        txt.Size = fontSize;
        txt.Alignment = align;
        txt.TextColor = color;
        var rect = go.GetComponent<RectTransform>() ?? go.AddComponent<RectTransform>();
        rect.AnchorMin = anchorMin;
        rect.AnchorMax = anchorMax;
        rect.Pivot = pivot;
        rect.SizeDelta = sizeDelta;
        rect.AnchoredPosition = anchoredPos;
        return txt;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        bool alive = Graphics.BackendDevice != null && Graphics.BackendDevice.IsInitialized;
        for (int i = 0; i < _ownedSprites.Count; i++)
        {
            if (alive) _ownedSprites[i].Dispose();
            else GC.SuppressFinalize(_ownedSprites[i]);
        }
        for (int i = 0; i < _ownedTextures.Count; i++)
        {
            if (alive) _ownedTextures[i].Dispose();
            else GC.SuppressFinalize(_ownedTextures[i]);
        }
        _ownedSprites.Clear();
        _ownedTextures.Clear();
    }
}
