using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Sora {
    internal sealed class Telemetry : Grid {
        readonly Meter gpu=new Meter("GPU 使用率", "#71E4C9");
        readonly Meter video=new Meter("专用显存", "#B4A4FF");
        readonly Meter ram=new Meter("系统内存", "#82C7FF");
        readonly DispatcherTimer timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(1500) };
        bool sampling;
        public Telemetry(){
            int i=0;
            foreach(Meter meter in new[]{gpu,video,ram}){
                ColumnDefinitions.Add(new ColumnDefinition());SetColumn(meter,i++);Children.Add(meter);
            }
            timer.Tick+=async delegate {await Update();};
            Unloaded+=delegate{timer.Stop();};
        }
        public void Start(){timer.Start();}
        public async Task Update(){
            if(sampling)return;
            sampling=true;
            try {
                var m=await Task.Run(()=>Hardware.Sample());
                object name,engine;m.TryGetValue("gpu_name",out name);m.TryGetValue("engine",out engine);
                gpu.Set(m,"gpu_percent",null,(name??"显卡")+"  ·  全卡最忙引擎："+(engine??"未知"));
                video.Set(m,"vram_used_bytes","vram_total_bytes",(name??"显卡")+"  ·  专用显存，不含共享内存");
                ram.Set(m,"ram_used_bytes","ram_total_bytes","整机物理内存，含其他应用");
            }catch(Exception e){foreach(var meter in new[]{gpu,video,ram})meter.NoData(e.Message);}
            finally{sampling=false;}
        }
        sealed class Meter:Border {
            const double GiB=1073741824.0;
            readonly TextBlock value;
            readonly Border bar;
            readonly Brush ink;
            readonly Grid line;
            readonly TextBlock title;
            public Meter(string label,string hex){
                BorderThickness=new Thickness(1,0,0,0);BorderBrush=ColorOf("#31374B");Padding=new Thickness(16,0,16,0);
                ink=ColorOf(hex);
                var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};Child=stack;
                var top=new DockPanel();stack.Children.Add(top);
                title=new TextBlock{Text=label,FontSize=12,Foreground=ColorOf("#B8C2D9"),VerticalAlignment=VerticalAlignment.Center};
                value=new TextBlock{Text="—",FontFamily=new FontFamily("Segoe UI Semibold"),FontSize=14,Foreground=ink,HorizontalAlignment=HorizontalAlignment.Right};
                top.Children.Add(title);top.Children.Add(value);
                var track=new Border{Height=5,Background=ColorOf("#353B50"),CornerRadius=new CornerRadius(2.5),Margin=new Thickness(0,7,0,0)};
                stack.Children.Add(track);line=new Grid();track.Child=line;
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(0)});line.ColumnDefinitions.Add(new ColumnDefinition());
                bar=new Border{Background=ink,CornerRadius=new CornerRadius(2.5)};line.Children.Add(bar);
                SizeChanged+=delegate{Padding=ActualWidth<204?new Thickness(9,0,9,0):new Thickness(16,0,16,0);title.Text=ActualWidth<200?label.Replace("专用","").Replace("系统","").Replace(" 使用率",""):label;};
            }
            static Brush ColorOf(string color){var b=(Brush)new BrushConverter().ConvertFromString(color);b.Freeze();return b;}
            void Fill(double fraction){
                double amount=Math.Min(1,Math.Max(0,fraction));
                line.ColumnDefinitions[0].Width=new GridLength(amount,GridUnitType.Star);
                line.ColumnDefinitions[1].Width=new GridLength(1-amount,GridUnitType.Star);
            }
            public void NoData(string reason){value.Text="—";ToolTip=reason;Fill(0);}
            public void Set(Map m,string key,string totalKey,string help){
                object used,capacity=null;
                if(!m.TryGetValue(key,out used)||used==null||(totalKey!=null&&(!m.TryGetValue(totalKey,out capacity)||capacity==null||Convert.ToDouble(capacity)<=0))){NoData(help+"\n当前计数器不可用");return;}
                double n=Convert.ToDouble(used),total=totalKey==null?100:Convert.ToDouble(capacity);
                double ratio=n/total;Fill(ratio);
                value.Text=totalKey==null?n.ToString("0")+"%":String.Format("{0:0.0} / {1:0.#} GiB",n/GiB,total/GiB);
                value.Foreground=bar.Background=totalKey!=null&&ratio>=0.9?Brushes.SandyBrown:ink;
                ToolTip=help+(totalKey==null?"":String.Format("\n已用 {0:P1}，剩余 {1:0.00} GiB",ratio,Math.Max(0,total-n)/GiB));
                System.Windows.Automation.AutomationProperties.SetName(this,title.Text+" "+value.Text);
            }
        }
    }
}
