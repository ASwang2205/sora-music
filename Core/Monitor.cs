using System;
using System.Collections;
using System.Collections.Generic;
using System.Management;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;
namespace Sora {
    internal static class ModelMonitor {
        public static int Count(Map state,string key) {object list;return state.TryGetValue(key,out list)&&list is ICollection ? ((ICollection)list).Count:0;}
        static string Field(Map m,string key) {object x;return m.TryGetValue(key,out x)?Convert.ToString(x):"";}
        static string Normalize(string name) {
            if(name.StartsWith("Language model"))return "lm";
            if(name.StartsWith("DiT +"))return "audio";
            if(name.StartsWith("Audio text tokenizer"))return "vocab";
            return name;
        }
        public static Map Fill(Map state) {
            state["generating"]=Count(state,"running");state["waiting"]=Count(state,"queued");
            bool offline=Field(state,"state")=="offline";
            state["loaded_models"]=offline?(object)0:null;
            state["components"]=new List<Map>();
            if(offline || Field(state,"state")=="starting")return state;
            try {
                Map start;
                using(var web=new LocalWeb()){
                    web.Proxy=null;web.Encoding=Encoding.UTF8;
                    start=new JavaScriptSerializer().Deserialize<Map>(web.DownloadString("http://127.0.0.1:23765/api/startup"));
                }
                var workers=new Dictionary<string,int>();
                try {
                    using(var q=new ManagementObjectSearcher("SELECT ProcessId,ExecutablePath,Name,CommandLine FROM Win32_Process WHERE Name='acemusic-lm.exe' OR Name='acemusic-audio.exe'"))
                    using(var results=q.Get())foreach(ManagementObject p in results){
                        var path=Convert.ToString(p["ExecutablePath"]);
                        if(String.IsNullOrEmpty(path))using(var process=System.Diagnostics.Process.GetProcessById(Convert.ToInt32(p["ProcessId"])))path=process.MainModule.FileName;
                        if(!String.Equals(System.IO.Path.GetDirectoryName(path),Music.Root.TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase))continue;
                        workers[p["Name"].ToString()=="acemusic-audio.exe"?"audio":Convert.ToString(p["CommandLine"]).Contains("--vocab-only")?"vocab":"lm"]=Convert.ToInt32(p["ProcessId"]);
                    }
                } catch(Exception e) {workers.Clear();state["worker_error"]=e.Message;}
                int loaded=0;
                var parts=new List<Map>();
                foreach(Map item in (IEnumerable)start["models"]) {
                    var key=Normalize(Field(item,"name"));var status=Field(item,"status");
                    var units=key=="audio"?2:key=="vocab"?0:1;
                    int pid; workers.TryGetValue(key,out pid);
                    if(status=="loaded" && pid==0 && workers.Count>0 && Field(item,"backend")=="cpp")status="missing";
                    if(status=="loaded")loaded+=units;
                    parts.Add(new Map{{"key",key},{"name",Field(item,"name")},{"status",status},{"units",units},{"pid",pid},{"backend",Field(item,"backend")}});
                }
                state["components"]=parts;state["loaded_models"]=loaded;state["workers"]=workers.Count;
            }catch(Exception e){state["monitor_error"]=e.Message;}
            return state;
        }
        sealed class LocalWeb:WebClient {
            protected override WebRequest GetWebRequest(Uri uri){var r=(HttpWebRequest)base.GetWebRequest(uri);r.Timeout=2500;r.ReadWriteTimeout=2500;r.AllowAutoRedirect=false;return r;}
        }
    }
}
