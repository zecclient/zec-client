using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ZecClient;

public partial class Dashboard : UserControl
{
    readonly Suite suite;
    string[] names = [], matches = [];
    string selected = "";
    bool reveal, showNames;
    readonly CancellationTokenSource stop = new();

    internal Dashboard(Suite suite)
    {
        this.suite = suite;
        InitializeComponent();
        AddTool("zkSNARKs", "Browse artwork on Zilk Road", 6, "M2 3 H22 V21 H2 Z M2 17 L9 10 L16 17 M13 14 L17 10 L22 15 M16 7 H18");
        AddTool("Swap / Bridge", "Cross-chain quotes and tracking", 2, "M2 7 H21 L16 2 M22 17 H3 L8 22");
        AddTool("ZEC pairs", "Venues, trades and liquidity", 5, "M4 21 V13 M12 21 V3 M20 21 V8");
        DrawBars(null);
    }

    internal void Close() { stop.Cancel(); stop.Dispose(); }

    void WalletClick(object sender, RoutedEventArgs e)
    {
        var action = (string)((Button)sender).Tag;
        suite.WalletAction(action, selected.Length > 0 && action is not ("Restore" or "Create") ? selected : null);
    }
    void ToolClick(object sender, RoutedEventArgs e) => suite.Go("Terminal", int.Parse((string)((Button)sender).Tag));
    void OverviewClick(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Refresh(suite.main);
    }

    internal void Refresh(ChainWallet? account)
    {
        names = ChainWallet.Wallets(true);
        if (account?.Unlocked != true && names.Length == 0) reveal = showNames = false;
        if (!names.Contains(selected)) selected = names.FirstOrDefault(n =>
            string.Equals(n, account?.ActiveName, StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault() ?? "";
        UpdateDeck();
    }

    internal void Conceal()
    {
        reveal = showNames = false;
        selected = "";
        Search.Clear();
        Deck.Children.Clear();
        Balance.ToolTip = Free.ToolTip = null;
        Balance.Text = Free.Text = HeightLabel.Text = Percent.Text = "";
        DescribeAmounts(false);
    }

    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        UpdateDeck();
    }

    void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Search.Clear();
        else if (e.Key == Key.Enter && matches.Length > 0) suite.WalletAction("Open", selected);
        else return;
        e.Handled = true;
    }

    void Step(object sender, RoutedEventArgs e)
    {
        if (matches.Length < 2) return;
        int delta = (string)((Button)sender).Tag == "1" ? 1 : -1;
        selected = matches[(Array.IndexOf(matches, selected) + delta + matches.Length) % matches.Length];
        UpdateDeck();
    }

    void ToggleValues(object sender, RoutedEventArgs e)
    {
        if (names.Length == 0) { suite.WalletAction("Create"); return; }
        if (reveal || showNames)
        {
            reveal = showNames = false;
            Search.Clear();
        }
        else if (SelectedWalletOpen) reveal = true;
        else showNames = true;
        UpdateDeck();
    }

    bool SelectedWalletOpen => suite.main?.Unlocked == true &&
        selected.Equals(suite.main.ActiveName, StringComparison.OrdinalIgnoreCase);

    void DescribeAmounts(bool visible)
    {
        AutomationProperties.SetName(Balance, visible ? "Last balance, " + Balance.Text : "Last balance hidden");
        AutomationProperties.SetName(Free, visible ? "Available, " + Free.Text : "Available balance hidden");
    }

    void UpdateDeck()
    {
        var wallet = suite.main;
        matches = names.Where(n => n.Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!matches.Contains(selected)) selected = matches.FirstOrDefault() ?? "";
        bool active = SelectedWalletOpen;
        if (!active) reveal = false;
        Count.Text = names.Length + " local";
        HideValues.Content = names.Length == 0 ? "Get started" : reveal || showNames ? "Hide details" : active ? "Show balance" : "Show names";
        Previous.Visibility = Next.Visibility = matches.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        Subtitle.Text = matches.Length == 0 ? (Search.Text.Length > 0 ? "No matching wallets" : "Create or restore a wallet to begin") :
            $"Wallet {Array.IndexOf(matches, selected) + 1} of {matches.Length}   /   {(active ? "Open" : "Select to unlock")}";
        Balance.Text = active && reveal ? wallet!.BalanceText : "••••";
        Free.Text = active && reveal ? wallet!.AvailableText.Replace("Sync to check availability","Sync first") : "••••";
        DescribeAmounts(active && reveal);
        foreach (var field in new[] { Balance, Free })
        {
            field.FontSize = Math.Min(23, 227.0 / Math.Max(1, field.Text.Length));
            field.ToolTip = field.Text;
        }
        Connection.Text = active ? wallet!.CheckpointStatus switch {
            "AT TIP" => "Scanned", "SYNCING" => "Syncing", "INCOMPLETE" => "Partial", _ => "Saved"
        } : names.Length == 0 ? "Set up" : "Locked";
        Percent.Text = active && reveal ? $"{wallet!.Fraction:P0}" : "·";
        HeightLabel.Text = active ? reveal ? wallet!.HeightLabel : "Details hidden" : names.Length == 0 ? "No wallet yet" : "Unlock to view";
        DrawDial(active && reveal ? wallet!.Fraction : 0);

        var cards = new List<(string title, Action click)>();
        int index = Array.IndexOf(matches, selected);
        for (int i = 0; i < Math.Min(matches.Length, 5); i++)
        {
            int d = i % 2 == 0 ? -i/2 : (i+1)/2;
            var name = matches[(index + d + matches.Length) % matches.Length];
            cards.Add((showNames ? name : $"Wallet {Array.IndexOf(names, name) + 1}", () => suite.WalletAction("Open", name)));
        }
        cards.Add(("New wallet", () => suite.WalletAction("Create")));
        cards.Add(("Restore", () => suite.WalletAction("Restore")));
        cards.Add(("Testnet", () => suite.Go("Testnet")));
        cards.Add(("Lab", () => suite.Go("Lab")));
        cards.Add(("NFTs", () => suite.Go("NFTs")));
        Deck.Children.Clear();
        int[] positions = [0,1,-1,2,-2];
        for (int i = 0; i < positions.Length; i++) AddCard(cards[i].title, cards[i].click, positions[i]);
    }

    static LinearGradientBrush Metal(int finish)
    {
        string[] shades = finish switch {
            0 => ["#FFE374","#FFCF36","#FFF5BA","#FFDF5D","#FFBB16","#E89E0A"],
            1 => ["#A5A8BA","#FAF8FC","#D6D4F0","#FFEFC6","#C3C3D6","#858699"],
            _ => ["#646871","#3E4049","#777A81","#464953","#25272E","#54575E"]
        };
        var fill = new LinearGradientBrush { StartPoint = new Point(.15,0), EndPoint = new Point(.8,1) };
        double[] offsets = [0,.21,.36,.42,.72,1];
        for (int i=0; i<shades.Length; i++)
            fill.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(shades[i]), offsets[i]));
        fill.Freeze();
        return fill;
    }

    static TextBlock Label(string text, Brush ink, double size, bool bold = false) => new() {
        Text = text, Foreground = ink, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
    };

    static void Enter(Animatable target, DependencyProperty axis, double start, double end, int delay)
    {
        if (!Suite.Motion) return;
        target.BeginAnimation(axis, new DoubleAnimation(start, end, TimeSpan.FromMilliseconds(390)) {
            BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    Button Link(string name, UIElement face, Action click)
    {
        var b = new Button { Style = (Style)FindResource("Bare"), Content = face, Padding = new Thickness(0) };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    static Geometry Filigree()
    {
        var curves = new GeometryGroup();
        for (int j=0; j<18; j++)
        {
            int y = 53 + j*5;
            curves.Children.Add(Geometry.Parse(FormattableString.Invariant($"M-1 {y} C60 {y+78} 90 {y-41} 176 {y+8}")));
        }
        curves.Freeze();
        return curves;
    }
    static readonly Geometry waves = Filigree();

    void AddCard(string title, Action click, int position)
    {
        int distance = Math.Abs(position);
        var ink = (Brush)FindResource(distance == 2 ? "Text" : "Ink");
        var art = new Grid { Width = 174, Height = 240, Clip = new RectangleGeometry(new Rect(0,0,174,240),22,22) };
        art.Children.Add(new Border { Background = Metal(distance), CornerRadius = new CornerRadius(22), BorderBrush = Brushes.White, BorderThickness = new Thickness(.75) });
        var label = Label(title, ink, 14, true);
        label.Margin = new Thickness(14,14,14,0);
        label.VerticalAlignment = VerticalAlignment.Top;
        label.TextAlignment = position > 0 ? TextAlignment.Right : TextAlignment.Left;
        if (distance != 0) { label.MaxWidth = 80; label.HorizontalAlignment = position > 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left; }
        art.Children.Add(label);
        art.Children.Add(new Path { Data = waves, Stroke = ink, StrokeThickness = .65, Opacity = .16 });
        var mark = new Image { Source = (ImageSource)FindResource("GhostImage"), Width = distance == 0 ? 62 : 38,
            Opacity = distance == 0 ? .97 : .76, HorizontalAlignment = position > 0 ? HorizontalAlignment.Right : position < 0 ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(23,distance == 0 ? 71 : 60,23,0) };
        double radius = mark.Width/2;
        mark.Clip = new EllipseGeometry(new Point(radius, radius), radius, radius);
        art.Children.Add(mark);
        var button = Link(title, art, click);
        button.ToolTip = title;
        Panel.SetZIndex(button, 3-distance);
        Canvas.SetLeft(button, 253 + position*100);
        Canvas.SetTop(button, 12 + distance*34);
        var move = new TranslateTransform();
        button.RenderTransform = move;
        button.MouseEnter += (_, _) => { if (Suite.Motion) move.Y = -7; };
        button.MouseLeave += (_, _) => move.Y = 0;
        Deck.Children.Add(button);
        Enter(move, TranslateTransform.YProperty, 125, 0, distance*48);
    }

    void AddTool(string title, string detail, int tool, string symbol)
    {
        int index = Tools.Children.Count;
        var ink = (Brush)FindResource(index == 2 ? "Text" : "Ink");
        var row = new Grid { Width = 364, Height = 73 };
        row.Children.Add(new Border { CornerRadius = new CornerRadius(37), Background = Metal(index), BorderBrush = (Brush)FindResource("Rim"), BorderThickness = new Thickness(1) });
        var icon = new Path { Stroke = ink, Data = Geometry.Parse(symbol), Stretch = Stretch.Uniform, Width = 23, Height = 23, StrokeThickness = 2 };
        foreach (bool left in new[] { true,false })
            row.Children.Add(new Border { Width = 47, Height = 47, Margin = new Thickness(13,0,13,0), CornerRadius = new CornerRadius(24),
                Background = new SolidColorBrush(Color.FromArgb(86,255,255,255)), HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                Child = left ? icon : new TextBlock { Text = "↗", FontSize = 21, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center } });
        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(74,0,61,0) };
        copy.Children.Add(Label(title, ink, 18, true));
        copy.Children.Add(Label(detail, ink, 13));
        row.Children.Add(copy);
        var b = Link(title, row, () => suite.Go(tool == 6 ? "NFTs" : "Terminal",tool));
        b.Margin = new Thickness(0,0,0,6);
        Tools.Children.Add(b);
        var move = new TranslateTransform();
        b.RenderTransform = move;
        Enter(move, TranslateTransform.XProperty, 26,0,60*index);
    }

    void DrawDial(double progress)
    {
        Dial.Children.Clear();
        var off = new SolidColorBrush(Color.FromArgb(87,255,255,255));
        for (int i=0; i<=70; i++)
        {
            double x = -Math.Cos(Math.PI*i/70), y = -Math.Sin(Math.PI*i/70);
            double r = i%5==0 ? 79 : 84;
            Dial.Children.Add(new Line { X1=103+98*x, Y1=102+98*y, X2=103+r*x, Y2=102+r*y, StrokeThickness = 2.2,
                Stroke = (i+1)/71.0 <= progress ? (Brush)FindResource("Gold") : off });
        }
    }

    void DrawBars(Candle[]? candles)
    {
        Bars.Children.Clear();
        decimal min = candles?.Min(c=>c.Close) ?? 0, max = candles?.Max(c=>c.Close) ?? 1;
        for (int i=0; i<72; i++)
        {
            double h = candles == null ? 9 + 4*Math.Cos(i*.27) :
                10 + (max == min ? 36 : (double)((candles[i/3].Close-min)/(max-min))*70);
            var bar = new Rectangle { Width = 3, Height = h, RadiusX = 1.5, RadiusY = 1.5, Fill = (Brush)FindResource("Sun"),
                Opacity = candles == null ? .42 : i%3 == 2 ? .55 : 1, RenderTransformOrigin = new Point(.5,1) };
            Canvas.SetLeft(bar,i*4.9);
            Canvas.SetTop(bar, candles == null ? 40 - Math.Sin(i*.18)*Math.Sin(i*.046)*27 - h/2 : 84-h);
            if (candles != null) bar.ToolTip = $"{candles[i/3].Time.UtcDateTime:HH:mm} UTC    USD {candles[i/3].Close:N2}";
            var grow = new ScaleTransform();
            bar.RenderTransform = grow;
            Bars.Children.Add(bar);
            Enter(grow, ScaleTransform.ScaleYProperty, .05,1,i*3);
        }
    }

    async void ReadPrice(object sender, RoutedEventArgs e)
    {
        LoadPrice.IsEnabled = false;
        PriceNote.Text = "Connecting to Coinbase…";
        try
        {
            using var data = new PublicData();
            var market = await data.ReadMarket(false,stop.Token);
            Price.Text = "$" + market.Price.ToString("N2");
            DrawBars(market.Candles);
            PriceNote.Text = $"24 hourly closes   /   {market.At.UtcDateTime:HH:mm} UTC";
        }
        catch (Exception)
        {
            Price.Text = "Price unavailable";
            PriceNote.Text = "Check your connection and retry.";
            DrawBars(null);
        }
        finally { LoadPrice.IsEnabled = true; }
    }
}
