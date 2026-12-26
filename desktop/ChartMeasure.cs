using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ZecClient;

// Anchor ranges and horizontal levels to actual closes from the current snapshot.
public sealed class ChartMeasure : FrameworkElement
{
    readonly List<(int A,int B)> marks = new();
    readonly Pen guide = new(Brushes.LightGoldenrodYellow, 1.4);
    readonly Pen mark = new(Brushes.White, 1.6);
    readonly Brush ink = new SolidColorBrush(Color.FromRgb(25,25,29));
    decimal[] prices = [];
    int start = -1, end = -1;
    decimal min, span;
    public double Edge { get; set; } = .05;
    internal int Count => marks.Count;

    public ChartMeasure()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        ToolTip = "Drag between prices. Shift-click for a level. Right-click or press Delete to clear.";
    }

    internal void Bind(decimal[] data)
    {
        Clear();
        prices = data;
        IsHitTestVisible = data.Length > 1;
        if (prices.Length == 0) return;
        min = span = data[0];
        foreach (decimal p in data) { min = Math.Min(min,p); span = Math.Max(span,p); }
        span -= min;
    }

    int Index(MouseEventArgs e) => Math.Clamp(
        (int)Math.Round((prices.Length-1)*e.GetPosition(this).X / Math.Max(ActualWidth,1)), 0, prices.Length-1);

    internal void MeasureRange(int a, int b)
    {
        if (a == b || a < 0 || b < 0 || a >= prices.Length || b >= prices.Length) return;
        Mark(a,b);
    }

    internal void MeasureLevel(int i)
    {
        if (i >= 0 && i < prices.Length) Mark(i,i);
    }

    void Mark(int a, int b)
    {
        if (marks.Count == 8) marks.RemoveAt(0);
        marks.Add((a,b));
        InvalidateVisual();
    }

    internal void Clear()
    {
        marks.Clear();
        start = end = -1;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (prices.Length < 2) return;
        Focus();
        if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            MeasureLevel(Index(e));
            e.Handled = true;
            return;
        }
        if (!CaptureMouse()) return;
        start = end = Index(e);
        InvalidateVisual();
        e.Handled = true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (start < 0) return;
        MeasureRange(start, Index(e));
        ReleaseMouseCapture();
        e.Handled = true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        start = end = -1;
        InvalidateVisual();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (prices.Length < 2) return;
        int index = Index(e);
        if (index == end) return;
        end = index;
        InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (start < 0) { end = -1; InvalidateVisual(); }
    }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) { Clear(); e.Handled = true; }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Delete or Key.Escape) { Clear(); e.Handled = true; }
    }

    Point At(int i)
    {
        double height = ActualHeight;
        double pad = Edge;
        double ratio = span == 0 ? .5 : (double)((prices[i]-min)/span);
        return new Point(ActualWidth*i/(prices.Length-1), height*(1-pad-ratio*(1-2*pad)));
    }

    void Trace(DrawingContext dc, int a, int b)
    {
        var first = At(a);
        if (a == b)
        {
            dc.DrawLine(guide, new Point(0,first.Y), new Point(ActualWidth,first.Y));
            dc.DrawEllipse(ink,mark,first,3,3);
            return;
        }
        var last = At(b);
        dc.DrawLine(mark, first, last);
        dc.DrawEllipse(ink,mark,first,3,3);
        dc.DrawEllipse(ink,mark,last,3,3);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (prices.Length < 2) return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        foreach (var (a,b) in marks) Trace(dc,a,b);
        if (end < 0 && marks.Count == 0) return;
        var pair = marks.Count == 0 ? (-1,-1) : marks[^1];
        int from = end >= 0 ? start : pair.Item1;
        int to = end >= 0 ? end : pair.Item2;
        var point = At(to);
        if (end >= 0)
        {
            dc.DrawLine(guide, new Point(point.X,0), new Point(point.X,ActualHeight));
            if (start >= 0) Trace(dc,start,end);
        }
        string text = "USD " + prices[to].ToString("0.00##########", CultureInfo.InvariantCulture);
        if (from >= 0 && from != to && prices[from] > 0)
            text += "   " + ((double)prices[to]/(double)prices[from]-1).ToString("+0.00%;-0.00%;0.00%", CultureInfo.InvariantCulture);
        var label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 13, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double x = Math.Max(0, Math.Min(point.X+9, ActualWidth-label.Width-16));
        var box = new Rect(x,3,label.Width+14,label.Height+6);
        dc.DrawRoundedRectangle(ink,null,box,6,6);
        dc.DrawText(label, new Point(x+7,6));
    }
}
