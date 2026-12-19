using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Sora {
    static class Motion {
        public static bool Enabled { get { return SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast; } }
        public static void Attach(Window window){
            window.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(Click),true);
            window.AddHandler(Mouse.PreviewMouseDownEvent,new MouseButtonEventHandler(Press),true);
            window.AddHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler(Release),true);
        }
        static DoubleAnimation Ease(double from,double to,int ms){
            return new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(ms)){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
            };
        }
        // Set the final value on the property first. A replacement clock starts
        // at the interpolated value and never queues stale completion callbacks.
        public static void To(Animatable target,DependencyProperty property,double from,double to,int ms){
            target.BeginAnimation(property,Enabled?Ease(from,to,ms):null);
        }
        public static void To(UIElement target,DependencyProperty property,double from,double to,int ms){
            target.BeginAnimation(property,Enabled?Ease(from,to,ms):null);
        }
        public static void Reveal(FrameworkElement element){
            if(!Enabled)return;
            var move=new TranslateTransform();
            element.RenderTransform=move;
            To(move,TranslateTransform.YProperty,8,0,200);
            To(element,UIElement.OpacityProperty,.18,1,167);
        }
        static void Press(object sender,MouseButtonEventArgs e){
            if(!Enabled||e.ChangedButton!=MouseButton.Left)return;
            var child=e.OriginalSource as Visual;
            while(child!=null && !(child is Button))child=VisualTreeHelper.GetParent(child) as Visual;
            var button=child as Button;
            if(button==null||!button.IsEnabled)return;
            var body=button.Template.FindName("Body",button) as FrameworkElement;
            if(body==null)return;
            var scale=new ScaleTransform();
            body.RenderTransformOrigin=new Point(.5,.5);
            body.RenderTransform=scale;
            // Scale the visible face only, leaving the button's hit area stable.
            scale.ScaleX=Ratio(button);scale.ScaleY=.945;
            To(scale,ScaleTransform.ScaleXProperty,1,scale.ScaleX,80);
            To(scale,ScaleTransform.ScaleYProperty,1,scale.ScaleY,80);
        }
        static double Ratio(Button button){return 1-Math.Min(.055,5/Math.Max(1,button.ActualWidth));}
        static void Release(object sender,MouseEventArgs e){
            var button=e.OriginalSource as Button;
            if(button==null||button.Template==null)return;
            var body=button.Template.FindName("Body",button) as FrameworkElement;
            if(body!=null)body.RenderTransform=Transform.Identity;
        }
        static void Click(object sender,RoutedEventArgs e){
            if(!Enabled)return;
            var toggle=e.OriginalSource as CheckBox;
            if(toggle!=null){
                var dot=toggle.Template.FindName("Dot",toggle) as UIElement;
                if(dot==null)return;
                var move=new TranslateTransform();
                dot.RenderTransform=move;
                To(move,TranslateTransform.XProperty,toggle.IsChecked==true?-13:13,0,167);
                return;
            }
            var button=e.OriginalSource as Button;
            if(button==null)return;
            var scale=new ScaleTransform();
            button.RenderTransformOrigin=new Point(.5,.5);
            button.RenderTransform=scale;
            // A wide action should move only a few pixels at its outer edges.
            To(scale,ScaleTransform.ScaleXProperty,Ratio(button),1,180);
            To(scale,ScaleTransform.ScaleYProperty,.945,1,180);
        }
    }
}
