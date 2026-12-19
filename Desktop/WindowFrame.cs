using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Shapes;

namespace Sora {
    // The native frame handles input only. The transparent client draws the sole
    // outer contour, including partial pixel coverage at the corners.
    internal sealed class WindowFrame {
        readonly Window window;
        readonly Path surface;
        readonly Button maximize;

        public WindowFrame(Window host){
            window=host;
            surface=(Path)host.FindName("Silhouette");
            maximize=(Button)host.FindName("Maximize");
            WindowChrome.SetWindowChrome(host,new WindowChrome{
                CaptionHeight=65,CornerRadius=new CornerRadius(0),GlassFrameThickness=new Thickness(0),
                ResizeBorderThickness=new Thickness(6),UseAeroCaptionButtons=false
            });
            WindowChrome.SetIsHitTestVisibleInChrome((StackPanel)host.FindName("SystemButtons"),true);
            var meters=(Border)host.FindName("ResourcesHost");
            WindowChrome.SetIsHitTestVisibleInChrome(meters,true);
            meters.MouseLeftButtonDown+=(s,e)=>{
                if(e.ClickCount==2)ToggleMaximize();
                else if(host.WindowState==WindowState.Normal)host.DragMove();
            };
            ((Button)host.FindName("Minimize")).Click+=delegate{host.WindowState=WindowState.Minimized;};
            maximize.Click+=delegate{ToggleMaximize();};
            ((Button)host.FindName("CloseWindow")).Click+=delegate{host.Close();};
            host.StateChanged+=delegate{UpdateTitle();Draw();};
            host.DpiChanged+=delegate{Draw();};
            host.Loaded+=delegate{Draw();};
            ((Grid)host.FindName("Frame")).SizeChanged+=delegate{Draw();};
        }
        void ToggleMaximize(){
            window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
        }
        void UpdateTitle(){
            bool max=window.WindowState==WindowState.Maximized;
            ((Path)window.FindName("MaxIcon")).Data=Geometry.Parse(max?
                "M4,7 H13 V16 H4 Z M7,7 V4 H16 V13 H13":"M5,5 H15 V15 H5 Z");
            maximize.ToolTip=max?"还原":"最大化";
            AutomationProperties.SetName(maximize,(string)maximize.ToolTip);
        }
        void Draw(){
            var frame=(Grid)window.Content;
            double width=frame.ActualWidth,height=frame.ActualHeight;
            if(width<1||height<1||window.WindowState==WindowState.Minimized)return;
            bool max=window.WindowState==WindowState.Maximized;
            double scale=VisualTreeHelper.GetDpi(surface).DpiScaleX;
            // A single physical pixel centred half a pixel inside the surface.
            double stroke=max?0:1/scale;
            surface.Width=width;
            surface.Height=height;
            surface.StrokeThickness=stroke;
            surface.Data=Outline(width,height,stroke,max?0:31);
        }
        static Geometry Outline(double width,double height,double stroke,double extent){
            double d=stroke/2,x=width-d,y=height-d;
            double r=Math.Min(extent,Math.Min(x-d,y-d)/2);
            var outline=new StreamGeometry();
            using(var c=outline.Open()){
                c.BeginFigure(new Point(d+r,d),true,true);
                Corner(c,new Point(x,d),new Vector(-r,0),new Vector(0,r));
                Corner(c,new Point(x,y),new Vector(0,-r),new Vector(-r,0));
                Corner(c,new Point(d,y),new Vector(r,0),new Vector(0,-r));
                Corner(c,new Point(d,d),new Vector(0,r),new Vector(r,0));
            }
            outline.Freeze();
            return outline;
        }
        // Two mirrored cubics. The tangent is diagonal at the join, with zero
        // curvature where the first three control points meet each straight edge.
        static void Corner(StreamGeometryContext c,Point p,Vector u,Vector v){
            c.LineTo(p+u,true,true);
            if(u.LengthSquared==0)return;
            c.BezierTo(p+.56*u,p+.36*u,p+.18*(u+v),true,true);
            c.BezierTo(p+.36*v,p+.56*v,p+v,true,true);
        }
    }
}
