using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Sora {
 internal sealed class Studio {
    readonly Music api=new Music();
    readonly Telemetry metrics=new Telemetry();
    readonly AudioStrip player=new AudioStrip();
    readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
    readonly string draft=Path.Combine(Music.Home,"Data","draft.json");
    readonly Window w;
    readonly bool preview;
    readonly Dictionary<string,string> previews=new Dictionary<string,string>();
    const string Rock="Japanese emotional rock ballad, 148 BPM, F# minor. Clean guitar arpeggios, melodic bass and intimate piano. A restrained verse builds into a soaring chorus with double-tracked guitars and driving acoustic drums.";
    const string Vocal="Japanese Vocaloid rock, 148 BPM, F# minor. A crystalline synthetic female voice, precise Japanese articulation, bittersweet summer nostalgia. Quiet piano verses, an explosive guitar chorus, melodic octave riffs and layered vocal harmonies.";
    const string Piano="Solo felt piano, 78 BPM, D major. A simple four-bar motif, gentle left hand, expressive rubato and a clear, intimate room sound.";
    string job, service, lastSet, partsKey;
    bool updating, working, exporting, online, ready, managed, exiting;
    int ticks;
    [STAThread] static int Main(string[] args) {
        try {
            var app=new Application();var studio=new Studio(Array.IndexOf(args,"--preview")>=0);
            return app.Run(studio.w);
        }catch(Exception e){File.WriteAllText(Path.Combine(Music.Home,"startup-error.log"),e.ToString());return 1;}
    }
    T C<T>(string name) where T:FrameworkElement {return (T)w.FindName(name);}
    Button B(string name){return C<Button>(name);}
    TextBlock L(string name){return C<TextBlock>(name);}
    TextBox T(string name){return C<TextBox>(name);}
    bool Check(string name){return C<CheckBox>(name).IsChecked==true;}
    ListBox List {get{return C<ListBox>("Works");}}
    Map Song {get{return List.SelectedItem==null?null:(Map)((ListBoxItem)List.SelectedItem).Tag;}}
    static string S(Map m,string key) {object v;return m!=null&&m.TryGetValue(key,out v)?Convert.ToString(v):"";}
    static double N(Map m,string key){double v;return Double.TryParse(S(m,key),out v)?v:0;}
    static bool Yes(Map m,string key){return S(m,key)=="True";}
    static Brush Ink(string color){return (Brush)new BrushConverter().ConvertFromString(color);}
    void Msg(string text,bool error=false){var block=L("Message");block.Text=text;block.ToolTip=text;block.Foreground=Ink(error?"#FFA99D":"#B3BBD1");}
    void Bind(string name,Action run){B(name).Click+=delegate{try{run();}catch(Exception e){Msg(e.Message,true);}};}
    Task<Map> Send(string op,Map args=null){return Task.Run(()=>api.Invoke(op,args??new Map()));}
    Studio(bool smoke){
        preview=smoke;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))w=(Window)XamlReader.Load(stream);
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("sora.png")){
            var logo=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            logo.Freeze();w.Icon=logo;C<Image>("BrandIcon").Source=logo;
        }
        C<Border>("Player").Child=player;
        C<Border>("ResourcesHost").Child=metrics;
        w.Height=Math.Min(w.Height,SystemParameters.WorkArea.Height);
        w.Width=Math.Min(w.Width,SystemParameters.WorkArea.Width);
        T("Lyrics").TextChanged+=delegate{UpdateWords();};
        T("Caption").TextChanged+=delegate{HighlightPreset();};
        foreach(string section in new[]{"Verse","Chorus","Bridge"})Bind(section,()=>InsertSection(section));
        C<CheckBox>("Instrumental").Click+=delegate{EnableLyrics();};
        Bind("Vocal",()=>Preset(Vocal,false));Bind("Rock",()=>Preset(Rock,false));Bind("Piano",()=>Preset(Piano,true));
        Bind("Reset",()=>{if(String.IsNullOrEmpty(T("Lyrics").Text)&&String.IsNullOrEmpty(T("Caption").Text)||MessageBox.Show(w,"新建草稿会清空当前曲风和歌词，继续吗？","新建草稿",MessageBoxButton.OKCancel)==MessageBoxResult.OK)Apply(new Map{{"duration",30}});});
        Bind("Generate",Generate);Bind("Cancel",Cancel);Bind("Refresh",Refresh);
        Bind("Power",()=>Power(false));Bind("Listen",()=>Export("wav",true));Bind("Reuse",Reuse);
        Bind("ExportMenu",OpenExportMenu);
        Bind("Mcp",McpDialog);Bind("Folder",()=>{Directory.CreateDirectory(Music.Exports);Process.Start("explorer.exe","\""+Music.Exports+"\"");});
        List.SelectionChanged+=delegate{Controls();};List.MouseDoubleClick+=delegate{if(B("Listen").IsEnabled)Export("wav",true);};
        w.PreviewKeyDown+=(o,e)=>{if(e.Key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;if(B("Generate").IsEnabled)Generate();}};
        w.Closed+=delegate{exiting=true;timer.Stop();player.Dispose();if(!preview)SaveDraft();};
        timer.Tick+=async delegate{await Poll(false);};
        w.Loaded+=async delegate{
            var sample=metrics.Update();Controls();Preset(Vocal,false);
            try {if(File.Exists(draft))Apply(new JavaScriptSerializer().Deserialize<Map>(File.ReadAllText(draft)));}catch(Exception ex){Msg(ex.Message,true);}
            await Poll(true);
            if(preview){await sample;await Snapshot();return;}
            metrics.Start();
            if(service=="offline")Power(true);
            timer.Start();
        };
    }
    void UpdateWords(){
        bool instrumental=Check("Instrumental");int length=T("Lyrics").Text.Length;
        L("LyricHint").Visibility=length==0?Visibility.Visible:Visibility.Collapsed;
        L("LyricCount").Text=instrumental?"纯音乐模式 · 已保留歌词，不参与生成":length+" 字";
        C<StackPanel>("Tags").Visibility=instrumental?Visibility.Collapsed:Visibility.Visible;
        ((RowDefinition)w.FindName("LyricsHeight")).Height=new GridLength(instrumental?0:1.5,GridUnitType.Star);
    }
    void InsertSection(string tag){
        var box=T("Lyrics");int pos=box.SelectionStart;
        var prefix=pos>0&&box.Text[pos-1]!='\n'?"\r\n":"";
        var section=prefix+"["+tag+"]\r\n";
        box.Select(pos,0);box.SelectedText=section;box.CaretIndex=pos+section.Length;box.Focus();
    }
    void HighlightPreset(){
        var selected=T("Caption").Text;
        foreach(var name in new[]{"Vocal","Rock","Piano"}){
            bool active=selected==(name=="Rock"?Rock:name=="Vocal"?Vocal:Piano);
            B(name).Background=Ink(active?"#413B68":"#292D40");B(name).Foreground=Ink(active?"#DED6FF":"#BAC4DA");
        }
    }
    void EnableLyrics(){T("Lyrics").IsEnabled=!Check("Instrumental");UpdateWords();}
    void OpenExportMenu(){
        var menu=new ContextMenu{PlacementTarget=B("ExportMenu"),Placement=System.Windows.Controls.Primitives.PlacementMode.Top,Background=Ink("#222637"),BorderBrush=Ink("#414961"),Padding=new Thickness(4)};
        var id=S(Song,"id");
        foreach(string f in new[]{"wav","flac","mp3","abc"}){
            string label=f=="wav"?"WAV   ·   波形音频":f=="flac"?"FLAC  ·   无损压缩":f=="mp3"?"MP3   ·   便携音频":"ABC   ·   文本乐谱";
            var item=new MenuItem{Header=label,Foreground=Ink("#F0F2FD"),FontSize=14,Padding=new Thickness(12,8,12,8),IsEnabled=f=="abc"||N(Song,"seconds")>0};
            item.Template=(ControlTemplate)w.Resources["FormatItem"];
            item.Click+=delegate{if(S(Song,"id")==id)Export(f,false);else Msg("作品选择已改变，请重新选择导出格式。",true);};menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }
    void Preset(string caption,bool instr){T("Caption").Text=caption;C<CheckBox>("Instrumental").IsChecked=instr;EnableLyrics();}
    void Apply(Map m){Preset(S(m,"caption"),Yes(m,"instrumental"));T("Lyrics").Text=S(m,"lyrics");T("Seed").Text=S(m,"seed");T("Duration").Text=N(m,"duration")>=5?Math.Round(N(m,"duration")).ToString():"30";C<CheckBox>("Score").IsChecked=Yes(m,"abc");}
    Map Draft(){return new Map{{"caption",T("Caption").Text},{"lyrics",T("Lyrics").Text},{"seed",T("Seed").Text},{"duration",T("Duration").Text},{"instrumental",Check("Instrumental")},{"abc",Check("Score")}};}
    void SaveDraft(){try{Directory.CreateDirectory(Path.GetDirectoryName(draft));File.WriteAllText(draft,new JavaScriptSerializer().Serialize(Draft()));}catch(Exception e){Msg("草稿保存失败："+e.Message,true);}}
    void Controls(){
        B("Power").Content=service=="cold"?"加载模型":service=="offline"?"启动服务":managed?"关闭服务":"外部服务";
        B("Power").IsEnabled=!working&&(service=="offline"||service=="cold"||managed&&online&&service!="warming"&&job==null);
        B("Generate").IsEnabled=ready&&!working&&job==null;
        B("Cancel").IsEnabled=online&&!working&&job!=null;
        B("Reuse").IsEnabled=online&&Song!=null;
        B("Cancel").Visibility=job==null?Visibility.Collapsed:Visibility.Visible;
        B("Generate").Content=job==null?"开始生成    ·    Ctrl + Enter":"正在生成…";
        B("Listen").IsEnabled=online&&!exporting&&Song!=null&&N(Song,"seconds")>0;
        B("ExportMenu").IsEnabled=online&&!exporting&&Song!=null&&(S(Song,"status")=="complete"||N(Song,"seconds")>0);
        B("ExportMenu").Content=exporting?"处理中…":"导出  ▾";
        C<ProgressBar>("Progress").Visibility=job==null?Visibility.Hidden:Visibility.Visible;
    }
    async void Power(bool auto){
        bool stop=service!="offline"&&service!="cold";
        if(stop&&(auto||MessageBox.Show(w,"关闭空の音启动的本机服务？其他客户端也会断开。","释放模型",MessageBoxButton.OKCancel)!=MessageBoxResult.OK))return;
        working=true;Controls();
        try{var data=await Send(stop?"stop":"start");Msg(stop?"服务正在退出…":"已请求启动，模型预热可能需要约一分钟。");service=S(data,"state");}
        catch(Exception e){Msg(e.Message,true);}finally{working=false;Controls();}
    }
    static string StateName(string state){switch(state){case "ready":return "就绪";case "cold":return "未加载";case "starting":return "启动中";case "warming":return "加载中";case "offline":return "离线";case "complete":return "已完成";case "stopped":return "已停止";case "paused":return "已暂停";case "failed":return "失败";case "queued":return "排队中";case "generating":case "running":return "生成中";case "loaded":return "已加载";case "loading":return "加载中";case "missing":return "未检测到";default:return state;}}
    void ShowState(Map m){
        service=S(m,"state");managed=Yes(m,"managed");ready=service=="ready";online=ready||service=="warming"||service=="cold"||service=="failed";
        L("Status").Text="●   ACE  ·  "+(ready?(Yes(m,"busy")?"运行中":"在线空闲"):StateName(service));L("Status").Foreground=Ink(ready?"#70E0C0":"#FFC888");
        string count=S(m,"loaded_models");L("Loaded").Text=count==""?"—":count;
        L("Active").Text=S(m,"generating");L("Waiting").Text=S(m,"waiting");
        L("Device").Text=online?S(m,"audio_device")+"   /   "+(managed?"本程序管理":"已连接外部服务")+"   ·   每 3 秒刷新":"本机服务  ·  "+StateName(service);
        string key=new JavaScriptSerializer().Serialize(m.ContainsKey("components")?m["components"]:null)+service;
        if(key==partsKey)return;partsKey=key;
        var panel=C<StackPanel>("Components");panel.Children.Clear();
        if(m.ContainsKey("components"))foreach(Map item in (IEnumerable)m["components"]){
            var k=S(item,"key");var state=S(item,"status");
            string label=k=="lm"?"语言模型  × 1":k=="audio"?"DiT + 解码器  × 2":k=="vocab"?"分词器 · 辅助":S(item,"name");
            var row=new DockPanel{Height=26,ToolTip=S(item,"name")+"  ·  "+S(item,"backend")};
            var right=new TextBlock{Text=(N(item,"pid")>0?"PID "+S(item,"pid")+"   ":"")+StateName(state),Foreground=Ink(state=="loaded"?"#70E0C0":"#FFBD96"),VerticalAlignment=VerticalAlignment.Center,FontSize=12};
            DockPanel.SetDock(right,Dock.Right);row.Children.Add(right);
            row.Children.Add(new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,FontSize=13});panel.Children.Add(row);
        }
        if(panel.Children.Count==0)panel.Children.Add(new TextBlock{Text=online?"暂无组件报告":"等待本机服务连接",Foreground=Ink("#A3ACC3"),Margin=new Thickness(0,12,0,0)});
    }
    async Task Poll(bool first){
        if(updating||exiting)return;updating=true;
        bool received=false;
        try {
            bool previous=online;var result=await Task.Run(()=>api.Status(false));ShowState(result);received=true;Controls();
            if(first||previous!=online)Msg(online?"选择作品试听、复用参数或导出。生成期间可继续编辑草稿。":"等待本机后端…");
            bool force=false;
            if(online&&job!=null){
                string id=job;var data=await Send("get",new Map{{"id",id}});string state=S(data,"status");
                var progress=C<ProgressBar>("Progress");double seconds=N(data,"seconds"),duration=N(data,"duration");
                progress.IsIndeterminate=seconds==0||duration<=0;if(duration>0)progress.Value=Math.Min(100,seconds*100/duration);
                Msg(String.Format("{0}  ·  {1:0.0} 秒音频  /  目标 {2:0} 秒",StateName(state),seconds,duration));
                if(state=="complete"||state=="failed"||state=="stopped"||state=="paused"||state=="cancelled"){
                    progress.IsIndeterminate=false;progress.Value=state=="complete"?100:0;
                    job=null;force=true;Msg("任务"+StateName(state)+"  "+S(data,"error"),state=="failed");
                }
            }
            if(online&&(first||!previous||force||++ticks%3==0))await Library(force);
        }catch(Exception e){if(!received)ShowState(new Map{{"state","offline"}});Msg(e.Message,true);}
        finally{updating=false;Controls();}
    }
    async void Refresh(){try{await Library(false);}catch(Exception e){Msg(e.Message,true);}}
    async Task Library(bool selectNewest){
        var data=await Send("list",new Map{{"limit",60}});var signature=new JavaScriptSerializer().Serialize(data);
        if(signature==lastSet&&!selectNewest)return;lastSet=signature;
        string id=S(Song,"id");List.Items.Clear();
        foreach(Map m in (IEnumerable)data["sessions"]){
            string title=S(m,"title");if(String.IsNullOrWhiteSpace(title))title=S(m,"caption");if(String.IsNullOrWhiteSpace(title))title="未命名作品";
            var item=new ListBoxItem{Tag=m,ToolTip=title};var stack=new StackPanel();
            stack.Children.Add(new TextBlock{Text=title,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=14});
            var time=TimeSpan.FromSeconds(N(m,"seconds"));
            stack.Children.Add(new TextBlock{Text=time.ToString(@"mm\:ss")+"    ·    "+StateName(S(m,"status"))+"    ·    "+S(m,"id").Substring(0,8),Foreground=Ink("#A5AEC8"),FontSize=12,Margin=new Thickness(0,4,0,0)});
            item.Content=stack;List.Items.Add(item);if(!selectNewest&&S(m,"id")==id)List.SelectedItem=item;
        }
        L("LibraryTitle").Text="作品库   "+List.Items.Count+(Yes(data,"more")?"+":"");
        L("Empty").Visibility=List.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        if(List.SelectedIndex<0&&List.Items.Count>0)List.SelectedIndex=0;Controls();
    }
    async void Generate(){
        if(working||!ready||job!=null)return;working=true;Controls();
        try{
            int duration,seed;var data=Draft();
            if(!Int32.TryParse(T("Duration").Text,out duration)||duration<5||duration>600)throw new ArgumentException("时长请输入 5 到 600 的整数。");
            data["duration"]=duration;
            if(String.IsNullOrWhiteSpace(T("Seed").Text))data.Remove("seed");else if(Int32.TryParse(T("Seed").Text,out seed)&&seed>=0)data["seed"]=seed;else throw new ArgumentException("随机种子请输入 0 到 2147483647 的整数或留空。");
            if(Check("Instrumental"))data.Remove("lyrics");SaveDraft();Msg("提交中…");
            job=(string)(await Send("generate",data))["id"];C<ProgressBar>("Progress").IsIndeterminate=true;Msg("已提交任务  ·  "+job.Substring(0,8));
        } catch(Exception e){Msg(e.Message,true);}finally{working=false;Controls();}
    }
    async void Cancel(){if(job==null)return;working=true;Controls();try{await Send("cancel",new Map{{"id",job}});Msg("已请求停止，正在确认结果…");}catch(Exception e){Msg(e.Message,true);}finally{working=false;Controls();}}
    async void Reuse(){try{var result=await Send("get",new Map{{"id",S(Song,"id")}});Apply(result);Msg("已载入所选作品参数。");}catch(Exception e){Msg(e.Message,true);}}
    async void Export(string format,bool play){
        if(exporting||Song==null)return;exporting=true;Controls();
        try {
            var id=S(Song,"id");var title=S(Song,"title");string path;
            if(!play||!previews.TryGetValue(id,out path)||!File.Exists(path)){
                Msg("正在导出 "+format.ToUpperInvariant()+"…");
                path=(string)(await Send("export",new Map{{"id",id},{"format",format}}))["path"];
                if(format=="wav")previews[id]=path;
            }
            if(play&&!exiting)player.LoadTrack(path,title,true);Msg("已保存  ·  "+path);
        }catch(Exception e){Msg(e.Message,true);}finally{exporting=false;Controls();}
    }
    void McpDialog(){
        var path=Path.Combine(Music.Home,"SoraMusic.Mcp.exe");
        var json="{\n  \"mcpServers\": {\n    \"sora-music\": {\n      \"command\": "+new JavaScriptSerializer().Serialize(path)+",\n      \"args\": []\n    }\n  }\n}";
        var dialog=new Window{Owner=w,Title="MCP  ·  本机接入",Width=620,Height=395,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=w.Background,Foreground=w.Foreground,FontFamily=w.FontFamily};
        var stack=new StackPanel{Margin=new Thickness(24)};dialog.Content=stack;stack.Children.Add(new TextBlock{Text="标准输入输出  /  stdio",FontSize=20});
        stack.Children.Add(new TextBlock{Text="将下方条目合并到 MCP 客户端，保存后重新连接。无需打开桌面窗口。\n支持查询模型、启动、生成、作品列表、任务查询、取消、导出和关闭。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,15),FontSize=14});
        stack.Children.Add(new TextBox{IsReadOnly=true,Text=json,Padding=new Thickness(10),FontSize=14,Background=Ink("#1A1D2B"),Foreground=Ink("#70E0C0"),FontFamily=new FontFamily("Consolas"),HorizontalScrollBarVisibility=ScrollBarVisibility.Auto});
        var copy=new Button{Content="复制 MCP 配置",Height=38,Margin=new Thickness(0,12,0,0)};copy.Click+=delegate{try{Clipboard.SetText(json);copy.Content="已复制";}catch(Exception){copy.Content="剪贴板忙，请选中文字复制";}};stack.Children.Add(copy);dialog.ShowDialog();
    }
    async Task Snapshot(){
        try{
            bool compact=Array.IndexOf(Environment.GetCommandLineArgs(),"--compact")>=0;
            if(compact){w.Width=w.MinWidth;w.Height=w.MinHeight;}
            await Task.Delay(350);w.UpdateLayout();
            var root=(FrameworkElement)w.Content;
            var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);bmp.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));using(var f=File.Create(Path.Combine(Music.Home,compact?"preview-small.png":"preview.png")))png.Save(f);
            if(!online||L("Loaded").Text=="—"||!ready||List.Items.Count==0)Application.Current.Shutdown(2);else w.Close();
        }catch(Exception e){File.WriteAllText(Path.Combine(Music.Home,"preview-error.log"),e.ToString());Application.Current.Shutdown(1);}
    }
 }
}
