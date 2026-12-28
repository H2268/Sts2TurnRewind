using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;

namespace Sts2TurnRewind;

/// <summary>
/// Sleek obsidian-and-gold circular icon buttons positioned cleanly right above NEndTurnButton.
/// Displays only crisp SDF icons + a compact turn-number badge (no text clutter), with tooltips on hover
/// and full controller focus navigation support.
/// </summary>
internal sealed class RewindHudController
{
    private static readonly Color BgNormal = new(0.11f, 0.14f, 0.20f, 0.92f);
    private static readonly Color BgHover = new(0.18f, 0.23f, 0.32f, 0.98f);
    private static readonly Color BgPressed = new(0.08f, 0.10f, 0.15f, 0.96f);
    private static readonly Color BgDisabled = new(0.09f, 0.10f, 0.13f, 0.55f);

    private static readonly Color GoldBorder = new(0.78f, 0.65f, 0.36f, 0.95f);
    private static readonly Color GoldBorderHover = new(0.98f, 0.85f, 0.50f, 1.0f);
    private static readonly Color GoldBorderFocus = new(1.0f, 0.92f, 0.55f, 1.0f);
    private static readonly Color GoldBorderDisabled = new(0.42f, 0.38f, 0.30f, 0.45f);

    private static readonly Color IconTintActive = new(0.96f, 0.91f, 0.78f, 1.0f);
    private static readonly Color IconTintDisabled = new(0.55f, 0.55f, 0.58f, 0.45f);

    internal static RewindHudController? ActiveInstance { get; private set; }

    private readonly NCombatUi _combatUi;
    private readonly Control _root;
    private readonly HBoxContainer _buttonBar;

    private readonly Button _restartTurnBtn;
    private readonly TextureRect _restartIcon;
    private readonly PanelContainer _restartBadge;
    private readonly Label _restartBadgeLabel;

    private readonly Button _prevTurnBtn;
    private readonly TextureRect _prevIcon;
    private readonly PanelContainer _prevBadge;
    private readonly Label _prevBadgeLabel;

    private readonly Label _toastLabel;
    private Tween? _toastTween;
    private bool _controllerNavRestricted;
    private bool _disposed;

    private RewindHudController(NCombatUi parent)
    {
        _combatUi = parent;

        _root = new Control
        {
            Name = "Sts2TurnRewindHud",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = 40
        };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);

        _buttonBar = new HBoxContainer
        {
            Name = "RewindButtonBar",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false
        };
        _buttonBar.AddThemeConstantOverride("separation", 12);

        // Button 1: Previous Turn (left)
        (_prevTurnBtn, _prevIcon, _prevBadge, _prevBadgeLabel) = CreateIconBadgeButton(
            IconFactory.GetPrevTurnIcon(),
            "退回上一回合 (Backspace)");
        _prevTurnBtn.Pressed += () => TurnRewindManager.RewindPreviousTurn();
        _buttonBar.AddChild(_prevTurnBtn);

        // Button 2: Restart Current Turn (right)
        (_restartTurnBtn, _restartIcon, _restartBadge, _restartBadgeLabel) = CreateIconBadgeButton(
            IconFactory.GetRestartTurnIcon(),
            "重开当前回合 (F4)");
        _restartTurnBtn.Pressed += () => TurnRewindManager.RewindCurrentTurn();
        _buttonBar.AddChild(_restartTurnBtn);

        _root.AddChild(_buttonBar);

        _toastLabel = new Label
        {
            Name = "RewindToast",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Modulate = new Color(1f, 1f, 1f, 0f),
            CustomMinimumSize = new Vector2(180f, 28f)
        };
        _toastLabel.AddThemeFontSizeOverride("font_size", 18);
        _toastLabel.AddThemeColorOverride("font_color", new Color(0.98f, 0.89f, 0.62f, 1f));
        _toastLabel.AddThemeColorOverride("font_outline_color", Colors.Black);
        _toastLabel.AddThemeConstantOverride("outline_size", 4);
        _root.AddChild(_toastLabel);

        // Frequent lightweight timer to sync smoothly with EndTurnButton position & enabled state
        var timer = new Godot.Timer
        {
            WaitTime = 0.05,
            Autostart = true,
            OneShot = false
        };
        timer.Timeout += OnTick;
        _root.AddChild(timer);

        _root.TreeExited += Dispose;

        TurnRewindManager.StateChanged += RefreshButtons;
        TurnRewindManager.ToastRequested += ShowToast;
        CombatManager.Instance.TurnStarted += OnCombatEventRefresh;
        CombatManager.Instance.TurnEnded += OnCombatEventRefresh;

        parent.AddChild(_root);
        ActiveInstance = this;
        SyncPositionToEndTurnButton();
        RefreshButtons();
    }

    internal static void AttachTo(NCombatUi ui)
    {
        if (ui.GetNodeOrNull<Control>("Sts2TurnRewindHud") != null)
        {
            return;
        }

        _ = new RewindHudController(ui);
        ModEntry.Logger.Info("Attached compact TurnRewind icon HUD near EndTurnButton.");
    }

    internal static void AttachToGameOverScreen(NGameOverScreen screen)
    {
        if (screen.GetNodeOrNull<Control>("Sts2TurnRewindGameOver") != null)
        {
            return;
        }

        var root = new Control
        {
            Name = "Sts2TurnRewindGameOver",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = 100
        };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);

        var snap = TurnRewindManager.CurrentTurnSnapshot;
        var (btn, _, badge, badgeLabel) = CreateIconBadgeButton(
            IconFactory.GetPrevTurnIcon(),
            snap != null ? $"倒退回第 {snap.PlayerTurnNumber} 回合开始 (F4 / Backspace)" : "倒退回上一回合 (F4 / Backspace)",
            diameter: 64f);

        badge.Visible = snap != null;
        if (snap != null)
        {
            badgeLabel.Text = snap.PlayerTurnNumber.ToString();
        }

        btn.AnchorLeft = 0.5f;
        btn.AnchorRight = 0.5f;
        btn.AnchorTop = 0.78f;
        btn.AnchorBottom = 0.78f;
        btn.OffsetLeft = -32f;
        btn.OffsetRight = 32f;
        btn.OffsetTop = -32f;
        btn.OffsetBottom = 32f;

        btn.Pressed += () =>
        {
            if (GodotObject.IsInstanceValid(screen) && TurnRewindManager.CanRewindFromGameOver())
            {
                TurnRewindManager.RewindFromGameOver(screen);
            }
        };

        root.AddChild(btn);
        screen.AddChild(root);

        // Wire controller focus navigation on the Game Over screen so D-pad/stick immediately reaches the Rewind button
        var btnPath = btn.GetPath();
        var screenPath = screen.GetPath();
        screen.FocusNeighborTop = btnPath;
        screen.FocusNeighborBottom = btnPath;
        screen.FocusNeighborLeft = btnPath;
        screen.FocusNeighborRight = btnPath;

        btn.FocusNeighborTop = screenPath;
        btn.FocusNeighborBottom = btnPath;
        btn.FocusNeighborLeft = btnPath;
        btn.FocusNeighborRight = btnPath;

        ModEntry.Logger.Info("Attached TurnRewind icon button with controller focus to NGameOverScreen.");
    }

    internal static void HideGameOverRewindButton(NGameOverScreen screen)
    {
        if (!GodotObject.IsInstanceValid(screen))
        {
            return;
        }

        var overlay = screen.GetNodeOrNull<Control>("Sts2TurnRewindGameOver");
        if (overlay != null && GodotObject.IsInstanceValid(overlay))
        {
            overlay.Visible = false;
            foreach (var child in overlay.GetChildren())
            {
                if (child is Button btn)
                {
                    btn.Disabled = true;
                    btn.FocusMode = Control.FocusModeEnum.None;
                }
            }
        }
    }

    internal static bool IsGameOverRewindVisible(NGameOverScreen screen)
    {
        if (!GodotObject.IsInstanceValid(screen))
        {
            return false;
        }

        var overlay = screen.GetNodeOrNull<Control>("Sts2TurnRewindGameOver");
        return overlay != null && GodotObject.IsInstanceValid(overlay) && overlay.Visible;
    }

    internal void SetControllerNavigationRestricted(bool restricted)
    {
        _controllerNavRestricted = restricted;
        UpdateButtonFocusModes();
        if (!restricted)
        {
            UpdateControllerFocusNeighbors(NCombatRoom.Instance);
        }
    }

    internal Button? GetPrimaryFocusableButton()
    {
        if (_disposed || _controllerNavRestricted || !GodotObject.IsInstanceValid(_buttonBar) || !_buttonBar.Visible)
        {
            return null;
        }

        if (_restartTurnBtn.Visible && !_restartTurnBtn.Disabled)
        {
            return _restartTurnBtn;
        }
        if (_prevTurnBtn.Visible && !_prevTurnBtn.Disabled)
        {
            return _prevTurnBtn;
        }
        return null;
    }

    internal void UpdateControllerFocusNeighbors(NCombatRoom? room)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_root) || !_root.IsInsideTree())
        {
            return;
        }

        UpdateButtonFocusModes();

        var primaryBtn = GetPrimaryFocusableButton();
        if (primaryBtn == null)
        {
            return;
        }

        var leftBtn = (_prevTurnBtn.Visible && !_prevTurnBtn.Disabled) ? _prevTurnBtn : _restartTurnBtn;
        var rightBtn = (_restartTurnBtn.Visible && !_restartTurnBtn.Disabled) ? _restartTurnBtn : _prevTurnBtn;

        var hand = _combatUi.Hand;
        Control? handTarget = null;
        if (hand != null && GodotObject.IsInstanceValid(hand))
        {
            var holders = hand.CardHolderContainer.GetChildren().OfType<NHandCardHolder>().ToList();
            handTarget = holders.Count > 0 ? holders[^1] : hand.CardHolderContainer;
        }

        List<NCreature> creatures = room != null && GodotObject.IsInstanceValid(room)
            ? room.CreatureNodes.Where(n => GodotObject.IsInstanceValid(n) && n.IsInteractable).OrderBy(n => n.GlobalPosition.X).ToList()
            : new List<NCreature>();

        Control? firstCreature = creatures.Count > 0 ? creatures[0].Hitbox : null;
        Control? lastCreature = creatures.Count > 0 ? creatures[^1].Hitbox : null;

        // Wire internal left/right between our two rewind buttons and into the creature ring
        if (leftBtn == rightBtn)
        {
            leftBtn.FocusNeighborLeft = (lastCreature ?? handTarget ?? leftBtn).GetPath();
            leftBtn.FocusNeighborRight = (firstCreature ?? handTarget ?? leftBtn).GetPath();
        }
        else
        {
            leftBtn.FocusNeighborLeft = (lastCreature ?? handTarget ?? rightBtn).GetPath();
            leftBtn.FocusNeighborRight = rightBtn.GetPath();

            rightBtn.FocusNeighborLeft = leftBtn.GetPath();
            rightBtn.FocusNeighborRight = (firstCreature ?? handTarget ?? leftBtn).GetPath();
        }

        // Pressing Up returns to hand (or rightmost enemy if hand is empty); Down stays on self
        Control? upTarget = handTarget ?? lastCreature;
        if (upTarget != null)
        {
            _prevTurnBtn.FocusNeighborTop = upTarget.GetPath();
            _restartTurnBtn.FocusNeighborTop = upTarget.GetPath();
        }
        _prevTurnBtn.FocusNeighborBottom = _prevTurnBtn.GetPath();
        _restartTurnBtn.FocusNeighborBottom = _restartTurnBtn.GetPath();

        // Allow navigating Right past the rightmost creature directly onto the rewind buttons
        if (lastCreature != null)
        {
            lastCreature.FocusNeighborRight = leftBtn.GetPath();
        }
        if (firstCreature != null)
        {
            firstCreature.FocusNeighborLeft = rightBtn.GetPath();
        }

        // Also wire hand cards' Down neighbor so pressing Down from any card in hand jumps straight to Rewind
        WireHandDownNeighbors(hand);
    }

    internal void WireHandDownNeighbors(NPlayerHand? hand)
    {
        if (hand == null || !GodotObject.IsInstanceValid(hand))
        {
            return;
        }

        var primaryBtn = GetPrimaryFocusableButton();
        var holders = hand.CardHolderContainer.GetChildren().OfType<NHandCardHolder>().ToList();

        if (primaryBtn == null)
        {
            hand.CardHolderContainer.FocusNeighborBottom = hand.CardHolderContainer.GetPath();
            foreach (var holder in holders)
            {
                holder.FocusNeighborBottom = holder.GetPath();
            }
            return;
        }

        var btnPath = primaryBtn.GetPath();
        hand.CardHolderContainer.FocusNeighborBottom = btnPath;
        foreach (var holder in holders)
        {
            holder.FocusNeighborBottom = btnPath;
        }
    }

    private void UpdateButtonFocusModes()
    {
        if (_disposed || !GodotObject.IsInstanceValid(_root))
        {
            return;
        }

        bool canFocus = !_controllerNavRestricted && _buttonBar.Visible;
        _restartTurnBtn.FocusMode = (canFocus && _restartTurnBtn.Visible && !_restartTurnBtn.Disabled)
            ? Control.FocusModeEnum.All
            : Control.FocusModeEnum.None;
        _prevTurnBtn.FocusMode = (canFocus && _prevTurnBtn.Visible && !_prevTurnBtn.Disabled)
            ? Control.FocusModeEnum.All
            : Control.FocusModeEnum.None;
    }

    private void OnTick()
    {
        if (_disposed || !GodotObject.IsInstanceValid(_root) || !_root.IsInsideTree())
        {
            return;
        }

        SyncPositionToEndTurnButton();
        RefreshButtons();
    }

    private void SyncPositionToEndTurnButton()
    {
        var endTurn = _combatUi.EndTurnButton;
        if (endTurn == null || !GodotObject.IsInstanceValid(endTurn))
        {
            return;
        }

        // Position cleanly just above the End Turn button, horizontally centered over it
        Vector2 endPos = endTurn.Position;
        int visibleCount = (_prevTurnBtn.Visible ? 1 : 0) + (_restartTurnBtn.Visible ? 1 : 0);
        float barWidth = visibleCount <= 1 ? 52f : 116f;
        float endCenterX = endPos.X + MathF.Max(endTurn.Size.X, 180f) * 0.5f;
        Vector2 targetPos = new(endCenterX - barWidth * 0.5f, endPos.Y - 64f);

        _buttonBar.Position = targetPos;
        _toastLabel.Position = new Vector2(endCenterX - 90f, targetPos.Y - 34f);
    }

    private void OnCombatEventRefresh(CombatState _) => RefreshButtons();

    private void RefreshButtons()
    {
        if (_disposed || !GodotObject.IsInstanceValid(_root) || !_root.IsInsideTree())
        {
            return;
        }

        var cm = CombatManager.Instance;
        var combatState = cm.DebugOnlyGetState();
        bool singleplayer = TurnRewindManager.IsSingleplayerCombat(combatState);
        _root.Visible = singleplayer;
        if (!singleplayer)
        {
            return;
        }

        var me = combatState != null ? LocalContext.GetMe(combatState) : null;
        bool isPlayerTurnActive = cm.IsInProgress
            && !cm.IsEnding
            && !cm.IsAboutToLose
            && !cm.EndingPlayerTurnPhaseOne
            && !cm.EndingPlayerTurnPhaseTwo
            && !cm.IsEnemyTurnStarted
            && combatState?.CurrentSide == CombatSide.Player
            && me?.PlayerCombatState?.Phase == PlayerTurnPhase.Play
            && !cm.IsPlayerReadyToEndTurn(me)
            && TurnRewindManager.SnapshotCount > 0
            && !ReflectionHelper.IsEndTurnButtonHidden(_combatUi.EndTurnButton);

        bool wasVisible = _buttonBar.Visible;
        _buttonBar.Visible = isPlayerTurnActive;
        if (!isPlayerTurnActive)
        {
            if (wasVisible)
            {
                UpdateButtonFocusModes();
                WireHandDownNeighbors(_combatUi.Hand);
            }
            return;
        }

        bool canRewind = TurnRewindManager.CanRewindInCombat();
        bool canPrev = TurnRewindManager.CanRewindPreviousTurn();

        bool prevWasVisible = _prevTurnBtn.Visible;

        _restartTurnBtn.Visible = true;
        _restartTurnBtn.Disabled = !canRewind;
        _restartIcon.Modulate = canRewind ? IconTintActive : IconTintDisabled;

        // Only show "Previous Turn" button from Turn 2 onwards (when a previous turn snapshot actually exists)
        var prev = TurnRewindManager.PreviousTurnSnapshot;
        _prevTurnBtn.Visible = prev != null;
        _prevTurnBtn.Disabled = !canPrev;
        _prevIcon.Modulate = canPrev ? IconTintActive : IconTintDisabled;

        var cur = TurnRewindManager.CurrentTurnSnapshot;

        if (cur != null)
        {
            _restartBadge.Visible = true;
            _restartBadgeLabel.Text = cur.PlayerTurnNumber.ToString();
            _restartTurnBtn.TooltipText = $"重开第 {cur.PlayerTurnNumber} 回合 (F4)";
        }
        else
        {
            _restartBadge.Visible = false;
            _restartTurnBtn.TooltipText = "重开本回合 (F4)";
        }

        if (prev != null)
        {
            _prevBadge.Visible = true;
            _prevBadgeLabel.Text = prev.PlayerTurnNumber.ToString();
            _prevTurnBtn.TooltipText = $"退回第 {prev.PlayerTurnNumber} 回合 (Backspace)";
        }
        else
        {
            _prevBadge.Visible = false;
            _prevTurnBtn.TooltipText = "上一回合 (Backspace)";
        }

        UpdateButtonFocusModes();
        if (!wasVisible || prevWasVisible != _prevTurnBtn.Visible)
        {
            UpdateControllerFocusNeighbors(NCombatRoom.Instance);
        }
    }

    private void ShowToast(string message)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_toastLabel) || !_toastLabel.IsInsideTree())
        {
            return;
        }

        _toastLabel.Text = message;
        _toastTween?.Kill();
        _toastTween = _root.CreateTween();
        _toastLabel.Modulate = new Color(1f, 1f, 1f, 1f);
        _toastTween.TweenInterval(1.2);
        _toastTween.TweenProperty(_toastLabel, "modulate:a", 0f, 0.45);
    }

    private void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (ActiveInstance == this)
        {
            ActiveInstance = null;
        }

        TurnRewindManager.StateChanged -= RefreshButtons;
        TurnRewindManager.ToastRequested -= ShowToast;
        CombatManager.Instance.TurnStarted -= OnCombatEventRefresh;
        CombatManager.Instance.TurnEnded -= OnCombatEventRefresh;
    }

    private static (Button Button, TextureRect Icon, PanelContainer Badge, Label BadgeLabel) CreateIconBadgeButton(
        Texture2D iconTexture,
        string tooltip,
        float diameter = 52f)
    {
        int radius = (int)(diameter * 0.5f);

        var btn = new Button
        {
            Text = string.Empty,
            TooltipText = tooltip,
            FocusMode = Control.FocusModeEnum.All,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            CustomMinimumSize = new Vector2(diameter, diameter),
            PivotOffset = new Vector2(diameter * 0.5f, diameter * 0.5f)
        };

        btn.AddThemeStyleboxOverride("normal", MakeCircleBox(BgNormal, GoldBorder, 2, radius));
        btn.AddThemeStyleboxOverride("hover", MakeCircleBox(BgHover, GoldBorderHover, 2, radius));
        btn.AddThemeStyleboxOverride("focus", MakeCircleBox(BgHover, GoldBorderFocus, 3, radius, shadowSize: 8, shadowColor: new Color(1f, 0.85f, 0.35f, 0.65f)));
        btn.AddThemeStyleboxOverride("pressed", MakeCircleBox(BgPressed, GoldBorder, 2, radius));
        btn.AddThemeStyleboxOverride("disabled", MakeCircleBox(BgDisabled, GoldBorderDisabled, 1, radius));

        // Centered crisp icon
        float iconPad = diameter * 0.21f;
        var icon = new TextureRect
        {
            Texture = iconTexture,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Modulate = IconTintActive,
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
            OffsetLeft = iconPad,
            OffsetTop = iconPad,
            OffsetRight = -iconPad,
            OffsetBottom = -iconPad
        };
        btn.AddChild(icon);

        // Compact turn-number badge in bottom-right corner
        var badge = new PanelContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(22f, 22f),
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -18f,
            OffsetTop = -18f,
            OffsetRight = 4f,
            OffsetBottom = 4f
        };
        badge.AddThemeStyleboxOverride("panel", MakeBadgeBox());

        var badgeLabel = new Label
        {
            Text = "1",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        badgeLabel.AddThemeFontSizeOverride("font_size", 13);
        badgeLabel.AddThemeColorOverride("font_color", new Color(1f, 0.95f, 0.80f, 1f));
        badgeLabel.AddThemeColorOverride("font_outline_color", Colors.Black);
        badgeLabel.AddThemeConstantOverride("outline_size", 2);
        badge.AddChild(badgeLabel);
        btn.AddChild(badge);

        // Hover & controller-focus micro-animation
        bool controllerPressed = false;
        void Highlight()
        {
            if (!btn.Disabled && GodotObject.IsInstanceValid(btn))
            {
                btn.Scale = new Vector2(1.10f, 1.10f);
            }
        }
        void Unhighlight()
        {
            if (GodotObject.IsInstanceValid(btn) && !btn.HasFocus())
            {
                btn.Scale = Vector2.One;
            }
        }

        btn.MouseEntered += Highlight;
        btn.MouseExited += Unhighlight;
        btn.FocusEntered += Highlight;
        btn.FocusExited += () =>
        {
            controllerPressed = false;
            if (GodotObject.IsInstanceValid(btn))
            {
                btn.Scale = Vector2.One;
            }
        };

        // STS2 binds controller A / confirm-selection to MegaInput.select ("ui_select"),
        // whereas Godot's built-in Button only activates on "ui_accept".
        btn.GuiInput += (InputEvent inputEvent) =>
        {
            if (!GodotObject.IsInstanceValid(btn) || btn.Disabled || !btn.IsVisibleInTree())
            {
                controllerPressed = false;
                return;
            }

            if (inputEvent.IsActionPressed(MegaInput.select) && !inputEvent.IsEcho())
            {
                if (btn.HasFocus())
                {
                    controllerPressed = true;
                    btn.Scale = new Vector2(0.95f, 0.95f);
                    btn.AcceptEvent();
                }
            }
            else if (inputEvent.IsActionReleased(MegaInput.select))
            {
                if (controllerPressed)
                {
                    controllerPressed = false;
                    btn.Scale = btn.HasFocus() ? new Vector2(1.10f, 1.10f) : Vector2.One;
                    btn.AcceptEvent();
                    btn.EmitSignal(BaseButton.SignalName.Pressed);
                }
            }
        };

        return (btn, icon, badge, badgeLabel);
    }

    private static StyleBoxFlat MakeCircleBox(
        Color bg,
        Color border,
        int borderWidth,
        int radius,
        int shadowSize = 4,
        Color? shadowColor = null)
    {
        return new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            ShadowColor = shadowColor ?? new Color(0f, 0f, 0f, 0.45f),
            ShadowSize = shadowSize,
            ShadowOffset = new Vector2(0f, 2f),
            AntiAliasing = true,
            AntiAliasingSize = 1.5f
        };
    }

    private static StyleBoxFlat MakeBadgeBox()
    {
        return new StyleBoxFlat
        {
            BgColor = new Color(0.18f, 0.14f, 0.08f, 0.96f),
            BorderColor = GoldBorder,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 11,
            CornerRadiusTopRight = 11,
            CornerRadiusBottomLeft = 11,
            CornerRadiusBottomRight = 11,
            ContentMarginLeft = 4,
            ContentMarginRight = 4,
            ContentMarginTop = 0,
            ContentMarginBottom = 0,
            AntiAliasing = true
        };
    }
}
