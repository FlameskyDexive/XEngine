// Generated from com.xengine.2d.levels/Samples~/BeaconKeep/BeaconKeep2D.cs by Tests~/sync-beacon.py --sync
// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Vector;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Samples.BeaconKeep;

/// <summary>Open one of the included scenes to play.</summary>
[RequireComponent(typeof(Camera)), AddComponentMenu("Samples/Beacon Keep/Beacon Keep 2D")]
public sealed class BeaconKeep2D : MonoBehaviour
{
    public bool AutoPlay, TopDown;
    /// <summary>Play a fresh run without loading or writing a save slot.</summary>
    public bool Preview;
    public int Slot;
    public string? SaveDirectory { get; set; }
    public LevelFlow2D? Flow { get; private set; }
    private TwinArenas2D _game = null!;
    private ProgressionRules? _rules;
    private Interactor2D? _input;
    private int _ticks;

    public override void Start()
    {
        _game = GameObject.AddComponent<TwinArenas2D>();
        _game.ExternalFlow = true;
        _game.TopDown = TopDown;
        _game.AutoPlay = AutoPlay;
    }

    private void Build()
    {
        var player = _game.Arena.Player!;
        var spawn = player.Transform.Position;
        var flow = GameObject.AddComponent<LevelFlow2D>();
        Flow = flow;
        flow.AutoStart = false;
        flow.Player = player;
        flow.LevelId = "beacon-keep";
        flow.Slot = Slot;
        flow.Continue = flow.AutoSave = !Preview;
        flow.Store = new ProgressStore(SaveDirectory ?? Path.Combine(Application.PersistentDataPath, "Samples", "BeaconKeep"));
        _rules = new ProgressionRules { Items = [new() { Id = "sun", Label = "Sun key", Stack = 1 }], NextRank = [100, 200] };
        flow.Rules = _rules;
        _input = player.GameObject.AddComponent<Interactor2D>();
        _input.Flow = flow;
        LevelRoom2D Room(string id)
        {
            var root = new GameObject(id);
            root.Transform.Position = spawn;
            var room = root.AddComponent<LevelRoom2D>();
            room.Id = id;
            GameObject.Scene!.Add(root);
            return room;
        }
        Interaction2D Mark(LevelRoom2D room, InteractionKind2D kind, string name, Color color)
        {
            var obj = new GameObject(name);
            obj.SetParent(room.GameObject, false);
            obj.Transform.LocalPosition = default;
            var marker = obj.AddComponent<Interaction2D>();
            marker.Id = marker.Prompt = name;
            marker.Kind = kind;
            marker.Radius = 2;
            var icon = new GameObject("Indicator");
            icon.SetParent(obj, false);
            icon.Transform.LocalPosition = new(0, marker.Kind switch { InteractionKind2D.Portal => 1.5f, InteractionKind2D.Door => .75f, _ => 0 }, 0);
            var line = icon.AddComponent<EffectRibbon2D>();
            line.Mode = RibbonMode2D.Path;
            line.Points = [new(-.34f, 1.35f), new(0, .95f), new(.34f, 1.35f), new(0, 1.75f), new(-.34f, 1.35f)];
            line.StartColor = line.EndColor = color;
            line.Width = new(.075f);
            marker.AvailableVisual = icon;
            room.Objects = [.. room.Objects, marker];
            return marker;
        }
        var hall = Room("hall");
        var bridge = Room("beacon");
        var keep = Room("keep");
        var chest = Mark(hall, InteractionKind2D.Chest, "Sun chest", Color.Yellow);
        chest.Priority = 2;
        chest.Reward = new() { Item = "sun", Gold = 10 };
        hall.Objectives = [new() { Id = "key", Kind = ObjectiveKind2D.Collect, Target = "sun" }];
        var exit = Mark(hall, InteractionKind2D.Portal, "Cross", Color.White);
        exit.RequireClear = true;
        exit.Destination = bridge.Id;
        var flag = Mark(bridge, InteractionKind2D.Checkpoint, "Light beacon", new(0, 1, 1, 1));
        flag.Once = true;
        flag.Priority = 2;
        bridge.Objectives = [new() { Id = "light", Kind = ObjectiveKind2D.Interact, Target = flag.Id }];
        var gate = Mark(bridge, InteractionKind2D.Door, "Unlock", Color.Yellow);
        gate.RequireClear = true;
        gate.Priority = 1;
        gate.Key = "sun";
        gate.ConsumeKey = true;
        gate.SetFlag = "unlocked";
        var enter = Mark(bridge, InteractionKind2D.Portal, "Enter keep", Color.Red);
        enter.RequiresFlag = "unlocked";
        enter.Destination = keep.Id;
        if (_game.SideScroll)
        {
            flow.Camera = GameObject.AddComponent<CameraFollow2D>();
            flow.Camera.UsePlatformerPreset();
            flow.Camera.UseLimits = true;
            flow.Camera.LimitMin = new(-30, -4.35f);
            flow.Camera.LimitMax = new(10, 3.65f);
            flow.Camera.Offset = new(1.3f, 1.85f);
            bridge.Transform.Position = new(-18, -2.6f, 0);
            keep.Transform.Position = new(-4f, -2.6f, 0);
            Place(chest, -26, -2.6f);
            chest.Radius = .78f;
            // Cross the entire span before changing rooms. Match the entry to the far bank.
            Place(exit, -17.7f, -2.6f);
            exit.Radius = .32f;
            Place(flag, -12, -1.1f);
            flag.Radius = .82f;
            Place(gate, -8, -2.6f);
            Place(enter, -4.4f, -2.6f);
            enter.Radius = .5f;

            static void Place(Interaction2D marker, float x, float y)
            {
                marker.Transform.Position = new(x, y, 0);
                marker.Radius = 1.05f;
                marker.AvailableVisual!.Transform.LocalPosition = default;
            }
        }
        keep.Encounter = _game.Arena;
        keep.Final = true;
        keep.Objectives = [new() { Id = "boss", Kind = ObjectiveKind2D.Clear, Reward = new() { Experience = 100 } }];
        keep.Reward.Gold = 50;
        flow.Rooms = [new() { Id = hall.Id, Local = hall }, new() { Id = bridge.Id, Local = bridge }, new() { Id = keep.Id, Local = keep }];
        flow.Open();
    }

    public override void Update()
    {
        if (_game?.Arena is null) return;
        if (Flow is null) Build();
        if (Flow!.State == LevelState2D.Invalid) throw new InvalidOperationException(Flow.LastError);
        _game.Exploring = Flow.State == LevelState2D.Exploring;
        if (_game.Exploring && (Input.GetKeyDown(KeyCode.E) || _game.AutoPlay && !_game.SideScroll && ++_ticks % 12 == 0))
            _input!.Command(true, false);
    }

    public override void OnDispose()
    {
        _rules?.Dispose();
        base.OnDispose();
    }
}
