// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Samples.BeaconKeep;

public sealed partial class TwinArenas2D
{
    internal BeaconWorld2D? World { get; set; }
    private Camera _camera = null!;
    private Interactor2D? _interactions;
    private CharacterController2D? _controller;
    private Interaction2D? _destination;
    private FontAsset? _font;
    private bool _chinese;
    private enum PointerMode { None, Field, Button, Guard }
    private PointerMode _pointer;
    private float _held, _tipTime;
    private string _tip = "";
    private string? _lastGoal;
    private bool _passReady, _crossing;
    private bool _followDoor, _crossAfterChest;

    partial void PrepareArena(Camera camera)
    {
        _camera = camera;
        if (!Graphics.IsHeadless) FontAsset.PrepareSystemCjkFallback();
        SideScroll = !TopDown && ExternalFlow;
        if (SideScroll) BuildPass();
    }

    // Room objects are authored in objective order. The interactor still checks
    // distance, requirements and inventory before accepting a command.
    private Interaction2D? Objective()
    {
        if (_interactions?.Flow is not { State: LevelState2D.Exploring, Current: { } room }) return null;
        foreach (var marker in room.Objects)
            if (!marker.Used && marker.EnabledInHierarchy) return marker;
        return null;
    }

    partial void GuidePlayer()
    {
        if (!Exploring || Arena.State == EncounterState2D.Fighting)
        {
            _destination = null;
            return;
        }
        var target = Objective();
        if (_destination != target) _destination = null;
        if (target is null) return;
        bool guiding = AutoPlay && SideScroll || _destination != null;
        // A physical encounter is enough. In particular, light the fire only on
        // landing, never while passing through the underside of the platform.
        if (SideScroll && target.Id == "Light beacon")
        {
            float height = _player.Transform.Position.Y - target.Transform.Position.Y;
            target.Radius = _controller is { IsGrounded: true } && MathF.Abs(height) < .16f ? 2.2f : 0;
        }
        else if (SideScroll && target.Kind == InteractionKind2D.Portal)
        {
            // The bridge and gate are one-way crossings. A long jump may land
            // past the marker. Wait for touchdown before LevelFlow resets velocity.
            var offset = _player.Transform.Position.XY - target.Transform.Position.XY;
            target.Radius = _jump || _controller is not { IsGrounded: true } ? 0 :
                offset.X > 0 ? Float2.Length(offset) + .15f : target.Id == "Cross" ? .32f : .5f;
        }
        if ((SideScroll || guiding) && target.CanUse())
        {
            if (SideScroll && target.Kind == InteractionKind2D.Portal)
            {
                // These rooms share one continuous map. Keep a landing beyond
                // the entry point, but retain the authored spawn on a fresh load.
                foreach (var room in _interactions!.Flow!.Rooms)
                    if (room.Id == target.Destination && room.Local is { } next)
                        next.Spawn = _player.Transform.Position.X > next.Transform.Position.X ? _player.GameObject : null;
            }
            _interactions!.Command(true, false);
            if (guiding) _move = default;
            _destination = null;
            if (target.Id == "Sun chest" && _crossAfterChest)
                _destination = _interactions.Flow!.Current!.Find("Cross");
            if (target.Id == "Unlock" && _followDoor)
                _destination = _interactions.Flow!.Current!.Find("Enter keep");
            return;
        }
        if (!guiding) return;
        _move = default;
        var delta = target.Transform.Position.XY - _player.Transform.Position.XY;
        if (!SideScroll)
        {
            _aim = _move = delta;
            return;
        }
        if (MathF.Abs(delta.X) > .1f) _aim = _move = new(MathF.Sign(delta.X), 0);
        if (_controller is { IsGrounded: true } && delta.Y > .5f && MathF.Abs(delta.X) < 2.2f)
            _jump = true;
    }

    // Draw and hit-test from the same coordinates, in Game View pixels.
    private readonly struct Toolbar(float width, float height, bool topDown, bool fromMap)
    {
        public readonly float Scale = MathF.Min(width / 530, height / 410);
        private Rect Box(float left, float top, float w, float h) =>
            Rect.FromCenterAndSize(new(width * .5f + (left + w * .5f - (fromMap ? 252 : 207)) * Scale,
                (top + h * .5f) * Scale), new(w * Scale, h * Scale));
        public Rect Panel => Box(0, 10, fromMap ? 504 : 414, 42);
        public Rect Goal => Box(6, 16, topDown ? 216 : 142, 30);
        public Rect Jump => Box(154, 16, 68, 30);
        public Rect Dodge => Box(228, 16, 68, 30);
        public Rect Guard => Box(302, 16, 106, 30);
        public Rect Back => Box(414, 16, 84, 30);
    }

    private void UpdateHints()
    {
        _tipTime -= Time.DeltaTime;
        if (_interactions?.Flow is not { Current: not null } flow) return;
        if (SideScroll)
        {
            if (!_passReady)
            {
                foreach (var room in flow.Rooms)
                    foreach (var obj in room.Local!.Objects)
                        if (obj.AvailableVisual?.GetComponent<EffectRibbon2D>() is { } diamond)
                            diamond.Enabled = false;
                _passReady = true;
            }
            UpdatePass(flow);
        }
        string? current = flow.State switch
        {
            LevelState2D.Fighting => Arena.Wave > 0 ? "boss" : "battle",
            LevelState2D.Completed => "won",
            _ => Objective()?.Id
        };
        bool bridge = SideScroll && current == "Cross" && _player.Transform.Position.X is >= BridgeLeft and <= BridgeRight;
        if (_lastGoal == current && _crossing == bridge) return;
        _crossing = bridge;
        _lastGoal = current;
        _tip = current ?? "";
        _tipTime = 4.5f;
    }

    private string Tip() => _tip switch
    {
        "battle" => _chinese ? "左键挥刀   右键射击   按住左键移动   黄线亮起时闪避" : "Click to slash · Hold to move · Right click to fire",
        "boss" => _chinese ? "首领会连射，跳上石台躲避，腾空时可向下攻击" : "Jump over the volley and aim down in midair",
        "won" => _chinese ? "要塞已攻克    获得 60 金币    升至 2 级" : "Keep cleared · 60 gold · Rank 2",
        _ when TopDown => _chinese ? "点场景中的菱形交互，也可按 E" : "Click a diamond or press E to interact",
        "Sun chest" => _chinese ? "按住左键向前跑，靠近自动开箱，也可以直接点宝箱" : "Hold to run up to the chest, or click the chest",
        "Cross" when _crossing => _chinese ? "正在过桥    到达对岸后，跳上烽火台" : "Crossing the ravine · Climb the altar on the far side",
        "Cross" => _chinese ? "拿到太阳钥匙和 10 金币    向右跑过木桥" : "Sun key + 10 gold · Run right across the bridge",
        "Light beacon" => _chinese ? "鼠标中键跳上石台点火，或直接点烽火台" : "Middle click to jump onto the altar, or click it",
        "Unlock" => _chinese ? "烽火已点亮，进度已记录    靠近城门使用钥匙" : "Beacon lit · Approach the gate with the key",
        "Enter keep" => _chinese ? "城门已开    向右进入要塞" : "Gate open · Move right to enter",
        _ => ""
    };

    private static Float2 SignPosition(Interaction2D obj) => obj.Id switch
    {
        "Light beacon" => new(AltarX, 1),
        "Unlock" or "Enter keep" => new(-7.25f, .53f),
        _ => obj.Transform.Position.XY + new Float2(0, 1.37f)
    };

    private Rect? ActionSign(Interaction2D obj, float width, float height, float scale)
    {
        var at = BeaconArt.Project(_camera, SignPosition(obj), width, height);
        if (at.X < 55 * scale || at.X > width - 55 * scale || at.Y < 68 * scale || at.Y > height - 24 * scale) return null;
        return Rect.FromCenterAndSize(at, new(110 * scale, 23 * scale));
    }

    private bool HitObject(Interaction2D obj, Float2 point)
    {
        if (!SideScroll) return obj.AvailableVisual is { } icon &&
            Float2.Distance(point, icon.Transform.Position.XY + new Float2(0, 1.35f)) < .65f;
        var d = point - obj.Transform.Position.XY;
        if (obj.Id == "Light beacon" && point.X is >= -14 and <= -10 && point.Y is >= -2 and <= .5f) return true;
        if (obj.Id is "Sun chest" or "Cross" && point.X is >= BridgeLeft and <= BridgeRight && MathF.Abs(point.Y + 3) < 1) return true;
        if (obj.Id is "Unlock" or "Enter keep" && MathF.Abs(point.X + 7.25f) < 1.8f && point.Y is > -3.2f and < .15f) return true;
        return MathF.Abs(d.X) < .88f && d.Y >= -.55f && point.Y <= SignPosition(obj).Y + .24f;
    }

    partial void ReadPointer()
    {
        if (Arena is null || _player == null) return;
        _interactions ??= _player.GetComponent<Interactor2D>();
        _controller ??= _player.GetComponent<CharacterController2D>();
        UpdateHints();
        bool left = Input.GetMouseButtonDown(0), right = Input.GetMouseButtonDown(1);
        bool jump = SideScroll && Input.GetMouseButtonDown(2);
        bool held = Input.GetMouseButton(0);
        if (!held && !left) _pointer = PointerMode.None;
        if (_move != default || _jump || _attack || _shot || _dodge || _block)
        {
            _destination = null;
            _followDoor = _crossAfterChest = false;
        }
        if (!left && !right && !held && !jump) return;
        var point = Input.MousePosition;
        var cursor = new Float2(point.X, point.Y);
        float width = _camera.Target?.Width ?? (_camera.PixelWidth > 0 ? (int)_camera.PixelWidth : Screen.Width);
        float height = _camera.Target?.Height ?? (_camera.PixelHeight > 0 ? (int)_camera.PixelHeight : Screen.Height);
        if (point.X < 0 || point.X >= width || point.Y < 0 || point.Y >= height)
        {
            _pointer = PointerMode.None;
            return;
        }
        var bar = new Toolbar(width, height, TopDown, World != null);
        if (left || right || jump)
        {
            TakeControl();
            _followDoor = _crossAfterChest = false;
            _destination = null;
        }
        _jump |= jump;
        if (left)
        {
            _held = 0;
            _pointer = PointerMode.Button;
            if (World != null && (bar.Back.Contains(cursor) || bar.Goal.Contains(cursor) &&
                _interactions?.Flow?.State == LevelState2D.Completed))
            {
                World.RequestReturn();
                return;
            }
            if (bar.Goal.Contains(cursor) && _interactions?.Flow is
                { State: LevelState2D.Completed, AutoSave: false, Continue: false } preview)
            {
                preview.Close();
                Arena.ResetEncounter();
                Arena.Player!.Revive();
                ResetPass();
                preview.Open();
                return;
            }
            if (bar.Panel.Contains(cursor))
            {
                if (TopDown && bar.Goal.Contains(cursor)) _destination = Objective();
                else if (SideScroll && bar.Jump.Contains(cursor)) _jump = true;
                else if (bar.Dodge.Contains(cursor)) _dodge = true;
                else if (bar.Guard.Contains(cursor)) _pointer = PointerMode.Guard;
            }
            else _pointer = PointerMode.Field;
        }
        if (_pointer == PointerMode.Guard) _block = true;
        if (_pointer != PointerMode.Field && !right) return;

        var ray = _camera.ScreenPointToRay(cursor, new(width, height));
        var world = (ray.Origin - ray.Direction * (ray.Origin.Z / ray.Direction.Z)).XY;
        if (left && Objective() is { } goal && (HitObject(goal, world) ||
            SideScroll && ActionSign(goal, width, height, bar.Scale) is { } sign && sign.Contains(cursor)))
        {
            _pointer = PointerMode.Button;
            _followDoor = goal.Id == "Unlock";
            _crossAfterChest = SideScroll && goal.Id == "Sun chest" && world.X is >= BridgeLeft and <= BridgeRight;
            _destination = goal;
            return;
        }
        var direction = world - _player.Transform.Position.XY;
        // Platform movement stays horizontal. An airborne weapon can point down
        // at the cursor independently, including during a jump through a ledge.
        if (SideScroll && (left || right))
            _airTarget = _controller is { IsGrounded: false } || _jump ? world : null;
        if (SideScroll) direction.Y = 0;
        if (Float2.LengthSquared(direction) > .01f) _aim = direction;
        _shot |= right;
        _attack |= left && !right;
        if (_pointer == PointerMode.Field && (_held += Time.DeltaTime) >= .15f)
        {
            float distance = Float2.Length(direction);
            _move = distance > .12f ? direction / distance : default;
        }
    }

    private string GoalText() => _interactions?.Flow?.State switch
    {
        LevelState2D.Fighting when Arena.Wave > 0 => _chinese ? "击败紫甲首领" : "Defeat the knight",
        LevelState2D.Fighting => _chinese ? "击败战士和弓手" : "Defeat the guards",
        LevelState2D.Completed when World != null => _chinese ? "返回地图" : "Back to map",
        LevelState2D.Completed when !_interactions.Flow.AutoSave => _chinese ? "再玩一次" : "Play again",
        LevelState2D.Completed => _chinese ? "要塞已攻克" : "Keep cleared",
        LevelState2D.Defeated => _chinese ? "正在复活" : "Respawning",
        _ => Objective()?.Id switch
        {
            "Sun chest" => _chinese ? "太阳宝箱" : "Open chest",
            "Cross" => _chinese ? "穿过木桥" : "Cross bridge",
            "Light beacon" => _chinese ? "点亮烽火台" : "Light the beacon",
            "Unlock" => _chinese ? "打开城门" : "Unlock gate",
            "Enter keep" => _chinese ? "进入要塞" : "Enter keep",
            _ => _chinese ? "烽火要塞" : "Beacon Keep"
        }
    };

    public override void OnGui(Paper paper)
    {
        if (Arena is null || paper.Width < 1 || paper.Height < 1) return;
        if (_font is null)
        {
            _font = FontAsset.TryLoadSystemCjkFallback();
            _chinese = _font is not null;
            _font ??= FontAsset.LoadDefault();
        }
        var bar = new Toolbar(paper.Width, paper.Height, TopDown, World != null);
        var p = Input.MousePosition;
        var cursor = new Float2(p.X, p.Y);
        var bg = bar.Panel;
        paper.Box("keep-panel").PositionType(PositionType.SelfDirected).Position(bg.Min.X, bg.Min.Y)
            .Size(bg.Size.X, bg.Size.Y).IsNotInteractable().Rounded(10 * bar.Scale).BackgroundColor(new(.025f, .05f, .1f, .95f));
        bool actionable = TopDown && Objective() != null ||
            _interactions?.Flow is { State: LevelState2D.Completed, AutoSave: false };
        string status = SideScroll && Exploring && !actionable ? Objective()?.Id switch
        {
            "Sun chest" => _chinese ? "峡谷入口" : "Ravine",
            "Cross" => _chinese ? "已获得太阳钥匙" : "Sun key found",
            "Light beacon" => _chinese ? "烽火台" : "Outpost",
            "Unlock" => _chinese ? "烽火已点亮" : "Beacon lit",
            "Enter keep" => _chinese ? "城门已开启" : "Gate open",
            _ => GoalText()
        } : GoalText();
        Label("keep-goal", bar.Goal, status, actionable, actionable);
        if (SideScroll) Label("keep-jump", bar.Jump, _chinese ? "跳跃" : "Jump");
        Label("keep-dodge", bar.Dodge, _chinese ? "闪避" : "Dodge");
        Label("keep-guard", bar.Guard, _chinese ? "按住格挡" : "Hold guard");
        if (World != null) Label("keep-back", bar.Back, _chinese ? "返回地图" : "Map");
        if (SideScroll && Objective() is { } obj &&
            ActionSign(obj, paper.Width, paper.Height, bar.Scale) is { } tag)
        {
            var box = paper.Box("keep-action").PositionType(PositionType.SelfDirected)
                .Position(tag.Min.X, tag.Min.Y).Size(tag.Size.X, tag.Size.Y).Rounded(6 * bar.Scale)
                .IsNotInteractable().BackgroundColor(tag.Contains(cursor) ? new(.05f, .36f, .48f, .98f) : new(.055f, .1f, .16f, .91f));
            box.Text(GoalText(), _font.FontFile).FontSize(13 * bar.Scale).TextColor(new(1, .84f, .44f, 1))
                .Alignment(XEngine.PaperUI.TextAlignment.MiddleCenter);
        }
        BeaconArt.Hint(paper, _font, AutoPlay ? _chinese ? "自动演示中    点击场景即可接管" : "Demo · Click to take control" : Tip(), _tipTime);

        void Label(string id, Rect rect, string text, bool gold = false, bool button = true)
        {
            bool hover = button && rect.Contains(cursor);
            var box = paper.Box(id).PositionType(PositionType.SelfDirected).Position(rect.Min.X, rect.Min.Y)
                .Size(rect.Size.X, rect.Size.Y).IsNotInteractable().Rounded(6 * bar.Scale);
            if (gold) box.BackgroundColor(hover ? new(1f, .86f, .5f, 1) : new(.96f, .69f, .3f, 1));
            else if (button) box.BackgroundColor(hover ? new(.12f, .48f, .62f, 1) : new(.09f, .22f, .34f, 1));
            box.Text(text, _font.FontFile).FontSize((button || gold ? 16 : 14) * bar.Scale)
                .TextColor(gold ? new(.05f, .07f, .11f, 1) : button ? Color.White : new(1, .84f, .44f, 1)).Alignment(XEngine.PaperUI.TextAlignment.MiddleCenter);
        }
    }
}
