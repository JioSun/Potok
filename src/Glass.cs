using System;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Potok {
internal sealed partial class App {
    readonly TranslateTransform thumb=new TranslateTransform(),skyShift=new TranslateTransform();
    readonly ImageBrush[] glass={new ImageBrush(),new ImageBrush()};
    readonly RadialGradientBrush[] shines=new RadialGradientBrush[3];
    Point target,point;
    bool following,rolling;
    bool Motion {get{return motionEnabled && Get<Grid>("Root").IsEnabled && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;}}
    static RadialGradientBrush Glow(string alpha,double radius) {
        return new RadialGradientBrush(Art.Ink(alpha+"FFFFFF").Color,Color.FromArgb(0,255,255,255)){
            RadiusX=radius,RadiusY=radius,MappingMode=BrushMappingMode.Absolute};
    }
    void InitGlass() {
        WindowChrome.SetWindowChrome(window,new WindowChrome {CaptionHeight=0,GlassFrameThickness=new Thickness(0),ResizeBorderThickness=new Thickness(6),CornerRadius=new CornerRadius(14),UseAeroCaptionButtons=false});
        Btn("CloseWindow").Click+=(s,e)=>window.Close();
        Btn("Minimize").Click+=(s,e)=>window.WindowState=WindowState.Minimized;
        Btn("Maximize").Click+=(s,e)=>Zoom();
        Get<Border>("Drag").MouseLeftButtonDown+=(s,e)=>{
            if(e.ClickCount==2) Zoom();
            else if(e.LeftButton==MouseButtonState.Pressed) window.DragMove();
        };
        window.StateChanged+=(s,e)=>{
            Get<Grid>("Scene").Margin=new Thickness(window.WindowState==WindowState.Maximized?7:0);
            Btn("Maximize").ToolTip=window.WindowState==WindowState.Maximized?"Восстановить":"Развернуть";
        };
        var sky=Get<Border>("Sky");
        sky.Background=new ImageBrush(Art.Wallpaper(false));
        sky.RenderTransform=skyShift;
        var blurred=Art.Wallpaper(true);
        for(int i=0;i<2;i++) {
            glass[i].ImageSource=blurred;
            Get<Border>(i==0?"MainGlass":"QueueGlass").Background=glass[i];
            Get<Border>(i==0?"Shine":"QueueShine").Background=shines[i]=Glow("73",210);
        }
        Get<Border>("Aura").Background=shines[2]=Glow("5A",250);
        var scene=Get<Grid>("Scene");
        scene.SizeChanged+=(s,e)=>{
            bool small=scene.ActualHeight<665;
            bool narrow=scene.ActualWidth<685;
            Get<Grid>("Root").RowDefinitions[0].Height=new GridLength(small?58:80);
            Get<Grid>("Panels").Margin=small?new Thickness(20,0,20,16):new Thickness(36,0,36,30);
            Get<Grid>("Panels").RowDefinitions[1].Height=new GridLength(small?12:18);
            Get<StackPanel>("Form").Margin=small?new Thickness(20,15,20,17):new Thickness(28,25,28,27);
            Get<DockPanel>("Hero").Margin=new Thickness(2,0,0,small?12:21);
            Get<Border>("Logo").Width=Get<Border>("Logo").Height=small?38:49;
            Label("Headline").FontSize=small || narrow?23:30;
            Get<FrameworkElement>("LogGlyph").Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
            Get<Grid>("Options").Margin=new Thickness(0,small?10:19,0,0);
            Get<DockPanel>("Destination").Margin=small?new Thickness(5,7,0,8):new Thickness(5,15,0,16);
            Get<DockPanel>("ListArea").Margin=small?new Thickness(15,6,15,6):new Thickness(23,14,23,14);
            Get<Border>("Entry").Height=small?49:56;
            Btn("Download").Height=small?45:52;
            if(!following) { ResetLight();point=target;PaintGlass(point); }
        };
        Get<Grid>("History").SizeChanged+=(s,e)=>{
            Get<Border>("Tray").Visibility=e.NewSize.Height<176?Visibility.Collapsed:Visibility.Visible;
            Label("EmptyHint").Visibility=e.NewSize.Height<113?Visibility.Collapsed:Visibility.Visible;
        };
        foreach(string name in new[]{"Panel","History","Panels"}) Get<Grid>(name).SizeChanged+=(s,e)=>PaintGlass(point);
        Get<Grid>("Selector").SizeChanged+=(s,e)=>Slide(false);
        Get<Border>("Thumb").RenderTransform=thumb;
        scene.MouseMove+=(s,e)=>{if(Motion){following=true;target=e.GetPosition(scene);StartLight();}};
        scene.MouseLeave+=(s,e)=>{following=false;ResetLight();StartLight();};
        window.Deactivated+=(s,e)=>{following=false;ResetLight();StartLight();};
        window.Closed+=(s,e)=>StopLight();
        window.Loaded+=(s,e)=>PaintGlass(point);
        EventManager.RegisterClassHandler(typeof(Button),FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{
            var b=e.OriginalSource as Button;
            if(b!=null && b.Tag==null) WireButton(b);
        }),true);
    }
    void Zoom(){window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;}
    void ResetLight(){
        var scene=Get<Grid>("Scene");
        target=new Point(scene.ActualWidth*.25,scene.ActualHeight*.13);
        if(!following && !window.IsLoaded) point=target;
    }
    void StartLight() {
        if(rolling || !Motion) return;
        rolling=true; CompositionTarget.Rendering+=MoveLight;
    }
    void StopLight() {CompositionTarget.Rendering-=MoveLight;rolling=false;}
    void MoveLight(object s,EventArgs e) {
        var d=target-point;
        if(d.LengthSquared<.16){point=target;StopLight();}
        else point+=d*.19;
        PaintGlass(point);
    }
    internal void PaintGlass(Point p) {
        var scene=Get<Grid>("Scene");
        double w=scene.ActualWidth,h=scene.ActualHeight;
        if(w<=0 || h<=0) return;
        skyShift.X=(.5-p.X/w)*21;skyShift.Y=(.5-p.Y/h)*18;
        shines[2].GradientOrigin=shines[2].Center=p;
        for(int i=0;i<2;i++) {
            var pane=Get<Border>(i==0?"MainGlass":"QueueGlass");
            if(pane.ActualHeight<=0 || pane.ActualWidth<=0) continue;
            Point pos=pane.TranslatePoint(new Point(),scene);
            shines[i].Center=shines[i].GradientOrigin=new Point(p.X-pos.X,p.Y-pos.Y);
            glass[i].Viewbox=new Rect((pos.X+23-skyShift.X)/(w+36),(pos.Y+22-skyShift.Y)/(h+36),
                Math.Max(1,pane.ActualWidth-10)/(w+36),Math.Max(1,pane.ActualHeight-8)/(h+36));
        }
    }
    static DoubleAnimation Ease(double to,int ms) {
        return new DoubleAnimation(to,TimeSpan.FromMilliseconds(ms)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
    }
    void Slide(bool animate) {
        double width=Get<Grid>("Selector").ActualWidth/2;
        Get<Border>("Thumb").Width=width;
        double x=audio?width:0;
        if(animate && Motion && window.IsLoaded) thumb.BeginAnimation(TranslateTransform.XProperty,Ease(x,250));
        else {thumb.BeginAnimation(TranslateTransform.XProperty,null);thumb.X=x;}
    }
    void WireButton(Button b) {
        if(b.Template==null) return;
        var light=b.Template.FindName("Light",b) as Border;
        if(light==null) return;
        b.Tag="glass";
        var glow=Glow(b.Name=="Download"?"45":"85",b.Name=="Download"?155:80);
        light.Background=glow;
        var scale=new ScaleTransform();
        b.RenderTransformOrigin=new Point(.5,.5);
        b.RenderTransform=scale;
        Action<double,int> animate=(k,t)=>{
            if(!Motion) return;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(k,t));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(k,t));
        };
        b.MouseMove+=(s,e)=>{if(Motion)glow.Center=glow.GradientOrigin=e.GetPosition(light);};
        b.MouseEnter+=(s,e)=>animate(b.ActualWidth>300?1.009:1.04,165);
        b.MouseLeave+=(s,e)=>animate(1,220);
        b.PreviewMouseLeftButtonDown+=(s,e)=>animate(b.ActualWidth>300?.985:.94,75);
        b.PreviewMouseLeftButtonUp+=(s,e)=>animate(1,160);
        b.LostMouseCapture+=(s,e)=>animate(1,145);
    }
}
}
