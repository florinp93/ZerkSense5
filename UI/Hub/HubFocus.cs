using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZerkSense5.UI.Hub;

enum Nav { Up, Down, Left, Right, Accept, Back, Secondary, Tertiary, Menu, View, TabLeft, TabRight, PageUp, PageDown, QuickMenu }

interface IHubAdjustable
{
    bool Adjust(int direction);
}

interface IHubActivatable
{
    void Activate();
}

static class HubFocus
{
    public static readonly DependencyProperty IsTargetProperty = DependencyProperty.RegisterAttached(
        "IsTarget", typeof(bool), typeof(HubFocus), new PropertyMetadata(false, OnIsTarget));
    public static bool GetIsTarget(DependencyObject d) => (bool)d.GetValue(IsTargetProperty);
    public static void SetIsTarget(DependencyObject d, bool v) => d.SetValue(IsTargetProperty, v);

    public static readonly DependencyProperty IsCurrentProperty = DependencyProperty.RegisterAttached(
        "IsCurrent", typeof(bool), typeof(HubFocus), new PropertyMetadata(false));
    public static bool GetIsCurrent(DependencyObject d) => (bool)d.GetValue(IsCurrentProperty);
    public static void SetIsCurrent(DependencyObject d, bool v) => d.SetValue(IsCurrentProperty, v);

    public static readonly DependencyProperty ScalesProperty = DependencyProperty.RegisterAttached(
        "Scales", typeof(bool), typeof(HubFocus), new PropertyMetadata(false));
    public static bool GetScales(DependencyObject d) => (bool)d.GetValue(ScalesProperty);
    public static void SetScales(DependencyObject d, bool v) => d.SetValue(ScalesProperty, v);

    public static readonly DependencyProperty GroupProperty = DependencyProperty.RegisterAttached(
        "Group", typeof(string), typeof(HubFocus), new PropertyMetadata(null));
    public static string? GetGroup(DependencyObject d) => (string?)d.GetValue(GroupProperty);
    public static void SetGroup(DependencyObject d, string? v) => d.SetValue(GroupProperty, v);

    public static readonly DependencyProperty ScopeProperty = DependencyProperty.RegisterAttached(
        "Scope", typeof(bool), typeof(HubFocus), new PropertyMetadata(false));
    public static bool GetScope(DependencyObject d) => (bool)d.GetValue(ScopeProperty);
    public static void SetScope(DependencyObject d, bool v) => d.SetValue(ScopeProperty, v);

    public static readonly DependencyProperty SnapProperty = DependencyProperty.RegisterAttached(
        "Snap", typeof(bool), typeof(HubFocus), new PropertyMetadata(false));
    public static bool GetSnap(DependencyObject d) => (bool)d.GetValue(SnapProperty);
    public static void SetSnap(DependencyObject d, bool v) => d.SetValue(SnapProperty, v);

    public static readonly DependencyProperty RailProperty = DependencyProperty.RegisterAttached(
        "Rail", typeof(bool), typeof(HubFocus), new PropertyMetadata(false));
    public static bool GetRail(DependencyObject d) => (bool)d.GetValue(RailProperty);
    public static void SetRail(DependencyObject d, bool v) => d.SetValue(RailProperty, v);

    static void OnIsTarget(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || e.NewValue is not true) return;
        fe.MouseMove += (_, _) => Engine?.MouseOver(fe);
    }

    public static FocusEngine? Engine { get; set; }
}

sealed class FocusEngine
{
    const double Scale = 1.05;
    public const double RailInset = 64;

    readonly FrameworkElement _root;
    readonly Dictionary<string, (WeakReference<FrameworkElement> Element, WeakReference<object>? Data)> _groupMemory = new();
    Point _lastMouse;
    bool _mouseArmed;
    double _travel;
    bool _hasMouse, _realMove;
    long _lastMoveAt;
    FrameworkElement? _current;

    public FocusEngine(FrameworkElement root)
    {
        _root = root;
        _root.PreviewMouseMove += (_, e) =>
        {
            var p = _root.PointToScreen(e.GetPosition(_root));
            _realMove = _hasMouse && p != _lastMouse;
            if (!_hasMouse)
            {
                _hasMouse = true;
                _lastMouse = p;
                return;
            }
            if (!_realMove) return;
            long now = Environment.TickCount64;
            if (now - _lastMoveAt > 250) _travel = 0;
            _travel += Math.Abs(p.X - _lastMouse.X) + Math.Abs(p.Y - _lastMouse.Y);
            _lastMouse = p;
            _lastMoveAt = now;
            if (_travel > 48) _mouseArmed = true;
        };
        _root.PreviewMouseDown += (_, _) => _mouseArmed = true;
    }

    public event Action<FrameworkElement?>? CurrentChanged;

    public FrameworkElement? Current => _current != null && IsUsable(_current) ? _current : null;

    public bool Animate { get; set; } = true;

    public bool MouseActive => _mouseArmed;

    public bool PadMode { get; set; }

    public void PadUsed()
    {
        _mouseArmed = false;
        _travel = 0;
    }

    public void MouseOver(FrameworkElement fe)
    {
        if (!_mouseArmed || !_realMove || fe == _current) return;
        Set(fe, scroll: false);
    }

    public void Set(FrameworkElement? fe, bool scroll = true)
    {
        if (fe == _current) return;
        if (_current != null)
        {
            HubFocus.SetIsCurrent(_current, false);
            if (HubFocus.GetScales(_current)) ScaleTo(_current, 1);
        }
        _current = fe;
        if (fe != null)
        {
            HubFocus.SetIsCurrent(fe, true);
            if (HubFocus.GetScales(fe)) ScaleTo(fe, Scale);
            Remember(fe);
            if (scroll) BringIntoView(fe);
            if (fe is TextBox box && !PadMode) box.Focus();
            else if (_root.IsKeyboardFocusWithin && System.Windows.Input.Keyboard.FocusedElement is TextBox) _root.Focus();
        }
        CurrentChanged?.Invoke(fe);
    }

    void Remember(FrameworkElement fe)
    {
        for (DependencyObject? d = fe; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement p && HubFocus.GetGroup(p) is { } group) _groupMemory[group] = (new WeakReference<FrameworkElement>(fe), fe.DataContext is { } data ? new WeakReference<object>(data) : null);
    }

    public void Restore(FrameworkElement scope, FrameworkElement? preferred)
    {
        if (preferred != null && IsUsable(preferred) && IsInside(preferred, scope))
        {
            Set(preferred);
            return;
        }
        Set(Targets(scope).OrderBy(t => Top(t)).ThenBy(t => Left(t)).FirstOrDefault());
    }

    public void EnsureInside(FrameworkElement scope)
    {
        if (Current is { } c && IsInside(c, scope)) return;
        Restore(scope, null);
    }

    public bool Move(Nav nav, FrameworkElement scope)
    {
        var from = Current;
        if (from == null)
        {
            Restore(scope, null);
            return Current != null;
        }
        if (nav is Nav.Left or Nav.Right && from is IHubAdjustable adj && adj.Adjust(nav == Nav.Left ? -1 : 1)) return true;

        var fromRect = Bounds(from);
        string? fromGroup = GroupOf(from);
        var fromRail = RailOf(from);
        var candidates = Targets(ScopeOf(from, scope)).Where(t => t != from && !Hidden(t, fromRail)).ToList();
        bool sideways = nav is Nav.Left or Nav.Right;
        var best = fromGroup == null ? null : Best(candidates.Where(t => GroupOf(t) == fromGroup).ToList(), fromRect, nav, alignedOnly: true);
        best ??= Best(candidates, fromRect, nav, alignedOnly: sideways);
        if (best == null && ScopeOf(from, scope) != scope) best = Best(Targets(scope).Where(t => t != from).ToList(), fromRect, nav, alignedOnly: sideways);
        if (best == null && sideways && fromGroup == null) best = Best(candidates, fromRect, nav);
        if (best == null) return false;

        string? toGroup = GroupOf(best);
        var toRail = RailOf(best);
        if (!sideways && toRail != null && RailOf(from) == null)
        {
            double edge = Bounds(toRail).Left - 1;
            best = candidates.Where(t => GroupOf(t) == toGroup && Bounds(t).Left >= edge).OrderBy(t => Bounds(t).Left).FirstOrDefault() ?? best;
        }
        else if (!sideways && toGroup != null && toGroup != fromGroup && _groupMemory.TryGetValue(toGroup, out var memory) && memory.Element.TryGetTarget(out var remembered)
            && (memory.Data == null || memory.Data.TryGetTarget(out var data) && ReferenceEquals(data, remembered.DataContext))
            && remembered != from && IsUsable(remembered) && candidates.Contains(remembered)
            && (toRail == null || Overlap(fromRect.Left, fromRect.Right, Bounds(remembered).Left, Bounds(remembered).Right) == 0))
            best = remembered;
        Set(best);
        return true;
    }

    public void Activate()
    {
        switch (Current)
        {
            case IHubActivatable a:
                a.Activate();
                break;
            case ToggleButton toggle:
                toggle.IsChecked = toggle.IsChecked != true;
                break;
            case Button button:
                if (new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
                break;
            case TextBox box:
                box.Focus();
                break;
        }
    }

    FrameworkElement? Best(List<FrameworkElement> candidates, Rect from, Nav nav, bool alignedOnly = false)
    {
        FrameworkElement? best = null;
        double bestScore = double.MaxValue;
        var c = Center(from);
        foreach (var t in candidates)
        {
            var r = Bounds(t);
            double primary, orthogonal;
            switch (nav)
            {
                case Nav.Up:
                    if (r.Bottom > from.Top + 4 && Center(r).Y >= c.Y - 1 || Center(r).Y >= from.Top) continue;
                    primary = Math.Max(0, from.Top - r.Bottom);
                    orthogonal = Overlap(from.Left, from.Right, r.Left, r.Right);
                    break;
                case Nav.Down:
                    if (r.Top < from.Bottom - 4 && Center(r).Y <= c.Y + 1 || Center(r).Y <= from.Bottom) continue;
                    primary = Math.Max(0, r.Top - from.Bottom);
                    orthogonal = Overlap(from.Left, from.Right, r.Left, r.Right);
                    break;
                case Nav.Left:
                    if (r.Right > from.Left + 4 && Center(r).X >= c.X - 1 || Center(r).X >= from.Left) continue;
                    primary = Math.Max(0, from.Left - r.Right);
                    orthogonal = Overlap(from.Top, from.Bottom, r.Top, r.Bottom);
                    break;
                case Nav.Right:
                    if (r.Left < from.Right - 4 && Center(r).X <= c.X + 1 || Center(r).X <= from.Right) continue;
                    primary = Math.Max(0, r.Left - from.Right);
                    orthogonal = Overlap(from.Top, from.Bottom, r.Top, r.Bottom);
                    break;
                default:
                    return null;
            }
            if (alignedOnly && orthogonal > 0) continue;
            var rc = Center(r);
            double drift = nav is Nav.Up or Nav.Down ? Math.Abs(rc.X - c.X) : Math.Abs(rc.Y - c.Y);
            double score = primary + 2.5 * orthogonal + 0.05 * drift;
            if (score < bestScore)
            {
                bestScore = score;
                best = t;
            }
        }
        return best;
    }

    static double Overlap(double a1, double a2, double b1, double b2)
    {
        if (b2 >= a1 && b1 <= a2) return 0;
        return b1 > a2 ? b1 - a2 : a1 - b2;
    }

    static Point Center(Rect r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);

    Rect Bounds(FrameworkElement fe)
    {
        try
        {
            var size = new Size(fe.ActualWidth, fe.ActualHeight);
            var rect = fe.TransformToAncestor(_root).TransformBounds(new Rect(size));
            if (fe.RenderTransform is ScaleTransform s && s.ScaleX != 1)
            {
                double dx = rect.Width * (1 - 1 / s.ScaleX) / 2, dy = rect.Height * (1 - 1 / s.ScaleY) / 2;
                rect.Inflate(-dx, -dy);
            }
            return rect;
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty;
        }
    }

    double Top(FrameworkElement fe) => Bounds(fe).Top;
    double Left(FrameworkElement fe) => Bounds(fe).Left;

    public static string? GroupOf(FrameworkElement fe)
    {
        for (DependencyObject? d = VisualTreeHelper.GetParent(fe); d != null; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement p && HubFocus.GetGroup(p) is { } g) return g;
        return null;
    }

    bool Hidden(FrameworkElement t, ScrollViewer? fromRail)
    {
        var rail = RailOf(t);
        if (rail == null || rail == fromRail) return false;
        var view = Bounds(rail);
        var r = Bounds(t);
        double x = Center(r).X;
        return x < view.Left + RailInset || x > view.Right;
    }

    static ScrollViewer? RailOf(FrameworkElement fe)
    {
        for (DependencyObject? d = VisualTreeHelper.GetParent(fe); d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer sv && HubFocus.GetRail(sv)) return sv;
        return null;
    }

    static FrameworkElement ScopeOf(FrameworkElement fe, FrameworkElement outer)
    {
        for (DependencyObject? d = VisualTreeHelper.GetParent(fe); d != null && d != outer; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement p && HubFocus.GetScope(p)) return p;
        return outer;
    }

    static bool IsInside(FrameworkElement fe, FrameworkElement scope)
    {
        for (DependencyObject? d = fe; d != null; d = VisualTreeHelper.GetParent(d))
            if (d == scope) return true;
        return false;
    }

    bool IsUsable(FrameworkElement fe) => fe.IsVisible && fe.IsEnabled && PresentationSource.FromVisual(fe) != null && IsInside(fe, _root);

    public List<FrameworkElement> Targets(DependencyObject scope)
    {
        var list = new List<FrameworkElement>();
        Collect(scope, list);
        return list;
    }

    void Collect(DependencyObject d, List<FrameworkElement> list)
    {
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if (child is UIElement ui && (ui.Visibility != Visibility.Visible || !ui.IsEnabled)) continue;
            if (child is FrameworkElement fe && HubFocus.GetIsTarget(fe))
            {
                if (fe.IsVisible && fe.ActualWidth > 0) list.Add(fe);
                continue;
            }
            Collect(child, list);
        }
    }

    void ScaleTo(FrameworkElement fe, double scale)
    {
        if (fe.RenderTransform is not ScaleTransform st || st.IsFrozen)
        {
            st = new ScaleTransform(1, 1);
            fe.RenderTransform = st;
            fe.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        if (!Animate || !Motion.Enabled)
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleX = st.ScaleY = scale;
            return;
        }
        var anim = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    static double? SnapTarget(FrameworkElement fe, ScrollViewer outer)
    {
        DependencyObject? d = VisualTreeHelper.GetParent(fe);
        for (; d != null && d != outer; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer rail && HubFocus.GetRail(rail)) break;
        try
        {
            if (d is not ScrollViewer railViewer || VisualTreeHelper.GetParent(railViewer) is not FrameworkElement row)
                return outer.VerticalOffset + fe.TransformToAncestor(outer).Transform(new Point()).Y < outer.ViewportHeight * 0.6 ? 0 : null;
            return outer.VerticalOffset + row.TransformToAncestor(outer).Transform(new Point()).Y - 8;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    void BringIntoView(FrameworkElement fe)
    {
        for (DependencyObject? d = VisualTreeHelper.GetParent(fe); d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is not ScrollViewer sv) continue;
            Rect r;
            try
            {
                r = fe.TransformToAncestor(sv).TransformBounds(new Rect(new Size(fe.ActualWidth, fe.ActualHeight)));
            }
            catch (InvalidOperationException)
            {
                return;
            }
            bool rail = HubFocus.GetRail(sv);
            if (sv.ScrollableWidth > 0)
            {
                double target = sv.HorizontalOffset;
                if (rail) target = sv.HorizontalOffset + r.Left - RailInset;
                else if (r.Left < 40) target += r.Left - 40;
                else if (r.Right > sv.ViewportWidth - 40) target += r.Right - sv.ViewportWidth + 40;
                SmoothScroll.To(sv, Math.Clamp(target, 0, sv.ScrollableWidth), horizontal: true, Animate);
            }
            if (sv.ScrollableHeight > 0 && HubFocus.GetSnap(sv) && SnapTarget(fe, sv) is double snap)
            {
                SmoothScroll.To(sv, Math.Clamp(snap, 0, sv.ScrollableHeight), horizontal: false, Animate);
            }
            else if (sv.ScrollableHeight > 0)
            {
                double margin = sv.ViewportHeight * 0.2;
                double target = sv.VerticalOffset;
                if (r.Top < margin) target += r.Top - margin;
                else if (r.Bottom > sv.ViewportHeight - margin) target += r.Bottom - sv.ViewportHeight + margin;
                SmoothScroll.To(sv, Math.Clamp(target, 0, sv.ScrollableHeight), horizontal: false, Animate);
            }
        }
    }
}

static class SmoothScroll
{
    sealed class State
    {
        public double X, Y;
        public bool Running;
    }

    static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached("ScrollState", typeof(State), typeof(SmoothScroll));

    public static void To(ScrollViewer sv, double offset, bool horizontal, bool animate)
    {
        if (!animate || !Motion.Enabled)
        {
            if (horizontal) sv.ScrollToHorizontalOffset(offset);
            else sv.ScrollToVerticalOffset(offset);
            return;
        }
        var state = (State?)sv.GetValue(StateProperty);
        if (state == null)
        {
            state = new State();
            sv.SetValue(StateProperty, state);
        }
        if (!state.Running)
        {
            state.X = sv.HorizontalOffset;
            state.Y = sv.VerticalOffset;
        }
        if (horizontal) state.X = offset;
        else state.Y = offset;
        if (state.Running) return;
        state.Running = true;
        void Step(object? s, EventArgs e)
        {
            double dx = state.X - sv.HorizontalOffset, dy = state.Y - sv.VerticalOffset;
            if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5 || !sv.IsVisible)
            {
                sv.ScrollToHorizontalOffset(state.X);
                sv.ScrollToVerticalOffset(state.Y);
                state.Running = false;
                CompositionTarget.Rendering -= Step;
                return;
            }
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset + dx * 0.2);
            sv.ScrollToVerticalOffset(sv.VerticalOffset + dy * 0.2);
        }
        CompositionTarget.Rendering += Step;
    }
}
