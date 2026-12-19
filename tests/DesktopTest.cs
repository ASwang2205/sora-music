using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

// Exercise the compiled application with a local fixture. No ACE calls or draft writes.
class DesktopTest {
    const BindingFlags Members = BindingFlags.NonPublic | BindingFlags.Instance;
    [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr hwnd,IntPtr region);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int x,int y,int w,int h);
    [DllImport("gdi32.dll")] static extern bool PtInRegion(IntPtr region,int x,int y);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr region);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
    static Window window;
    static int Hit(double x,double y){
        var p=window.PointToScreen(new Point(x,y));
        var packed=((int)p.Y<<16)|((int)p.X&0xffff);
        return SendMessage(new WindowInteropHelper(window).Handle,0x84,IntPtr.Zero,new IntPtr(packed)).ToInt32();
    }
    static void EdgePixels(double scale){
        var frame=Item("Frame");
        int size=(int)(40*scale);
        var bmp=new RenderTargetBitmap((int)Math.Round(frame.ActualWidth*scale),(int)Math.Round(frame.ActualHeight*scale),scale*96,scale*96,PixelFormats.Pbgra32);
        bmp.Render(frame);
        foreach(bool right in new[]{false,true})foreach(bool bottom in new[]{false,true}){
            var block=new byte[size*size*4];
            bmp.CopyPixels(new Int32Rect(right?bmp.PixelWidth-size:0,bottom?bmp.PixelHeight-size:0,size,size),block,4*size,0);
            int partial=0;
            for(int y=0;y<size;y++){
                int previous=0;
                for(int x=0;x<size;x++){
                    int alpha=block[((bottom?size-1-y:y)*size+(right?size-1-x:x))*4+3];
                    if(x==0&&y==0&&alpha!=0)throw new Exception("Opaque corner");
                    if(alpha>0&&alpha<255)partial++;
                    if(alpha+12<previous)throw new Exception("Gap along outline");
                    previous=alpha;
                }
            }
            if(partial<size/3)throw new Exception("Hard clipped corner");
        }
        Console.WriteLine("PASS alpha and edge continuity at "+scale*100+"%");
    }
    static void Check(bool ok,string feature){
        if(!ok)throw new Exception(feature);
        Console.WriteLine("PASS "+feature);
    }
    static FrameworkElement Item(string name){return (FrameworkElement)window.FindName(name);}
    static void CheckChrome(){
        var region=CreateRectRgn(0,0,1,1);
        try{
            int kind=GetWindowRgn(new WindowInteropHelper(window).Handle,region);
            Check(window.WindowStyle==WindowStyle.None && window.AllowsTransparency && (kind==0||PtInRegion(region,0,0)),"No hard corner clip");
            EdgePixels(1);EdgePixels(1.25);EdgePixels(1.5);
            Check(Hit(85,29)==2 && Hit(2,100)==10,"Native caption and left resize handle");
            var b=Item("Maximize").TranslatePoint(new Point(14,14),window);
            Check(Hit(b.X,b.Y)==1,"Interactive title buttons");
        }finally{DeleteObject(region);}
    }
    static object studio;
    static void Wait(int ms) {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ms)};
        timer.Tick += delegate {timer.Stop();frame.Continue=false;};
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
    static void Click(string name) {
        var b=(Button)window.FindName(name);
        if(!b.IsEnabled)throw new Exception(name+" disabled");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(260);
    }
    static RenderTargetBitmap Capture(FrameworkElement element,string file) {
        element.UpdateLayout();
        var bmp=new RenderTargetBitmap((int)element.ActualWidth,(int)element.ActualHeight,96,96,PixelFormats.Pbgra32);
        var v=new DrawingVisual();
        using(var dc=v.RenderOpen())dc.DrawRectangle(new VisualBrush(element),null,new Rect(0,0,bmp.Width,bmp.Height));
        bmp.Render(v);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using(var output=File.Create("bin/"+file+".png"))png.Save(output);
        return bmp;
    }
    [STAThread] static int Main() {
        try {
            new Application();
            var type=Assembly.Load("SoraMusic").GetType("Sora.Studio");
            studio=Activator.CreateInstance(type,Members,null,new object[]{true},null);
            window=(Window)type.GetField("w",Members).GetValue(studio);
            // The normal application entry point subscribes to Loaded. Keep it disconnected here.
            window.ShowInTaskbar=false;window.ShowActivated=false;
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=-6000;window.Top=20;
            window.Show();
            Wait(120);
            CheckChrome();
            window.Width=window.MinWidth;window.Height=window.MinHeight;Wait(160);
            CheckChrome();
            Click("Maximize");
            Check(window.WindowState==WindowState.Maximized && ((System.Windows.Shapes.Path)Item("Silhouette")).StrokeThickness==0,"Maximize without outer border");
            Click("Maximize");
            Check(window.WindowState==WindowState.Normal,"Restore window");
            CheckChrome();
            var state=type.GetMethod("ShowState",Members);
            var controls=type.GetMethod("Controls",Members);
            state.Invoke(studio,new object[]{new Map{{"state","offline"}}});
            controls.Invoke(studio,null);
            Check(Item("QuickLoad").IsVisible && !Item("Generate").IsEnabled,"Offline is manual load only");
            Check(Item("Folder").IsEnabled && !Item("ExportMenu").IsEnabled,"Folder accessible without a selection");
            var caption=(TextBox)Item("Caption");
            caption.Text="Test draft";
            Click("Reset");
            Check(Item("ConfirmLayer").IsVisible,"Inline confirmation");
            Click("Dismiss");
            Check(caption.Text=="Test draft","Cancel preserves draft");
            var manage=(Button)Item("Manage");
            manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast){
                Check(manage.RenderTransform.HasAnimatedProperties&&((Border)Item("Manager")).Child.HasAnimatedProperties,"Button and page transitions");
            }
            Wait(280);
            Check(Item("Manager").IsVisible && !Item("Editor").IsVisible,"Resources page");
            Click("Fold");
            Check(Item("Nav").ActualWidth<55 && Item("Manager").TranslatePoint(new Point(),window).X<105,"Collapse navigation");
            Click("Mcp");
            Check(Item("McpPage").IsVisible && Application.Current.Windows.Count==1,"MCP stays in main window");
            Check(((TextBox)Item("Config")).Text.Contains("SoraMusic.Mcp.exe"),"MCP command");
            Capture(Item("Frame"),"test-folded");
            Click("Fold");
            Click("Compose");
            Check(Item("Editor").IsVisible && caption.Text=="Test draft" && Item("Nav").ActualWidth>110,"Return preserves draft");
            foreach(var name in new[]{"Manage","Mcp","Compose","Mcp","Compose"})
                ((Button)Item(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(310);
            Check(Item("Editor").IsVisible && !Item("McpPage").IsVisible && !Item("Manager").IsVisible,"Rapid navigation ends at last page");
            var list=(ListBox)window.FindName("Works");
            list.Items.Add(new ListBoxItem{Content="Test track",Tag=new Map{{"id","fixture1"},{"seconds",20},{"status","complete"}}});
            state.Invoke(studio,new object[]{new Map{{"state","ready"},{"managed",true},{"busy",true}}});
            controls.Invoke(studio,null);
            Check(!Item("Release").IsEnabled,"Unavailable while busy");
            list.SelectedIndex=0;
            Wait(100);
            Click("ExportMenu");
            FrameworkElement menu=null;
            foreach(PresentationSource src in PresentationSource.CurrentSources)
                if(src.RootVisual!=window && src.RootVisual is FrameworkElement)menu=(FrameworkElement)src.RootVisual;
            if(menu==null)throw new Exception("No export menu");
            var bmp=Capture(menu,"test-export");
            var pixels=new byte[bmp.PixelWidth*bmp.PixelHeight*4];
            bmp.CopyPixels(pixels,4*bmp.PixelWidth,0);
            int white=0;
            for(int y=8;y<bmp.PixelHeight-8;y++)for(int x=3;x<30;x++){
                int offset=4*(y*bmp.PixelWidth+x);
                if(pixels[offset]>205&&pixels[offset+1]>205&&pixels[offset+2]>205)white++;
            }
            Console.WriteLine("Bright pixels in export gutter: "+white);
            if(white>350)throw new Exception("White block on left of export menu");
            window.Close();
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
