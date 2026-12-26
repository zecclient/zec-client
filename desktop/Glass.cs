using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZecClient;

static class Finish
{
    internal static SolidColorBrush ColorOf(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    static Brush Gradient(params string[] colors)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(.18,0), EndPoint = new Point(.82,1) };
        for (int i=0; i<colors.Length; i++)
            b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(colors[i]), (double)i/(colors.Length-1)));
        b.Freeze();
        return b;
    }

    internal static readonly Brush Gold = Gradient("#FFC620","#FFE479","#FFF3BD","#FFDB57","#FFBF0E","#E7960B");
    internal static readonly Brush Silver = Gradient("#9699A8","#ECECFB","#FFF9E8","#C5C5EB","#FDE3C0","#C8C6D1","#868797");
    internal static readonly Brush Carbon = Gradient("#303337","#606370","#49494F","#2A2C31","#17191E");
    internal static readonly Brush Onyx = Gradient("#474952","#303139","#1A1C22","#111217");
    internal static readonly Brush Mist = Gradient("#54545C","#3B3D45","#282930","#202125");
    internal static readonly Brush Clear = Gradient("#A547494E","#9B38383D","#AE22242A");
    internal static readonly Brush Amber = Gradient("#E7765E36","#C248433B","#B827282D","#D9202126");
    internal static readonly Brush Pearl = Gradient("#CF636471","#AE42424C","#BA2D2D37","#C9212229");
    internal static readonly Brush Rim = Gradient("#88FFFFFF","#44FFFFFF","#21FFFFFF","#33FFFFFF");
    internal static readonly Brush Ink = ColorOf("#16171A");
    internal static readonly Brush Line = ColorOf("#26FFFFFF");
    internal static readonly Brush Etch = ColorOf("#2914151A");

    internal static void Rise(FrameworkElement view, int delay, double distance)
    {
        if (!SystemParameters.ClientAreaAnimation || Environment.GetEnvironmentVariable("ZEC_DESKTOP_TEST") == "1") return;
        var t = new TranslateTransform(0,distance);
        view.RenderTransform = t;
        var rise = new DoubleAnimation(distance,0,TimeSpan.FromMilliseconds(360)) {
            BeginTime = TimeSpan.FromMilliseconds(delay), FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        rise.Completed += (_,_) => t.Y = 0;
        t.BeginAnimation(TranslateTransform.YProperty, rise);
    }
}

// The header wraps the actual width of the controls, including when the wallet locks.
public sealed class SectionBar : Grid
{
    public SectionBar()
    {
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - 1, h = ActualHeight - 1;
        if (ColumnDefinitions.Count != 2 || w < 160 || h < 40) return;
        double x = Math.Clamp(ColumnDefinitions[0].ActualWidth, 85, w - 62);
        double r = Math.Min(28, h / 2 - 1);
        var g = new StreamGeometry();
        using (var a = g.Open())
        {
            void To(double u, double v) => a.LineTo(new Point(u,v),true,true);
            void Turn(double u,double v,double m,double n) =>
                a.QuadraticBezierTo(new Point(u,v),new Point(m,n),true,true);
            a.BeginFigure(new Point(r,1),true,true);
            To(x-34,1);
            a.BezierTo(new Point(x+6,1),new Point(x-18,h-6),new Point(x+37,h-6),true,true);
            To(w-r,h-6);
            Turn(w-9,h-6,w-2,h-21);
            Turn(w-5,h,w-r,h);
            To(r,h);
            Turn(1,h,1,h-r);
            To(1,r);
            Turn(1,1,r,1);
        }
        g.Freeze();
        dc.DrawGeometry(Finish.Onyx,new Pen(Finish.Rim,1),g);
    }
}

// Reserve the top-right corner for a circular instrument. All other content uses normal layout.
public sealed class Plate : Border
{
    public string Tone { get; set; } = "Glass";
    public string Stamp { get; set; } = "";
    public bool Lines { get; set; }
    public bool Layered { get; set; }
    static readonly Dictionary<string, Geometry> icons = new();
    public Plate()
    {
        CornerRadius = new CornerRadius(30);
        Padding = new Thickness(24,20,24,20);
        IsVisibleChanged += (_,_) => {
            if (IsVisible && (Stamp.Length > 0 || Lines || Tone == "Pearl"))
                Finish.Rise(this, Grid.GetColumn(this) > 0 ? 48 : 0, 10);
        };
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth-1, h = ActualHeight-1;
        if (w <= 2 || h <= 2) return;
        var fill = Tone switch {
            "Sun" => Finish.Gold, "Alloy" => Finish.Silver, "Honey" => Finish.Amber,
            "Night" => Finish.Onyx, "Mist" => Finish.Mist,
            "Pearl" => Finish.Pearl, "Smoke" => Finish.Carbon, _ => Finish.Clear
        };
        bool bright = Tone is "Sun" or "Alloy";
        bool stamp = Stamp.Length > 0 && w >= 200 && h >= 100;
        double r = Math.Min(CornerRadius.TopLeft, Math.Min(w,h)/2);
        bool stack = Layered && w > 140 && h > 74;
        if (stack)
        {
            var border = new Pen(Finish.Rim,1);
            dc.DrawRoundedRectangle(bright ? Finish.Carbon : Finish.Gold,border,new Rect(38,1,w-76,h-3),r,r);
            dc.DrawRoundedRectangle(Tone == "Alloy" ? Finish.Gold : Finish.Silver,border,new Rect(18,10,w-36,h-12),r,r);
            dc.PushTransform(new TranslateTransform(0,19));
            h -= 19;
        }
        Geometry shape;
        if (stamp)
        {
            var g = new StreamGeometry();
            using (var a = g.Open())
            {
                void To(double x,double y) => a.LineTo(new Point(x,y),true,true);
                void Corner(double x,double y,double x1,double y1) =>
                    a.QuadraticBezierTo(new Point(x,y),new Point(x1,y1),true,true);
                a.BeginFigure(new Point(r,1),true,true);
                To(w-86,1);
                Corner(w-66,1,w-66,22);
                a.BezierTo(new Point(w-66,58),new Point(w-57,66),new Point(w-22,66),true,true);
                Corner(w,66,w,87);
                To(w,h-r); Corner(w,h,w-r,h);
                To(r,h); Corner(1,h,1,h-r);
                To(1,r); Corner(1,1,r,1);
            }
            g.Freeze();
            shape = g;
        }
        else shape = new RectangleGeometry(new Rect(1,1,w-1,h-1),r,r);
        dc.DrawGeometry(fill, new Pen(Finish.Rim,1.1),shape);
        if (Lines)
        {
            dc.PushClip(shape);
            var pen = new Pen(bright ? Finish.Etch : Finish.Line,.85);
            for(int i=0; i<21; i++)
                dc.DrawEllipse(null,pen,new Point(w*.86,h*1.82),w*.47+i*6,h*1.15+i*4);
            dc.Pop();
        }
        if (!stamp)
        {
            if (stack) dc.Pop();
            return;
        }
        dc.DrawEllipse(bright ? Finish.Carbon : Finish.Gold,new Pen(Finish.Rim,1),new Point(w-29,29),27,27);
        dc.PushTransform(new TranslateTransform(w-41,17));
        var icon = Stamp switch
        {
            "card" => "M2 5 H22 V19 H2 Z M2 10 H22 M6 15 H10",
            "arrow" => "M4 20 L20 4 M5 4 H20 V19",
            "lock" => "M6 10 V7 A6 6 0 0 1 18 7 V10 M4 10 H20 V22 H4 Z M12 14 V18",
            "image" => "M2 3 H22 V21 H2 Z M3 17 L9 10 16 17 M13 14 L18 10 22 15 M15 7 H17",
            "lab" => "M8 2 H16 M10 2 V9 L3 21 H21 L14 9 V2 M7 15 H17",
            "swap" => "M2 7 H21 L16 2 M22 17 H3 L8 22",
            "graph" => "M3 4 V21 H22 M6 15 L11 9 15 13 22 5",
            "search" => "M18 10 A8 8 0 1 1 2 10 A8 8 0 1 1 18 10 M16 16 L22 22",
            "qr" => "M2 2 H9 V9 H2 Z M15 2 H22 V9 H15 Z M2 15 H9 V22 H2 Z M15 15 H18 V18 H22 V22 M15 20 V22",
            "cube" => "M12 1 L22 7 V17 L12 23 L2 17 V7 Z M2 7 L12 13 L22 7 M12 13 V23",
            _ => "M12 1 L21 5 V12 Q21 19 12 23 Q3 19 3 12 V5 Z M8 12 L11 15 16 9"
        };
        if (!icons.TryGetValue(icon, out var symbol))
        {
            symbol = Geometry.Parse(icon);
            symbol.Freeze();
            icons.Add(icon, symbol);
        }
        dc.DrawGeometry(null,new Pen(bright ? Brushes.White : Finish.Ink,1.7) { LineJoin=PenLineJoin.Round },symbol);
        dc.Pop();
        if (stack) dc.Pop();
    }
}

public sealed class Sculpture : FrameworkElement
{
    public string Model { get; set; } = "Cards";
    static readonly Dictionary<string,DrawingGroup> drawings = new();
    public Sculpture()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        IsVisibleChanged += (_,_) => { if (IsVisible) Finish.Rise(this,45,21); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        var scale = Math.Min(ActualWidth/300,ActualHeight/198);
        if (scale <= 0) return;
        if (!drawings.TryGetValue(Model, out var art))
        {
            art = new DrawingGroup();
            using (var context = art.Open()) Draw(context,Model);
            art.Freeze();
            drawings.Add(Model,art);
        }
        dc.PushTransform(new TranslateTransform((ActualWidth-scale*300)/2,(ActualHeight-scale*198)/2));
        dc.PushTransform(new ScaleTransform(scale,scale));
        dc.DrawDrawing(art);
        dc.Pop();
        dc.Pop();
    }

    static void Draw(DrawingContext d, string model)
    {
        var rim = new Pen(Finish.Rim,1.3);
        var hair = new Pen(Finish.Etch,.75);
        var white = new Pen(Finish.Line,.85);
        var shade = Finish.ColorOf("#36111218");
        var ink = Finish.Ink;
        var gold = Finish.Gold;
        var silver = Finish.Silver;
        var dark = Finish.Carbon;
        void Move(double x,double y) => d.PushTransform(new TranslateTransform(x,y));
        void Tilt(double angle) => d.PushTransform(new RotateTransform(angle));
        void Shape(string data,Brush? brush, Pen? pen = null) => d.DrawGeometry(brush,pen,Geometry.Parse(data));
        void Zed(Brush brush) => Shape("M-6 -33 H6 V-26 H25 V-17 L-8 15 H25 V26 H6 V33 H-6 V26 H-25 V16 L8 -15 H-25 V-26 H-6Z",brush);
        void Coin(double x,double y,double tilt,double size,bool light)
        {
            Move(x,y); Tilt(tilt); d.PushTransform(new ScaleTransform(size*.85,size));
            for(int n=16; n>=0; n--)
                d.DrawEllipse(n==0 ? (light?silver:gold) : dark,n==0?rim:hair,new Point(n,0),63,63);
            for(int n=0;n<20;n++)
            {
                double angle= -1.35 + n*.14;
                double tx=63*Math.Cos(angle), ty=63*Math.Sin(angle);
                d.DrawLine(white,new Point(tx,ty),new Point(tx+16,ty));
            }
            d.DrawEllipse(null,new Pen(Finish.Etch,2),new Point(0,0),55,55);
            for(int n=0;n<60;n++)
            {
                double x1=Math.Cos(n*Math.PI/30), y1=Math.Sin(n*Math.PI/30);
                d.DrawLine(hair,new Point(x1*49,y1*49),new Point(x1*53,y1*53));
            }
            Zed(ink);
            d.Pop(); d.Pop(); d.Pop();
        }
        void Card(double x, double y,double angle,Brush color)
        {
            Move(x,y); Tilt(angle);
            var shape = new RectangleGeometry(new Rect(-92,-56,184,112),16,16);
            d.DrawRoundedRectangle(shade,null,new Rect(-92,-50,184,112),16,16);
            d.DrawGeometry(color,rim,shape);
            d.PushClip(shape);
            for(int i=0;i<23;i++)
                d.DrawEllipse(null,hair,new Point(55,84),73+i*6,47+i*3.4);
            d.Pop();
            d.DrawRoundedRectangle(silver,hair,new Rect(-74,-34,32,24),5,5);
            for(int i=0;i<3;i++)
                d.DrawLine(hair,new Point(-74,-29+i*6),new Point(-42,-29+i*6));
            d.DrawRoundedRectangle(gold,hair,new Rect(-64,-28,12,12),3,3);
            for(int i=0;i<3;i++)
                for(int j=0;j<4;j++)
                    d.DrawEllipse(ink,null,new Point(-72+i*28+j*5,23),1.45,1.45);
            Move(50,-3); d.PushTransform(new ScaleTransform(.72,.72)); Zed(ink);
            d.Pop(); d.Pop(); d.Pop(); d.Pop();
        }

        switch (model)
        {
            case "Cards":
            case "Test":
                Card(119,84,-16,dark);
                Card(144,94,-5,model=="Test"?gold:silver);
                Card(165,111,10,model=="Test"?silver:gold);
                break;
            case "Coin":
                Coin(128,98,-15,1.34,false);
                break;
            case "Curve":
                for (int i=0; i<14; i++)
                {
                    double h=20+139*Math.Pow(i/13.0,2.55);
                    double x=28+18*i;
                    d.DrawRoundedRectangle(dark,hair,new Rect(x+4,179-h,13,h),6,6);
                    d.DrawRoundedRectangle(i<9?silver:gold,rim,new Rect(x,177-h,13,h),6,6);
                }
                Coin(107,71,-19,.87,false);
                break;
            case "Trade":
                Coin(189,85,15,1,true);
                Coin(105,117,-16,1,false);
                var arrow = new Pen(Brushes.White, 4) { LineJoin = PenLineJoin.Round };
                Shape("M41 62 Q76 8 123 25 L110 11 M123 25 L106 36 M264 127 Q239 187 180 171 L193 185 M180 171 L198 157",null,arrow);
                break;
            case "Network":
                for (int i=2;i>=0;i--)
                {
                    Move(150,54+36*i);
                    Shape("M-91 0 L0 46 91 0 V16 L0 63 -91 16Z",dark,rim);
                    Shape("M-91 0 L0 46 91 0 0 -46Z",i==0?gold:i==1?silver:dark,rim);
                    Shape("M-91 0 L0 46 V63 L-91 16Z",shade);
                    for (int k=-4;k<=4;k++)
                    {
                        int n=k*10;
                        d.DrawLine(hair,new Point(-45+n,-22-n*.5),new Point(45+n,22-n*.5));
                        d.DrawLine(hair,new Point(-45+n,22+n*.5),new Point(45+n,-22+n*.5));
                    }
                    for (int j=0;j<3;j++) d.DrawEllipse(gold,null,new Point(58+j*8,25-j*4),2,2);
                    d.Pop();
                }
                break;
            case "Lab":
                Move(150,99);
                for(int i=0;i<3;i++)
                {
                    Tilt(i*60);
                    d.DrawEllipse(null,new Pen(i==0?gold:silver,3),new Point(0,0),99,39);
                    d.DrawEllipse(i==1?gold:silver,rim,new Point(99,0),10,10);
                    d.Pop();
                }
                d.DrawEllipse(gold,rim,new Point(0,0),40,40);
                d.PushTransform(new ScaleTransform(.74,.74)); Zed(ink); d.Pop(); d.Pop();
                break;
            case "Pulse":
                for (int i=0;i<27;i++)
                {
                    double h = 27+Math.Sin(Math.PI*i/26)*(84+54*Math.Cos(i*.61));
                    d.DrawRoundedRectangle(i<14?silver:gold,null,new Rect(18+10*i,99-h/2,6,h),3,3);
                }
                break;
            case "Pools":
                for (int i=0;i<3;i++)
                {
                    Move(150,38+i*54);
                    if (i==1) d.PushTransform(new ScaleTransform(-1,1));
                    Shape("M-112 18 L-76 -18 H112 L76 18 Z", i==1?silver:gold,rim);
                    Shape("M-112 18 L76 18 L112 -18 V-9 L76 27 H-112Z",dark,hair);
                    if (i==1) d.Pop();
                    d.Pop();
                }
                break;
            case "Ticket":
                Move(149,96); Tilt(9);
                Shape("M-57 -80 H57 Q69 -80 69 -68 V22 C52 22 52 42 69 42 V81 L57 74 45 81 33 74 21 81 9 74 -3 81 -15 74 -27 81 -39 74 -51 81 -69 74 V42 C-52 42 -52 22 -69 22 V-68 Q-69 -80 -57 -80Z",silver,rim);
                d.DrawEllipse(gold,hair,new Point(0,-26),40,40);
                Move(0,-26);d.PushTransform(new ScaleTransform(.75,.75));Zed(ink);d.Pop();d.Pop();
                for(int j=-5;j<=5;j++) d.DrawLine(hair,new Point(j*10-3,33),new Point(j*10+3,33));
                d.DrawRoundedRectangle(ink,null,new Rect(-39,49,78,6),3,3);
                d.Pop(); d.Pop();
                break;
            case "Restore":
                Move(138,98); Tilt(-9);
                const string disk = "M-68 -77 H51 L76 -52 V67 Q76 77 66 77 H-68 Q-78 77 -78 67 V-67 Q-78 -77 -68 -77Z";
                Move(7,5); Shape(disk,dark,hair); d.Pop();
                Shape(disk,gold,rim);
                Shape("M-53 -77 H45 V-31 Q45 -25 39 -25 H-47 Q-53 -25 -53 -31Z",ink,hair);
                Shape("M-37 -77 H44 V-31 Q44 -26 39 -26 H-32 Q-37 -26 -37 -31Z",silver,hair);
                d.DrawRoundedRectangle(ink,null,new Rect(16,-71,14,39),2,2);
                Shape("M-57 77 V0 Q-57 -10 -47 -10 H46 Q56 -10 56 0 V77Z",silver,hair);
                for(int i=0;i<6;i++) d.DrawLine(hair,new Point(-47,6+i*11),new Point(47,6+i*11));
                d.DrawRectangle(dark,hair,new Rect(-57,63,113,14));
                Move(-16,28); d.PushTransform(new ScaleTransform(.65,.65)); Zed(ink); d.Pop(); d.Pop();
                d.Pop(); d.Pop();
                d.DrawEllipse(shade,null,new Point(213,146),45,45);
                d.DrawEllipse(ink,rim,new Point(214,141),44,44);
                var returnArrow = new Pen(gold,6) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                Shape("M195 134 A21 21 0 1 1 195 152 M194 120 V135 H209",null,returnArrow);
                break;
            case "Shield":
                Move(147,100); Tilt(-9);
                for (int i=10;i>=0;i--)
                {
                    Move(i,0);
                    Shape("M0 -87 Q40 -63 76 -61 V-2 Q72 55 0 87 Q-72 55 -76 -2 V-61 Q-40 -63 0 -87Z", i==0?gold:dark,i==0?rim:hair);
                    d.Pop();
                }
                Shape("M0 -87 V87 Q-72 55 -76 -2 V-61 Q-40 -63 0 -87Z",Finish.Etch);
                Shape("M-19 -8 V-18 A19 19 0 0 1 19 -18 V-8",null,new Pen(ink,8));
                d.DrawRoundedRectangle(ink,null,new Rect(-30,-10,60,42),8,8);
                d.DrawEllipse(gold,null,new Point(0,8),6,6);
                d.DrawRectangle(gold,null,new Rect(-2,9,4,13));
                d.Pop();d.Pop();
                break;
            case "Art":
                for (int i=-1; i<=1; i++)
                {
                    Move(150+i*47,91+Math.Abs(i)*14);
                    Tilt(i*11);
                    d.DrawRoundedRectangle(i==1?gold:i==0?silver:dark,rim,new Rect(-67,-70,134,140),22,22);
                    if (i==1)
                    {
                        Shape("M-36 27 V-8 H-30 V-20 H-23 V-29 H-11 V-36 H11 V-29 H23 V-20 H30 V-8 H36 V36 H25 V27 H13 V36 H-1 V27 H-14 V36 H-25 V27Z",ink);
                        Shape("M-19 -10 L-10 -2 -19 6 M-4 6 H13",null,new Pen(gold,5));
                    }
                    d.Pop();d.Pop();
                }
                break;
        }
    }
}

public sealed class Halo : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction),typeof(double),typeof(Halo),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty,value); }
    protected override void OnRender(DrawingContext dc)
    {
        double side = Math.Min(ActualWidth,ActualHeight);
        if (side < 32) return;
        var on = new Pen(Finish.Gold,2.5);
        var off = new Pen(Finish.Line,2.4);
        double r=side/2-2;
        for (int n=0; n<60;n++)
        {
            double a = Math.PI*(.75+1.5*n/59);
            Point At(double radius)=>new(ActualWidth/2+Math.Cos(a)*radius,ActualHeight/2+Math.Sin(a)*radius);
            dc.DrawLine(n+1<=60*Fraction?on:off,At(r-12),At(r));
        }
    }
}
