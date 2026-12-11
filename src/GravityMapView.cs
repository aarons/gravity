using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Runs;
using Vec = System.Numerics.Vector2;

namespace Gravity;

internal sealed class GravityMapView
{
    private static readonly ConditionalWeakTable<NMapScreen, GravityMapView> Views = new();
    private static readonly ConfigFile ViewedMaps = new();
    private static bool _loaded;
    private readonly NMapScreen _screen;
    private readonly RunState _run;
    private readonly NMapPoint[] _nodes;
    private readonly Control _container;
    private readonly GravityProgressDisplay _progressDisplay;
    private readonly GravityEncounterSelector _encounterSelector;
    private readonly Vec[][] _frames;
    private readonly Vector2[] _centerOffsets;
    private readonly string _key;
    private readonly float _floor;
    private readonly float _top;
    private readonly FallingPlayback _playback = new();
    private bool Falling => _playback.Playing;
    public float MinScroll => _screen.Size.Y - 100f - _floor;
    public float MaxScroll => Math.Max(MinScroll, 160f - _top);

    public static GravityMapView? Get(NMapScreen screen) => Views.TryGetValue(screen, out var view) ? view : null;

    public static void Attach(NMapScreen screen, RunState run, ulong seed,
        Dictionary<MapCoord, NMapPoint> points)
    {
        if (Get(screen) is { } old)
        {
            old.UnsubscribeAppearance();
            screen.TreeExiting -= old.UnsubscribeAppearance;
            old._progressDisplay.Free();
            old._encounterSelector.Detach();
        }
        Views.Remove(screen);
        if (GravityRules.Applies(run))
        {
            GravityRules.RegisterBosses(run.Map, points.Values.Select(node => node.Point));
            var view = new GravityMapView(screen, run, seed, points);
            Views.Add(screen, view);
            if (screen.IsOpen) view.Open();
        }
    }

    private GravityMapView(NMapScreen screen, RunState run, ulong seed,
        Dictionary<MapCoord, NMapPoint> points)
    {
        _screen = screen;
        _run = run;
        _container = screen.GetNode<Control>("TheMap");
        _nodes = points.Values.OrderBy(node => node.Point.coord.row).ThenBy(node => node.Point.coord.col).ToArray();
        _centerOffsets = new Vector2[_nodes.Length];
        var bodies = new FallingLayout.Body[_nodes.Length];
        for (var i = 0; i < _nodes.Length; i++)
        {
            var node = _nodes[i];
            if (node.Point.PointType == MapPointType.Boss)
            {
                node.PivotOffset = node.Size * 0.5f;
                node.Scale = Vector2.One * 0.65f;
            }
            _centerOffsets[i] = node.Size * 0.5f;
            var center = node.Position + _centerOffsets[i];
            var radius = Math.Max(node.Size.X, node.Size.Y) * node.Scale.X * 0.5f
                + (node.Point.PointType == MapPointType.Boss ? 32f : 12f);
            bodies[i] = new FallingLayout.Body(new Vec(center.X, center.Y), radius,
                node.Point.coord == run.Map.StartingMapPoint.coord, node.Point.PointType == MapPointType.Boss);
        }
        var anchor = bodies.Single(body => body.Anchored);
        // Keep the bottom row above the parchment's torn lower edge in every act.
        _floor = anchor.Position.Y + anchor.Radius - 24f;
        _frames = FallingLayout.Simulate(bodies, anchor.Position.X - 570f, anchor.Position.X + 510f, _floor);
        _top = _frames[^1].Select((position, i) => position.Y - bodies[i].Radius).Min();
        var startTime = AccessTools.Field(typeof(RunManager), "_startTime").GetValue(RunManager.Instance);
        var identity = $"v2:{startTime}:{seed}:{run.CurrentActIndex}:" + string.Join(";", _nodes.Select(node =>
            $"{node.Point.coord.col},{node.Point.coord.row}"));
        _key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        if (!_loaded)
        {
            GravityStorage.LoadConfig(ViewedMaps, "gravity_viewed_maps.cfg");
            _loaded = true;
        }
        _progressDisplay = new GravityProgressDisplay(_nodes.Select((node, i) =>
            (Node: node, Radius: bodies[i].Radius - 12f)).Where(item => item.Node.Point.PointType == MapPointType.Boss));
        _encounterSelector = new GravityEncounterSelector(screen, run, _nodes, this);
        GravitySettings.AppearanceChanged += UpdateStatus;
        screen.TreeExiting += UnsubscribeAppearance;
        ApplyFrame(_playback.Frame);
        RefreshMarker();
        SetScroll(MinScroll);
        UpdateStatus();
        _progressDisplay.UpdatePositions();
        UpdateNavigation();
    }

    private void UnsubscribeAppearance() => GravitySettings.AppearanceChanged -= UpdateStatus;

    public void Open()
    {
        var canReveal = GravityMapReveal.CanReveal(_run);
        if (!canReveal) Finish();
        _playback.Open(canReveal && !ViewedMaps.HasSectionKey("viewed", _key));
        ApplyFrame(_playback.Frame);
        _screen.GetNode<NMapMarker>("TheMap/MapMarker").ResetMapPoint();
        if (!Falling) RefreshMarker();
        var progress = GravityRules.Progress(_run);
        var availableBoss = _nodes.FirstOrDefault(node => node.Point.PointType == MapPointType.Boss
            && progress.Available.Contains(node.Point.coord));
        SetScroll(!Falling && availableBoss != null
            ? _screen.Size.Y / 2f - (availableBoss.Position.Y + availableBoss.Size.Y / 2f)
            : MinScroll);
        UpdateStatus();
        _progressDisplay.UpdatePositions();
        UpdateNavigation();
        // Keep the game's first-map tutorial: its completion gates the starting node's click handler.
        _screen.CallDeferred("InitMapPrompt");
    }

    public void Process(double delta)
    {
        if (!_playback.Completed)
        {
            var wasFalling = Falling;
            if (!GravityMapReveal.CanReveal(_run)) _playback.Finish();
            else _playback.Process(delta, Falling || CanBeginReveal());
            if (_playback.Completed) CompletePlayback();
            else
            {
                ApplyFrame(_playback.Frame);
                if (Falling && !wasFalling)
                {
                    _screen.GetNode<NMapMarker>("TheMap/MapMarker").ResetMapPoint();
                    UpdateStatus();
                }
            }
        }
        if (!_screen.IsOpen) return;
        _progressDisplay.UpdatePositions();
    }

    // These checks only choose when to begin; waiting leaves the settled map usable.
    private bool CanBeginReveal() => _screen.IsOpen && _screen.IsVisibleInTree()
        && ActiveScreenContext.Instance.IsCurrent(_screen)
        && !(NOverlayStack.Instance?.Peek() is Control overlay && overlay.IsVisibleInTree());

    public void Finish()
    {
        if (_playback.Completed) return;
        _playback.Finish();
        CompletePlayback();
    }

    private void CompletePlayback()
    {
        ApplyFrame(_playback.Frame);
        RefreshMarker();
        UpdateNavigation();
        UpdateStatus();
        _progressDisplay.UpdatePositions();
        ViewedMaps.SetValue("viewed", _key, true);
        // This is presentation state only; encounter progress is in the normal run save.
        var error = GravityStorage.SaveConfig(ViewedMaps, "gravity_viewed_maps.cfg");
        if (error != Error.Ok) GD.PushWarning($"[Gravity] Could not save viewed map state: {error}");
    }

    private void RefreshMarker()
    {
        var current = _nodes.FirstOrDefault(node => node.Point.coord == _run.CurrentMapCoord);
        if (current != null) GravityMapMarker.SetMapPoint(_screen.GetNode<NMapMarker>("TheMap/MapMarker"), current);
    }

    private void ApplyFrame(int frame)
    {
        for (var i = 0; i < _nodes.Length; i++)
        {
            if (_nodes[i].Point.coord == _run.Map.StartingMapPoint.coord) continue;
            var point = _frames[frame][i];
            _nodes[i].Position = new Vector2(point.X, point.Y) - _centerOffsets[i];
        }
    }

    public void SetScroll(float y)
    {
        var position = new Vector2(0f, Math.Clamp(y, MinScroll, MaxScroll));
        _container.Position = position;
        AccessTools.Field(typeof(NMapScreen), "_targetDragPos").SetValue(_screen, position);
    }

    public void ScrollToFocusedPoint()
    {
        if (_screen.GetViewport().GuiGetFocusOwner() is not NMapPoint point) return;
        var center = point.Position.Y + point.Size.Y / 2;
        SetScroll(_screen.Size.Y / 2f - center);
    }

    public void UpdateStatus()
    {
        var progress = GravityRules.Progress(_run);
        _progressDisplay.Update(progress.EncountersVisited, progress.RequiredEncounters, Falling);
        _encounterSelector.Refresh(progress);
    }

    public void UpdateNavigation()
    {
        var candidates = _nodes.Where(node => node.State == MapPointState.Travelable).ToArray();
        foreach (var node in _nodes)
        {
            var center = node.Position + node.Size / 2;
            NodePath Neighbor(Vector2 direction)
            {
                var nearest = candidates.Where(other => other != node)
                    .Select(other => (Node: other, Delta: other.Position + other.Size / 2 - center))
                    .Where(other => other.Delta.Dot(direction) > 1f)
                    .OrderBy(other => other.Delta.LengthSquared()
                        + MathF.Pow(other.Delta.Cross(direction), 2) * 3f)
                    .FirstOrDefault();
                return (nearest.Node ?? node).GetPath();
            }
            node.FocusNeighborLeft = Neighbor(Vector2.Left);
            node.FocusNeighborRight = Neighbor(Vector2.Right);
            node.FocusNeighborTop = Neighbor(Vector2.Up);
            node.FocusNeighborBottom = Neighbor(Vector2.Down);
        }
    }
}
