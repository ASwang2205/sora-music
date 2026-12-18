using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Management;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Sora {
    // Implementations may add other generators or post-processing without referencing WPF or MCP.
    public interface IMusicOperations { Map Invoke(string operation, Map args); }
    public sealed class Music : IMusicOperations {
        public static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string Root = Path.GetFullPath(Environment.GetEnvironmentVariable("SORA_ACE_ROOT") ?? Path.Combine(Home,".."));
        public static readonly string Exports = Path.Combine(Home,"Exports");
        const string Url = "http://127.0.0.1:23765";
        readonly string stamp = Path.Combine(Home,"Data","owner.txt");
        readonly Ace ace = new Ace(Url, Exports);
        public Map Invoke(string operation, Map args) {
            args = args ?? new Map();
            if(operation=="status" || operation=="start" || operation=="stop") {
                if(args.Count!=0) throw new ArgumentException("该操作不接受参数");
                if(operation=="status") return Status(true);
                return Locked(delegate {return operation=="start" ? Start() : Stop();});
            }
            if(operation=="generate") return Locked(delegate {return ace.Invoke(operation,args);});
            return ace.Invoke(operation,args);
        }
        // Desktop samples hardware independently of the slower ACE API.
        public Map Status(bool withHardware) {
            var result=ModelMonitor.Fill(State());
            if(withHardware)result["hardware"]=Hardware.Sample();
            return result;
        }
        static Map Locked(Func<Map> action) {
            using(var gate=new Mutex(false,@"Local\SoraMusic.Ace.23765")) {
                try { if(!gate.WaitOne(8000)) throw new TimeoutException("后端正忙，请稍后再试"); }
                catch(AbandonedMutexException) { }
                try {return action();} finally {gate.ReleaseMutex();}
            }
        }
        bool Listening() {
            using(var client=new TcpClient(AddressFamily.InterNetwork)) {
                try {client.Connect(IPAddress.Loopback,23765);return true;}
                catch(SocketException e) {if(e.SocketErrorCode==SocketError.ConnectionRefused)return false;throw;}
            }
        }
        Map State() {
            if(!Listening())return new Map{{"state",Owner()!=null?"starting":"offline"},{"busy",false},{"managed",Owner()!=null}};
            var state=ace.Invoke("status",new Map());
            state["managed"]=Owner()!=null;
            return state;
        }
        // A stamp alone never grants permission to shut down a process: check start time,
        // executable, parent, and the actual listening socket before requesting shutdown.
        int? Owner() {
            try {
                if(!File.Exists(stamp))return null;
                var fields=File.ReadAllLines(stamp);
                using(var p=Process.GetProcessById(Int32.Parse(fields[0]))) {
                    if(p.ProcessName=="cmd" && p.StartTime.ToUniversalTime().Ticks.ToString()==fields[1]) return p.Id;
                }
            } catch(Exception) { }
            return null;
        }
        bool IsChildListener(int pid) {
            using(var q=new ManagementObjectSearcher(@"root\StandardCimv2","SELECT OwningProcess FROM MSFT_NetTCPConnection WHERE LocalPort=23765 AND State=2"))
            using(var sockets=q.Get()) foreach(ManagementObject socket in sockets) {
                using(var child=new ManagementObject("Win32_Process.Handle='"+socket["OwningProcess"]+"'")) {
                    using(var listener=Process.GetProcessById(Convert.ToInt32(socket["OwningProcess"])))
                        if(Convert.ToInt32(child["ParentProcessId"])==pid && String.Equals(listener.MainModule.FileName,Path.Combine(Root,"acemusic.exe"),StringComparison.OrdinalIgnoreCase))return true;
                }
            }
            return false;
        }
        Map Start() {
            var state=State();
            if((string)state["state"]=="cold")return Post("wake", "/api/model/wake");
            if((string)state["state"]!="offline")return state;
            foreach(string name in new[]{"env.cmd","acemusic.exe","python/python.exe","models/gguf/dit.gguf"})
                if(!File.Exists(Path.Combine(Root,name)))throw new FileNotFoundException("未找到 ACE 组件："+name+"。请检查安装目录或 SORA_ACE_ROOT。");
            Directory.CreateDirectory(Path.GetDirectoryName(stamp));
            Directory.CreateDirectory(Path.Combine(Root,"output"));
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),
                "/d /q /c \"(call env.cmd && acemusic.exe serve --port 23765 --model flash --backend cpp --lm-backend cpp --bits 4 --models models --out output) <nul >tmp\\sora-backend.log 2>&1\"");
            info.WorkingDirectory=Root;info.UseShellExecute=false;info.CreateNoWindow=true;
            info.EnvironmentVariables["HF_HUB_OFFLINE"]="1";
            info.EnvironmentVariables["ACE_NO_BROWSER"]="1";
            Directory.CreateDirectory(Path.Combine(Root,"tmp"));
            using(var process=Process.Start(info)) {
                var started=process.StartTime.ToUniversalTime().Ticks;
                File.WriteAllLines(stamp,new[]{process.Id.ToString(),started.ToString()});
                if(process.WaitForExit(400))throw new InvalidOperationException("启动失败，请查看 ACE 的 tmp\\sora-backend.log");
            }
            return new Map{{"state","starting"},{"managed",true},{"busy",false}};
        }
        Map Stop() {
            var owner=Owner();
            if(!owner.HasValue || !IsChildListener(owner.Value))throw new InvalidOperationException("仅可关闭由空の音启动的服务。外部服务请用原启动器关闭。");
            var state=State();
            if(!state.ContainsKey("busy") || Convert.ToBoolean(state["busy"]) || (string)state["state"]=="warming")throw new InvalidOperationException("正在预热或有未完成任务，暂不关闭。");
            return Post("stop","/api/shutdown");
        }
        static Map Post(string action,string path) {
            var r=(HttpWebRequest)WebRequest.Create(Url+path);
            r.Proxy=null;r.AllowAutoRedirect=false;r.Method="POST";r.ContentLength=0;r.Timeout=5000;
            using(var response=(HttpWebResponse)r.GetResponse()) {
                if((int)response.StatusCode>=300)throw new InvalidOperationException("ACE 未接受请求");
                return new Map{{"state",action=="stop"?"stopping":"warming"}};
            }
        }
    }
}
