using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Sora {
 internal sealed partial class Studio {
    enum Page { Compose, Resources, Mcp }
    Page? active;
    Action confirmed;
    IInputElement previousFocus;

    void SetupShell(){
        new WindowFrame(w);
        B("CloseWindow").MouseEnter+=delegate{B("CloseWindow").Background=Ink("#AC3E58");};
        B("CloseWindow").MouseLeave+=delegate{B("CloseWindow").Background=Brushes.Transparent;};
        Motion.Attach(w);
        DrawSoundLines();
        w.Loaded+=delegate{PositionMarker(false);};
        C<Border>("Editor").SizeChanged+=delegate{
            L("ModelTitle").Visibility=C<Border>("Editor").ActualWidth<563?Visibility.Collapsed:Visibility.Visible;
        };
        Bind("Dismiss",()=>Answer(false));Bind("Accept",()=>Answer(true));
        Bind("Fold",()=>Sidebar(!collapsed));
        Bind("Compose",()=>Navigate(Page.Compose));Bind("Manage",()=>Navigate(Page.Resources));
        Bind("Mcp",()=>Navigate(Page.Mcp));
        ConfigureMcp();
        Sidebar(false);
        Navigate(Page.Compose);
    }

    void DrawSoundLines(){
        // The lower end of the rail is free space. Fade the artwork out as it collapses.
        var holder=C<Canvas>("SoundLines");
        var waves=new Canvas{Width=134,Height=130};
        holder.Children.Add(waves);
        var ink=new LinearGradientBrush();
        ink.StartPoint=new Point(0,0.5);ink.EndPoint=new Point(1,0.5);
        ink.GradientStops.Add(new GradientStop(Color.FromArgb(0,123,110,225),0));
        ink.GradientStops.Add(new GradientStop(Color.FromArgb(195,154,144,255),.34));
        ink.GradientStops.Add(new GradientStop(Color.FromArgb(160,88,190,227),.68));
        ink.GradientStops.Add(new GradientStop(Color.FromArgb(0,107,220,216),1));
        ink.Freeze();
        for(int i=0;i<16;i++){
            var line=new StreamGeometry();
            using(var pen=line.Open()){
                pen.BeginFigure(new Point(0,86-i*2.4),false,false);
                pen.BezierTo(new Point(46,98-i*11),new Point(73,-20+i*12),new Point(134,55+i*2),true,false);
            }
            line.Freeze();
            waves.Children.Add(new System.Windows.Shapes.Path{Data=line,Stroke=ink,StrokeThickness=.82});
        }
    }
    void PositionMarker(bool animate){
        var marker=C<Border>("Marker");
        var button=B(active==Page.Compose?"Compose":active==Page.Resources?"Manage":"Mcp");
        double top=VisualTreeHelper.GetOffset(button).Y;
        var offset=marker.RenderTransform as TranslateTransform;
        if(offset==null)marker.RenderTransform=offset=new TranslateTransform();
        double from=offset.Y;
        offset.Y=top;
        if(animate)Motion.To(offset,TranslateTransform.YProperty,from,top,218);
    }
    void Sidebar(bool fold){
        collapsed=fold;
        var panel=C<StackPanel>("Nav");
        double from=panel.ActualWidth;
        panel.BeginAnimation(FrameworkElement.WidthProperty,null);
        panel.Width=fold?46:134;
        if(from>0)Motion.To(panel,FrameworkElement.WidthProperty,from,panel.Width,210);
        var art=C<Canvas>("SoundLines");
        double opacity=art.Opacity;
        art.Opacity=fold?0:.75;
        Motion.To(art,UIElement.OpacityProperty,opacity,art.Opacity,160);
        L("FoldText").Text=fold?"展开导航":"收起导航";
        B("Fold").ToolTip=L("FoldText").Text+"  ·  Ctrl+B";
        AutomationProperties.SetName(B("Fold"),L("FoldText").Text);
    }
    void Navigate(Page page){
        if(active==page)return;
        bool animate=active.HasValue;
        active=page;
        if(animate)PositionMarker(true);
        SelectPage("Compose","Editor",page==Page.Compose,animate);
        SelectPage("Manage","Manager",page==Page.Resources,animate);
        SelectPage("Mcp","McpPage",page==Page.Mcp,animate);
    }
    void SelectPage(string button,string content,bool selected,bool animate){
        var section=C<Border>(content);
        section.Visibility=selected?Visibility.Visible:Visibility.Collapsed;
        var b=B(button);
        b.Foreground=Ink(selected?"#E6DFFF":"#B6BED8");
        b.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
        if(selected&&animate)Motion.Reveal((FrameworkElement)section.Child);
    }
    void Shortcut(object sender,KeyEventArgs e){
        if(confirmed!=null){
            if(e.Key==Key.Escape){Answer(false);e.Handled=true;}
            return;
        }
        var mods=Keyboard.Modifiers;
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        string command=null;
        if(mods==ModifierKeys.Alt){
            if(key==Key.D1)command="Compose";
            if(key==Key.D2)command="Manage";
            if(key==Key.D3)command="Mcp";
        }else if(mods==ModifierKeys.Control){
            if(key==Key.B)command="Fold";
            if(key==Key.Enter&&active==Page.Compose)command="Generate";
        }else if(mods==ModifierKeys.None&&List.IsKeyboardFocusWithin&&key==Key.Enter)command="Listen";
        if(command==null)return;
        e.Handled=true;
        var target=B(command);
        if(!e.IsRepeat&&target.IsEnabled)target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    void ResetDraft(){
        Action clear=()=>Apply(new Map{{"duration",30}});
        if(T("Lyrics").Text.Length==0&&T("Caption").Text.Length==0)clear();
        else Ask("新建草稿？","当前的曲风、歌词和生成参数将被清空。已保存的作品不会受影响。","新建草稿",clear);
    }
    void Ask(string question,string detail,string action,Action next){
        if(confirmed!=null)return;
        confirmed=next;
        previousFocus=Keyboard.FocusedElement;
        L("Question").Text=question;
        L("Detail").Text=detail;
        B("Accept").Content=action;
        C<Grid>("Workspace").IsEnabled=false;
        var layer=C<Border>("ConfirmLayer");
        layer.Visibility=Visibility.Visible;
        B("Dismiss").Focus();
        Motion.Reveal((FrameworkElement)layer.Child);
    }
    void Answer(bool accept){
        var next=confirmed;
        confirmed=null;
        C<Border>("ConfirmLayer").Visibility=Visibility.Collapsed;
        C<Grid>("Workspace").IsEnabled=true;
        if(previousFocus!=null)Keyboard.Focus(previousFocus);
        previousFocus=null;
        if(accept&&next!=null)next();
    }
 }
}
