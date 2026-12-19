using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using AE = System.Windows.Automation.AutomationElement;

static partial class WindowLens {
    delegate bool EnumProc(IntPtr h, IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr arg);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);

    static readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength=16777216 };
    static string command, role="", query="";
    static int expectedPid, depth=24, limit=600, ms=1000;
    static bool summary, boxes;
    static IntPtr target;
    static readonly HashSet<string> allowed = new HashSet<string> {
        "--pid","--hwnd","--role","--find","--depth","--limit","--ms","--summary","--boxes"
    };
    const string usage = "WindowLens 2.1 collect | document | incremental | watch | wait | complete --hwnd N --pid N (see README) or list | read [--summary] | diff [--ms 1000]  Options for read/diff: [--hwnd N] [--pid N] [--find TEXT] [--role Button] [--boxes] [--limit 600] [--depth 24]";
    static int Number(string s,int lo,int hi) {
        int n;
        if (!int.TryParse(s,out n) || n<lo || n>hi) throw new ArgumentException(usage);
        return n;
    }
    static void Parse(string[] args) {
        command=args[0];
        if (args.Length==1 && command=="--version") return;
        if (NewCommands.Contains(command)) { ParseV2(args); return; }
        if (command=="list" && args.Length==1) return;
        if (command!="read" && command!="diff") throw new ArgumentException(usage);
        for(int i=1;i<args.Length;i++) {
            string key=args[i];
            if (!allowed.Contains(key)) throw new ArgumentException(usage);
            if (key=="--summary" && command=="read") {summary=true; continue;}
            if (key=="--boxes") {boxes=true; continue;}
            if (++i==args.Length || args[i].Length==0 || args[i].StartsWith("--")) throw new ArgumentException(usage);
            string v=args[i];
            switch(key) {
                case "--pid": expectedPid=Number(v,1,int.MaxValue); break;
                case "--hwnd": target=new IntPtr(Number(v,1,int.MaxValue)); break;
                case "--ms": if(command!="diff") throw new ArgumentException(usage); ms=Number(v,100,30000); break;
                case "--limit": limit=Number(v,1,5000); break;
                case "--depth": depth=Number(v,1,64); break;
                case "--role": role=v; break;
                case "--find": if(v.Length>140) throw new ArgumentException(usage); query=v; break;
                default: throw new ArgumentException(usage);
            }
        }
        if(target==IntPtr.Zero) target=GetForegroundWindow();
    }

    static bool Visible(IntPtr h) {
        int cloak;
        return IsWindowVisible(h) && (DwmGetWindowAttribute(h,14,out cloak,4)!=0 || cloak==0);
    }
    static int Pid(IntPtr h) {
        int pid;
        return GetWindowThreadProcessId(h,out pid)!=0 ? pid : 0;
    }
    static string App(int pid) {
        try { using(var p=Process.GetProcessById(pid)) return p.ProcessName; }
        catch { return "?"; }
    }
    static object Windows() {
        var wins=new List<object>();
        IntPtr front=GetForegroundWindow();
        EnumWindows(delegate(IntPtr h, IntPtr unused) {
            if (Visible(h)) {
                int pid=Pid(h);
                wins.Add(new {hwnd=h.ToInt64(),pid,app=App(pid),active=h==front,minimized=IsIconic(h)});
            }
            return true;
        },IntPtr.Zero);
        return new {windows=wins};
    }
    static bool Matches(string value) {
        return query=="" || (value!=null && value.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
    }
    static string Short(string s) {
        if (String.IsNullOrEmpty(s)) return "";
        // Preserve a late match in a bounded excerpt without splitting surrogate pairs.
        int hit=query=="" ? -1 : s.IndexOf(query,StringComparison.OrdinalIgnoreCase);
        if(hit>=0 && hit+query.Length>140) {
            int start=Math.Max(0, hit-Math.Min(32,Math.Max(0,140-query.Length)));
            if(start>0 && char.IsLowSurrogate(s[start])) start++;
            s="…"+s.Substring(start);
            if (s.Length>141) s=s.Substring(0,char.IsHighSurrogate(s[140]) ? 140 : 141)+"…";
            return s.Replace('\r',' ').Replace('\n',' ');
        }
        s=s.Replace('\r',' ').Replace('\n',' ').Trim();
        if (s.Length<=140) return s;
        return s.Substring(0,char.IsHighSurrogate(s[139]) ? 139 : 140)+"…";
    }
    static CacheRequest Cache() {
        var c=new CacheRequest { TreeScope=TreeScope.Element,TreeFilter=Automation.ControlViewCondition };
        foreach(var p in new[] {AE.ControlTypeProperty,AE.IsEnabledProperty,AE.IsOffscreenProperty,
            AE.IsPasswordProperty,AE.HasKeyboardFocusProperty,AE.RuntimeIdProperty,
            TogglePattern.ToggleStateProperty,SelectionItemPattern.IsSelectedProperty,
            ExpandCollapsePattern.ExpandCollapseStateProperty}) c.Add(p);
        if (!summary || query!="") { c.Add(AE.NameProperty); c.Add(AE.AutomationIdProperty); }
        if (boxes) c.Add(AE.BoundingRectangleProperty);
        return c;
    }
    static void State(AE e,Dictionary<string,object> n, AutomationProperty prop, string key) {
        object val=e.GetCachedPropertyValue(prop,true);
        if (val!=null && val!=AE.NotSupported) n[key]=val is bool ? val : val.ToString();
    }

    sealed class Snapshot {
        public int visited, failures, depthCuts, retries;
        public bool limitHit;
        // Coverage is about the unfiltered view, even for a zero-match query.
        int visible, content;
        bool document;
        string Coverage { get { return Partial ? "partial" : content==0 ? "containers_only" : "controls"; } }
        public long elapsed;
        public readonly List<Dictionary<string,object>> nodes=new List<Dictionary<string,object>>();
        public readonly Dictionary<string,int> counts=new Dictionary<string,int>();
        readonly TreeWalker walker=TreeWalker.ControlViewWalker;
        readonly CacheRequest cache=Cache();
        readonly Stopwatch timer=Stopwatch.StartNew();
        public bool Partial {get {return failures>0 || limitHit || depthCuts>0;}}
        public object Stats() {
            return new {visited,visible,coverage=Coverage,matched=nodes.Count,roles=counts,partial=Partial,failures,depthCuts,limitHit,retries,elapsedMs=elapsed};
        }
        public Snapshot(int pid) {
            Check(pid);
            AE root=AE.FromHandle(target);
            Walk(root.GetUpdatedCache(cache),0,null,"0");
            // Some providers populate their accessibility tree only after the initial request.
            if (command!="wait" && !Partial && (content==0 || (visited<=16 && !document))) {
                Thread.Sleep(450);
                Check(pid);
                retries++;
                nodes.Clear(); counts.Clear(); visited=visible=content=0; document=false;
                Walk(root.GetUpdatedCache(cache),0,null,"0");
            }
            Check(pid);
            elapsed=timer.ElapsedMilliseconds;
        }
        public static void Check(int pid) {
            if(pid==0 || Pid(target)!=pid || GetAncestor(target,2)!=target || !Visible(target) || IsIconic(target))
                throw new InvalidOperationException("Select a visible, non-minimized top-level window with list.");
        }
        void Walk(AE e,int level,string parent,string path) {
            visited++;
            try {
                var a=e.Cached;
                string type=a.ControlType.ProgrammaticName.Substring("ControlType.".Length);
                bool secret=a.IsPassword;
                int[] runtime=e.GetCachedPropertyValue(AE.RuntimeIdProperty,true) as int[];
                string id=runtime==null || runtime.Length==0 ? "path:"+path : String.Join(".",runtime);
                if (!a.IsOffscreen || level==0) {
                    visible++;
                    if (type=="Document") document=true;
                    if (type!="Window" && type!="Pane" && type!="Group" && type!="TitleBar") content++;
                    var n=new Dictionary<string,object>{{"id",id},{"parent",parent},{"role",type}};
                    string name="", aid="";
                    if(secret) n["protected"]=true;
                    else if (!summary || query!="") {
                        name=a.Name ?? ""; aid=a.AutomationId ?? "";
                        if(name!="") n["name"]=Short(name);
                        if(aid!="") n["automationId"]=Short(aid);
                    }
                    if(!a.IsEnabled) n["disabled"]=true;
                    if(a.HasKeyboardFocus) n["focused"]=true;
                    if(!secret) {
                        State(e,n,TogglePattern.ToggleStateProperty,"toggle");
                        State(e,n,SelectionItemPattern.IsSelectedProperty,"selected");
                        State(e,n,ExpandCollapsePattern.ExpandCollapseStateProperty,"expand");
                    }
                    if(boxes && !a.BoundingRectangle.IsEmpty) {
                        var r=a.BoundingRectangle;
                        n["xywh"]=new[]{r.X,r.Y,r.Width,r.Height};
                    }
                    if ((role=="" || String.Equals(role,type,StringComparison.OrdinalIgnoreCase))
                        && (Matches(name) || Matches(aid))) {
                        nodes.Add(n);
                        counts[type]=counts.ContainsKey(type) ? counts[type]+1 : 1;
                    }
                    parent=id;
                }
                if(secret) return;
                AE child=walker.GetFirstChild(e,cache);
                if (child!=null && level>=depth) {depthCuts++; return;}
                int index=0;
                while (child!=null) {
                    if(visited>=limit) {limitHit=true; return;}
                    Walk(child,level+1,parent,path+"."+(index++));
                    if(limitHit) return;
                    child=walker.GetNextSibling(child,cache);
                }
            } catch(ElementNotAvailableException) {failures++;}
              catch(COMException) {failures++;}
              catch(InvalidOperationException) {failures++;}
              catch(NotSupportedException) {failures++;}
        }
    }
    static Dictionary<string,Dictionary<string,object>> Index(Snapshot s) {
        var d=new Dictionary<string,Dictionary<string,object>>();
        foreach(var node in s.nodes) {
            string key=(string)node["id"];
            if(d.ContainsKey(key)) throw new InvalidOperationException("Duplicate UIA IDs. Use read for this provider.");
            d.Add(key,node);
        }
        return d;
    }
    static object Run() {
        if(command=="--version") return new {version="2.1.0"};
        if(command=="list") return Windows();
        int pid=Pid(target);
        if(expectedPid!=0 && expectedPid!=pid)
            throw new InvalidOperationException("Window process mismatch. Refresh list and confirm the window.");
        var window=new {hwnd=target.ToInt64(),pid,app=App(pid)};
        if(NewCommands.Contains(command)) return RunV2(pid);
        var first=new Snapshot(pid);
        if(command=="read") {
            if(summary) return new {window,stats=first.Stats()};
            return new {window,stats=first.Stats(),nodes=first.nodes};
        }
        Thread.Sleep(ms);
        var second=new Snapshot(pid);
        var a=Index(first); var b=Index(second);
        return new {window, intervalMs=ms, before=first.Stats(), after=second.Stats(),
            partial=first.Partial || second.Partial,
            added=b.Keys.Except(a.Keys).Select(k=>b[k]).ToArray(),
            removed=a.Keys.Except(b.Keys).Select(k=>a[k]).ToArray(),
            changed=b.Keys.Intersect(a.Keys).Where(k=>json.Serialize(a[k])!=json.Serialize(b[k]))
                     .Select(k=>new {previous=a[k],current=b[k]}).ToArray()};
    }
    static int Main(string[] args) {
        Console.OutputEncoding=new UTF8Encoding(false);
        if(args.Length==0 || args[0]=="--help") {Console.WriteLine(usage); return 0;}
        try { Parse(args); } catch(ArgumentException) {Console.WriteLine(json.Serialize(new {error=usage})); return 2;}
        // Avoid an orphan subscription if a stdio client or host exits abruptly.
        Process owner=null;
        if(ownerPid>0) {
            try {
                owner=Process.GetProcessById(ownerPid);
                owner.Exited+=delegate {Environment.Exit(4);};
                owner.EnableRaisingEvents=true;
                if(owner.HasExited) return 4;
            } catch {return 4;}
        }
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch(EntryPointNotFoundException) {}
        string output=null; int code=0;
        var worker=new Thread(delegate() {
            try {output=json.Serialize(Run());}
            catch(Exception ex) {
                code=1;
                output=json.Serialize(new {error=ex is InvalidOperationException ? ex.Message : ex.GetType().Name});
            }
        });
        worker.IsBackground=true;
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        if(!worker.Join(command=="diff" ? 24000+ms : 12000+timeout)) {
            Console.WriteLine("{\"error\":\"UI Automation timeout. Lower --limit or select another window.\"}");
            return 3;
        }
        if(owner!=null) owner.Dispose();
        Console.WriteLine(output);
        return code;
    }
}
