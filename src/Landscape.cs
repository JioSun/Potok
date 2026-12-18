using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;

namespace Potok {
internal static class Art {
    public static SolidColorBrush Ink(string hex) {
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+hex));
    }
    static LinearGradientBrush Wash(double x,double y,double x2,double y2,params string[] stops) {
        var b=new LinearGradientBrush {StartPoint=new Point(x,y),EndPoint=new Point(x2,y2)};
        for(int i=0;i<stops.Length;i++) b.GradientStops.Add(new GradientStop(Ink(stops[i]).Color,(double)i/(stops.Length-1)));
        return b;
    }
    static void Band(DrawingContext dc,string path,Brush brush,double edge=1) {
        dc.DrawGeometry(brush,edge==0?null:new Pen(Ink("8AFFFFFF"),edge),Geometry.Parse(path));
    }
    // Render once. Each panel samples a translated region of the pre-blurred wallpaper.
    public static BitmapSource Wallpaper(bool blur) {
        var v=new DrawingVisual();
        double scale=blur?.54:1.55;
        using(var dc=v.RenderOpen()) {
            dc.PushTransform(new ScaleTransform(scale,scale));
            dc.DrawRectangle(Wash(.05,.12,.95,.8,"B9ECFF","DFE3FF","FFCDEC","9297FF"),null,new Rect(-120,-120,1150,1100));
            Band(dc,"M-120,-130 H550 C289,68 469,209 137,336 Q0,384 -120,336Z",Wash(.5,0,.7,1,"DDEFFF","83D4FF","2699F9","385EFF"),0);
            Band(dc,"M-120,-120 H174 C-74,182 459,144 381,450 L-120,572Z",Wash(.27,.58,.72,.24,"3071F8","75BBFF","B8F8FF","EEFFFF","53B9F7"),1.4);
            Band(dc,"M-120,235 C186,401 260,48 498,92 C695,136 739,84 775,-120 H1020 V480 L-120,788Z",Wash(.22,.15,.63,.74,"C3EDFF","93C9FF","9D97FF","EB9FFF","FFDFDA"),1);
            Band(dc,"M-140,520 C59,553 193,107 494,127 C720,143 780,11 741,-125 H1030 V278 C879,604 334,679 -140,697 Z",Wash(.3,.4,.06,.02,"244FE8","4975FD","958DFF","FAC4FF","FFF6F4","8C9AFF"),1.3);
            Band(dc,"M220,621 C429,124 593,235 792,-30 L871,-134 1020,-114 V840 Z",Wash(.47,.35,.82,.62,"FCCDF1","9D85FF","514CEB","415BD6","60BDFF"),1);
            Band(dc,"M485,670 C549,283 833,194 904,12 L1015,-52 982,748 Z",Wash(.08,.2,.86,.54,"F5CDFF","F9EFFB","94B5FF","574AF1","292EAB"),1.5);
            Band(dc,"M-124,463 C184,191 277,482 463,523 C752,586 825,307 997,250 V1000 H-124 Z",Wash(.15,.16,.68,.88,"8AF7FF","7CB7FE","6377FC","B79BFF","FFAFE2","FFEEF0"),1.6);
            Band(dc,"M-100,582 C84,293 325,652 576,611 C762,581 798,450 1014,469 V957 H-117Z",Wash(.08,.13,.06,.78,"B5F8FF","75B8FF","5071FB","3956F0","9A8BFF"),1);
            Band(dc,"M-100,865 C195,256 440,988 1009,383 V941 H-100 Z",Wash(.38,.24,.52,.9,"7254E7","9796FF","E9CDFF","FFDEED","ADF3FF","60A5FD"),1.4);
            Band(dc,"M322,959 C528,599 757,806 995,466 L1040,964Z",Wash(.52,.38,.69,.8,"D0FBFF","89D0FF","638DFC","404BE7"),1);
            var light=new RadialGradientBrush(Ink("B6FFFFFF").Color,Colors.Transparent){Center=new Point(.49,.04),GradientOrigin=new Point(.49,.04),RadiusX=.52,RadiusY=.68};
            dc.DrawRectangle(light,null,new Rect(-40,-20,980,930));
            dc.Pop();
        }
        if(blur) v.Effect=new BlurEffect{Radius=14,KernelType=KernelType.Gaussian};
        var bmp=new RenderTargetBitmap((int)(900*scale),(int)(820*scale),96,96,PixelFormats.Pbgra32);
        bmp.Render(v);bmp.Freeze();return bmp;
    }
}
}
