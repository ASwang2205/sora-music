using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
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
 internal sealed partial class Studio {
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
    bool updating, working, trimming, exporting, online, ready, managed, exiting, collapsed, busyFlag;
    int ticks;
    [STAThread] static int Main(string[] args) {
        try {
            var app=new Application();var studio=new Studio(Array.IndexOf(args,"--preview")>=0);
            studio.w.Loaded+=studio.Start;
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
        SetupShell();
        var aceCredit=(System.Windows.Documents.Hyperlink)w.FindName("AceCredit");
        aceCredit.RequestNavigate+=(sender,e)=>{
            e.Handled=true;
            try{Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});}
            catch(Exception ex){Msg(ex.Message,true);}
        };
        Bind("Reset",ResetDraft);
        Bind("LoadModel",()=>Power(false));Bind("QuickLoad",()=>Power(false));
        Bind("Release",()=>Ask("释放模型与显存？","空闲的 ACE 服务将关闭，其他客户端也会断开。草稿和作品会保留。","释放模型",()=>Power(true)));
        Bind("Trim",TrimMemory);
        Bind("Generate",Generate);Bind("Cancel",Cancel);Bind("Refresh",Refresh);
        Bind("Power",()=>Navigate(Page.Resources));Bind("Listen",()=>Export("wav",true));Bind("Reuse",Reuse);
        Bind("ExportMenu",OpenExportMenu);
        Bind("Folder",()=>{Directory.CreateDirectory(Music.Exports);Process.Start("explorer.exe","\""+Music.Exports+"\"");});
        List.SelectionChanged+=delegate{Controls();};List.MouseDoubleClick+=delegate{if(B("Listen").IsEnabled)Export("wav",true);};
        w.PreviewKeyDown+=Shortcut;
        w.Closed+=delegate{exiting=true;timer.Stop();player.Dispose();if(!preview)SaveDraft();};
        timer.Tick+=async delegate{await Poll(false);};
    }
    async void Start(object sender,RoutedEventArgs argsLoaded){
        w.Loaded-=Start;
        var sample=metrics.Update();Controls();Preset(Vocal,false);
        try {if(File.Exists(draft))Apply(new JavaScriptSerializer().Deserialize<Map>(File.ReadAllText(draft)));}catch(Exception ex){Msg(ex.Message,true);}
        await Poll(true);
        if(preview){
            var args=Environment.GetCommandLineArgs();
            if(Array.IndexOf(args,"--resources")>=0)Navigate(Page.Resources);
            if(Array.IndexOf(args,"--mcp")>=0)Navigate(Page.Mcp);
            if(Array.IndexOf(args,"--fold")>=0)Sidebar(true);
            await sample;await Snapshot();return;}
        metrics.Start();
        timer.Start();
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
        menu.Template=(ControlTemplate)w.Resources["ExportPopup"];
        menu.VerticalOffset=-6;
        menu.Opened+=delegate{Motion.Reveal(menu);};
        var id=S(Song,"id");
        foreach(string f in new[]{"wav","flac","mp3","abc"}){
            string label=f=="wav"?"WAV   ·   波形音频":f=="flac"?"FLAC  ·   无损压缩":f=="mp3"?"MP3   ·   便携音频":"ABC   ·   文本乐谱";
            var item=new MenuItem{Header=label,Foreground=Ink("#F0F2FD"),FontSize=14,Padding=new Thickness(12,8,12,8),IsEnabled=f=="abc"||N(Song,"seconds")>0};
            item.Template=(ControlTemplate)w.Resources["FormatItem"];
            item.Cursor=Cursors.Hand;
            item.Click+=delegate{if(S(Song,"id")==id)Export(f,false);else Msg("作品选择已改变，请重新选择导出格式。",true);};menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }
    void Preset(string caption,bool instr){T("Caption").Text=caption;C<CheckBox>("Instrumental").IsChecked=instr;EnableLyrics();}
    void Apply(Map m){Preset(S(m,"caption"),Yes(m,"instrumental"));T("Lyrics").Text=S(m,"lyrics");T("Seed").Text=S(m,"seed");T("Duration").Text=N(m,"duration")>=5?Math.Round(N(m,"duration")).ToString():"30";C<CheckBox>("Score").IsChecked=Yes(m,"abc");}
    Map Draft(){return new Map{{"caption",T("Caption").Text},{"lyrics",T("Lyrics").Text},{"seed",T("Seed").Text},{"duration",T("Duration").Text},{"instrumental",Check("Instrumental")},{"abc",Check("Score")}};}
    void SaveDraft(){try{Directory.CreateDirectory(Path.GetDirectoryName(draft));File.WriteAllText(draft,new JavaScriptSerializer().Serialize(Draft()));}catch(Exception e){Msg("草稿保存失败："+e.Message,true);}}
    void Controls(){
        B("Power").Content="模型管理";
        B("Refresh").IsEnabled=online;
        B("Power").IsEnabled=true;
        B("LoadModel").IsEnabled=!working&&(service=="offline"||service=="cold");
        bool canLoad=(service=="offline"||service=="cold")&&job==null;
        B("QuickLoad").Visibility=canLoad?Visibility.Visible:Visibility.Collapsed;
        B("QuickLoad").IsEnabled=B("LoadModel").IsEnabled;
        B("Generate").Visibility=canLoad?Visibility.Collapsed:Visibility.Visible;
        B("Release").IsEnabled=!working&&!exporting&&managed&&(ready||service=="failed")&&!busyFlag&&job==null;
        B("Trim").IsEnabled=!working&&!trimming&&job==null;
        L("Info").Foreground=Ink(ready?"#70E0C0":"#FFC888");
        L("Info").Text=!online?"ACE  ·  "+StateName(service):managed?"ACE 服务由本工作台管理。"+(busyFlag?"任务处理中，当前不可释放资源。":service=="ready"?"模型已就绪，可释放模型以归还显存。":"当前状态："+StateName(service)):"ACE 由其他程序启动，资源操作仅对本工作台生效。";
        B("Generate").IsEnabled=ready&&!working&&job==null;
        B("Cancel").IsEnabled=online&&!working&&job!=null;
        B("Reuse").IsEnabled=online&&Song!=null;
        B("Cancel").Visibility=job==null?Visibility.Collapsed:Visibility.Visible;
        B("Generate").Content=job!=null?"正在生成…":service=="warming"||service=="starting"?"正在加载模型…":service=="stopping"?"释放中…":"开始生成    ·    Ctrl + Enter";
        B("Listen").IsEnabled=online&&!exporting&&Song!=null&&N(Song,"seconds")>0;
        B("ExportMenu").IsEnabled=online&&!exporting&&Song!=null&&(S(Song,"status")=="complete"||N(Song,"seconds")>0);
        B("ExportMenu").Content=exporting?"处理中…":"导出  ▴";
        C<ProgressBar>("Progress").Visibility=job==null?Visibility.Hidden:Visibility.Visible;
    }
    async void Power(bool stop){
        if(stop&&!managed){Msg("服务由其他程序启动，请用原启动器管理模型。",true);return;}
        if(stop&&busyFlag){Msg("当前有生成或排队任务，完成后再释放模型。",true);return;}
        if(stop&&!B("Release").IsEnabled){Msg("当前无法释放模型，请稍后重试。",true);return;}
        working=true;Controls();
        Msg(stop?"正在请求释放模型…":"正在连接本机服务…");
        try{
            var data=await Send(stop?"stop":"start");
            ShowState(data);
            Msg(stop?"服务正在退出并释放模型资源…":"已请求加载模型，预热可能需要约一分钟。");
        }
        catch(Exception e){Msg(e.Message,true);}finally{working=false;Controls();}
    }
    async void TrimMemory(){
        trimming=true;Controls();
        try{
            var result=await Task.Run(()=>{
                using(var p=Process.GetCurrentProcess()){
                    long before=p.WorkingSet64;
                    GC.Collect();
                    if(!SetProcessWorkingSetSize(p.Handle,new IntPtr(-1),new IntPtr(-1)))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    p.Refresh();
                    return String.Format("工作台驻留内存  {0} MB → {1} MB",before>>20,p.WorkingSet64>>20);
                }
            });
            Msg(result);
        }catch(Exception e){Msg(e.Message,true);}finally{trimming=false;Controls();}
    }
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetProcessWorkingSetSize(IntPtr hProcess,IntPtr min,IntPtr max);
    static string StateName(string state){switch(state){case "ready":return "就绪";case "cold":return "未加载";case "starting":return "启动中";case "warming":return "加载中";case "offline":return "离线";case "stopping":return "释放中";case "complete":return "已完成";case "stopped":return "已停止";case "paused":return "已暂停";case "failed":return "失败";case "queued":return "排队中";case "generating":case "running":return "生成中";case "loaded":return "已加载";case "loading":return "加载中";case "missing":return "未检测到";default:return state;}}
    void ShowState(Map m){
        service=S(m,"state");managed=Yes(m,"managed");ready=service=="ready";busyFlag=Yes(m,"busy");online=ready||service=="warming"||service=="cold"||service=="failed";
        L("Status").Text="●   ACE  ·  "+(ready?(Yes(m,"busy")?"运行中":"在线空闲"):StateName(service));L("Status").Foreground=Ink(ready?"#70E0C0":"#FFC888");
        string count=S(m,"loaded_models");L("Loaded").Text=count==""?"—":count;
        L("Active").Text=m.ContainsKey("generating")?S(m,"generating"):"—";L("Waiting").Text=m.ContainsKey("waiting")?S(m,"waiting"):"—";
        L("Empty").Text=online?"暂无作品":"加载模型后可查看作品";
        C<StackPanel>("EmptyLibrary").Visibility=List.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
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
        if(panel.Children.Count==0){
            foreach(string label in new[]{"语言模型","DiT + 解码器","分词器"}){
                var row=new DockPanel{Height=26};
                var hint=new TextBlock{Text=service=="offline"?"未连接":"—",Foreground=Ink("#99A3BE"),FontSize=12,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(hint,Dock.Right);
                row.Children.Add(hint);
                row.Children.Add(new TextBlock{Text=label,FontSize=13,Foreground=Ink("#C1C9E0"),VerticalAlignment=VerticalAlignment.Center});
                panel.Children.Add(row);
            }
        }
    }
    async Task Poll(bool first){
        if(updating||exiting)return;updating=true;
        bool received=false;
        try {
            bool previous=online;var result=await Task.Run(()=>api.Status(false));ShowState(result);received=true;Controls();
            if(first||previous!=online)Msg(online?"选择作品试听、复用参数或导出。生成期间可继续编辑草稿。":"可先编辑草稿，准备好后再加载模型。");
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
    async void Refresh(){
        try{await Library(false);Msg("作品库已刷新。");}
        catch(Exception e){Msg(e.Message,true);}
    }
    async Task Library(bool selectNewest){
        var data=await Send("list",new Map{{"limit",60}});var signature=new JavaScriptSerializer().Serialize(data);
        if(signature==lastSet&&!selectNewest)return;lastSet=signature;
        string id=S(Song,"id");List.Items.Clear();
        foreach(Map m in (IEnumerable)data["sessions"]){
            string title=S(m,"title");if(String.IsNullOrWhiteSpace(title))title=S(m,"caption");if(String.IsNullOrWhiteSpace(title))title="未命名作品";
            var item=new ListBoxItem{Tag=m,ToolTip=title};var stack=new StackPanel();
            stack.Children.Add(new TextBlock{Text=title,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=14});
            var time=TimeSpan.FromSeconds(N(m,"seconds"));
            stack.Children.Add(new TextBlock{Text=time.ToString(@"mm\:ss")+"    ·    "+StateName(S(m,"status"))+"    ·    "+S(m,"id").Substring(0,Math.Min(8,S(m,"id").Length)),Foreground=Ink("#A5AEC8"),FontSize=12,Margin=new Thickness(0,4,0,0)});
            item.Content=stack;List.Items.Add(item);if(!selectNewest&&S(m,"id")==id)List.SelectedItem=item;
        }
        L("LibraryTitle").Text="作品库   "+List.Items.Count+(Yes(data,"more")?"+":"");
        C<StackPanel>("EmptyLibrary").Visibility=List.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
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
    async void Reuse(){try{var result=await Send("get",new Map{{"id",S(Song,"id")}});Apply(result);Navigate(Page.Compose);Msg("已载入所选作品参数。");}catch(Exception e){Msg(e.Message,true);}}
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
    void ConfigureMcp(){
        var path=Path.Combine(Music.Home,"SoraMusic.Mcp.exe");
        var json="{\n  \"mcpServers\": {\n    \"sora-music\": {\n      \"command\": "+new JavaScriptSerializer().Serialize(path)+",\n      \"args\": []\n    }\n  }\n}";
        T("Config").Text=json;
        Bind("CopyConfig",()=>{
            try{Clipboard.SetText(json);Msg("已复制 MCP 配置。");}
            catch(ExternalException){T("Config").Focus();T("Config").SelectAll();Msg("剪贴板正忙，请按 Ctrl+C 复制选中的配置。",true);}
        });
    }
    async Task Snapshot(){
        try{
            bool compact=Array.IndexOf(Environment.GetCommandLineArgs(),"--compact")>=0;
            if(compact){w.Width=w.MinWidth;w.Height=w.MinHeight;}
            await Task.Delay(350);w.UpdateLayout();
            var root=(FrameworkElement)w.Content;
            var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);bmp.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));using(var f=File.Create(Path.Combine(Music.Home,compact?"preview-small.png":"preview.png")))png.Save(f);
            if(service=="offline"||service=="cold"||ready&&L("Loaded").Text!="—")w.Close();else Application.Current.Shutdown(2);
        }catch(Exception e){File.WriteAllText(Path.Combine(Music.Home,"preview-error.log"),e.ToString());Application.Current.Shutdown(1);}
    }
 }
}
