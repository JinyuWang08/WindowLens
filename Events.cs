using System;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Windows.Automation;
using AE = System.Windows.Automation.AutomationElement;

static partial class WindowLens {
    static readonly HashSet<string> NewCommands=new HashSet<string>{"document","incremental","watch","wait","complete","collect"};
    static bool Collecting { get {return command=="collect";} }
    static bool AwaitAnswer { get {return command=="complete" || Collecting;} }
    static int timeout, stable=1200, size=4000, ownerPid;
    static string anchor="", marker="", documentName="", cursor="";
    static bool fallbackOnly;
    static void ParseV2(string[] args) {
        if(command=="watch" || command=="wait" || AwaitAnswer) timeout=10000;
        var seen=new HashSet<string>();
        for(int i=1;i<args.Length;i+=2) {
            string k=args[i];
            if(!seen.Add(k) || i+1>=args.Length) throw new ArgumentException();
            string v=args[i+1];
            if(String.IsNullOrWhiteSpace(v) || v.Length>512 || v.StartsWith("--")) throw new ArgumentException();
            switch(k) {
                case "--hwnd": target=new IntPtr(Number(v,1,int.MaxValue)); break;
                case "--pid": expectedPid=Number(v,1,int.MaxValue); break;
                case "--owner": ownerPid=Number(v,1,int.MaxValue); break;
                case "--timeout": timeout=Number(v,200,120000); break;
                case "--stable": stable=Number(v,300,10000); break;
                case "--max-chars": size=Number(v,2,8000); break;
                case "--anchor": anchor=v; break;
                case "--marker": marker=v; break;
                case "--document": documentName=v; break;
                case "--cursor": cursor=v; break;
                case "--role": role=v; break;
                case "--find": query=v; break;
                case "--limit": limit=Number(v,1,5000); break;
                case "--depth": depth=Number(v,1,64); break;
                case "--fallback": fallbackOnly=Number(v,1,1)==1; break;
                default: throw new ArgumentException();
            }
        }
        if(target==IntPtr.Zero || expectedPid==0 || (command=="wait" && query=="" && role=="")
           || (AwaitAnswer && (anchor=="" || marker=="" || stable>=timeout))
           || (command=="incremental" && cursor=="")) throw new ArgumentException();
    }

    // The task process owns every handler. No subscriptions live in the MCP host.
    sealed class Signals : IDisposable {
        public readonly AutoResetEvent wake = new AutoResetEvent(false);
        public int changes, registrations;
        readonly AE root;
        readonly StructureChangedEventHandler structure;
        readonly AutomationPropertyChangedEventHandler property;
        readonly AutomationEventHandler text;
        bool s,p,t;
        void Changed() {
            Interlocked.Increment(ref changes);
            try { wake.Set(); } catch(ObjectDisposedException) {}
        }
        public Signals(AE e) {
            root=e;
            if(fallbackOnly) return;
            structure=delegate {Changed();};
            property=delegate {Changed();};
            text=delegate {Changed();};
            try {Automation.AddStructureChangedEventHandler(root,TreeScope.Subtree,structure); s=true;registrations++;} catch {}
            try {Automation.AddAutomationPropertyChangedEventHandler(root,TreeScope.Subtree,property,
                AE.NameProperty,AE.IsEnabledProperty,AE.IsOffscreenProperty,TogglePattern.ToggleStateProperty,
                SelectionItemPattern.IsSelectedProperty,ExpandCollapsePattern.ExpandCollapseStateProperty);
                p=true;registrations++;} catch {}
            try {Automation.AddAutomationEventHandler(TextPattern.TextChangedEvent,root,TreeScope.Subtree,text); t=true;registrations++;} catch {}
        }
        public void Dispose() {
            if(t) try {Automation.RemoveAutomationEventHandler(TextPattern.TextChangedEvent,root,text);} catch {}
            if(p) try {Automation.RemoveAutomationPropertyChangedEventHandler(root,property);} catch {}
            if(s) try {Automation.RemoveStructureChangedEventHandler(root,structure);} catch {}
            wake.Dispose();
        }
    }
    static string Digest(string s) {
        using(var hash=SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(s)));
    }
    sealed class Page {
        public readonly AE element;
        public readonly string identity;
        readonly TextPattern pattern;
        public Page(AE root) {
            var docs=root.FindAll(TreeScope.Subtree,new PropertyCondition(AE.ControlTypeProperty,ControlType.Document))
                .Cast<AE>().Where(e=>!e.Current.IsOffscreen && !e.Current.IsPassword &&
                    (documentName=="" || e.Current.Name.IndexOf(documentName,StringComparison.OrdinalIgnoreCase)>=0)).Take(2).ToArray();
            if(docs.Length!=1) throw new InvalidOperationException("Need one visible document. Check the active tab or specify document.");
            element=docs[0];
            identity=Digest(target+"|"+expectedPid+"|"+String.Join(".",element.GetRuntimeId())+"|"+anchor+"|"+marker);
            object obj;
            if(!element.TryGetCurrentPattern(TextPattern.Pattern,out obj)) throw new InvalidOperationException("No UIA TextPattern.");
            pattern=(TextPattern)obj;
        }
        static readonly TreeWalker raw=TreeWalker.RawViewWalker;
        static string Clean(string s) {
            return s.Replace("\r\n","\n").Replace('\r','\n').Replace("\uFFFC","").Trim();
        }
        // The DeepSeek footer text is optional. Pin the final pair in the virtual list,
        // not sidebar, composer, history or earlier answer controls.
        string DeepSeek(out bool found,out bool ended) {
            found=ended=false;
            var url=element.GetCurrentPropertyValue(ValuePattern.ValueProperty) as string;
            if(anchor=="" || url==null || !url.StartsWith("https://chat.deepseek.com/",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Need DeepSeek active and an exact user prompt.");
            var candidates=element.FindAll(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AE.ControlTypeProperty,ControlType.Text),new PropertyCondition(AE.NameProperty,anchor)));
            for(int i=candidates.Count-1;i>=0;i--) {
                AE q=candidates[i];
                for(int j=0;j<8 && q!=null && !(q.Current.ClassName??"").Split(' ').Contains("ds-message");j++)
                    q=raw.GetParent(q);
                if(q==null || !(q.Current.ClassName??"").Split(' ').Contains("ds-message")) continue;
                if(Clean(pattern.RangeFromChild(q).GetText(1024))!=anchor) continue;
                var line=raw.GetParent(q);
                var list=raw.GetParent(line);
                if(list==null || !(list.Current.ClassName??"").Contains("ds-virtual-list-visible-items")) continue;
                var answer=raw.GetNextSibling(line);
                if(answer==null){found=true;return "";}
                if(raw.GetNextSibling(answer)!=null) continue;
                var message=raw.GetFirstChild(answer);
                if(message==null || !(message.Current.ClassName??"").Split(' ').Contains("ds-message")) continue;
                found=true;
                var actions=raw.GetNextSibling(message);
                if(actions!=null) {
                    var buttons=actions.FindAll(TreeScope.Descendants,new PropertyCondition(AE.ControlTypeProperty,ControlType.Button))
                        .Cast<AE>().Select(x=>(x.Current.Name??"").Trim()).ToList();
                    ended=buttons.Contains("本轮消耗额度") || buttons.Contains("朗读");
                }
                var range=pattern.RangeFromChild(message);
                var top=raw.GetFirstChild(message);
                if(top!=null) {
                    var header=pattern.RangeFromChild(top);
                    var label=Clean(header.GetText(60));
                    if(label.StartsWith("已思考") || label.StartsWith("思考中") || label.StartsWith("正在思考"))
                        range.MoveEndpointByRange(System.Windows.Automation.Text.TextPatternRangeEndpoint.Start,
                            header,System.Windows.Automation.Text.TextPatternRangeEndpoint.End);
                }
                string body=range.GetText(1000001);
                if(body.Length>1000000) throw new InvalidOperationException("Document exceeds safety limit.");
                return System.Text.RegularExpressions.Regex.Replace(Clean(body),@"\n\s*\d+ 个网页\s*$","").Trim();
            }
            return "";
        }
        public string Section(out bool found,out bool ended) {
            string body;
            if(marker=="@deepseek") {
                Guard();
                body=DeepSeek(out found,out ended);
                Snapshot.Check(expectedPid);
            } else body=Slice(Read(),out found,out ended);
            return body;
        }
        void Guard() {
            Snapshot.Check(expectedPid);
            if(element.Current.IsOffscreen || element.Current.IsPassword ||
              (documentName!="" && element.Current.Name.IndexOf(documentName,StringComparison.OrdinalIgnoreCase)<0))
                throw new InvalidOperationException("Document changed or hidden.");
            if(element.FindFirst(TreeScope.Descendants,new PropertyCondition(AE.IsPasswordProperty,true))!=null)
                throw new InvalidOperationException("Protected field present. Document read declined.");
        }
        string Read() {
            Guard();
            string value=pattern.DocumentRange.GetText(1000001);
            if(value.Length>1000000) throw new InvalidOperationException("Document exceeds safety limit.");
            Snapshot.Check(expectedPid);
            return value.Replace("\r\n","\n").Replace('\r','\n').Replace("\uFFFC","").Trim();
        }
    }
    // Match a complete line so repeated sidebar summaries do not become the question.
    static string Slice(string body,out bool found,out bool ended) {
        int start=0;
        if(anchor!="") {
            start=-1;
            int pos=0;
            foreach(string line in body.Split('\n')) {
                if(line.Trim()==anchor) start=pos+line.Length;
                pos+=line.Length+1;
            }
        }
        found=start>=0;
        int end=found && marker!="" ? body.IndexOf(marker,start,StringComparison.Ordinal) : -1;
        ended=end>=0;
        return found ? body.Substring(start,(ended?end:body.Length)-start).Trim() : "";
    }
    static object Chunk(Page page) {
        bool found,ended;
        string body=page.Section(out found,out ended);
        if(!found) return new {status="anchor_missing"};
        int start=0;
        if(cursor!="") {
            string[] parts=cursor.Split('.');
            if(parts.Length!=3 || parts[0]!=page.identity || !int.TryParse(parts[1],out start) ||
               start<0 || start>body.Length || Digest(body.Substring(0,start))!=parts[2])
                return new {status="reset_required",reason="Document or previously read prefix changed. Read a fresh bounded section."};
        }
        return Portion(page,body,start,ended);
    }
    static object Portion(Page page,string body,int start,bool ended) {
        int end=Math.Min(body.Length,start+size);
        if(end>start && char.IsHighSurrogate(body[end-1])) end--;
        return new {status="ok",text=body.Substring(start,end-start), offset=start, total=body.Length,
            more=end<body.Length, markerFound=ended, cursor=page.identity+"."+end+"."+Digest(body.Substring(0,end))};
    }
    // Per-call state only. Reuse each completion check as a text sample.
    // Reconcile edits instead of concatenating partial answers on rerender.
    sealed class AnswerBuffer {
        readonly StringBuilder text=new StringBuilder();
        public int updates, rewrites;
        public long firstTextMs=-1;
        public void Record(string body,long elapsed) {
            int keep=0;
            int n=Math.Min(text.Length,body.Length);
            while(keep<n && text[keep]==body[keep]) keep++;
            if(keep==text.Length && keep==body.Length) return;
            if(keep<text.Length) rewrites++;
            text.Length=keep;
            text.Append(body,keep,body.Length-keep);
            if(firstTextMs<0 && body.Length>0) firstTextMs=elapsed;
            updates++;
        }
        public object CheckedResult(Page page,string confirmed) {
            string assembled=text.ToString();
            if(assembled!=confirmed) throw new InvalidOperationException("Final text mismatch.");
            return Portion(page,assembled,0,true);
        }
    }
    static object RunV2(int pid) {
        Snapshot.Check(pid);
        AE root=AE.FromHandle(target);
        if(command=="document" || command=="incremental") return Chunk(new Page(root));
        Page page=AwaitAnswer ? new Page(root) : null;
        AnswerBuffer answer=Collecting ? new AnswerBuffer() : null;
        int interrupted=0;
        string previous=null;
        int checks=0, polls=0, events=0, regs=0;
        string status="timeout";
        object match=null, stats=null;
        bool found=false, ended=false;
        var clock=Stopwatch.StartNew();
        long since=0;
        using(var signals=new Signals(page==null?root:page.element)) {
            regs=signals.registrations;
            while(clock.ElapsedMilliseconds<timeout) {
                Snapshot.Check(pid);
                checks++;
                if(command=="wait") {
                    var snap=new Snapshot(pid);
                    stats=snap.Stats();
                    if(snap.nodes.Count>0) {match=snap.nodes[0];status="found";break;}
                } else if(AwaitAnswer) {
                    string body;
                    try { body=page.Section(out found,out ended); }
                    catch(ElementNotAvailableException) {
                        // A transient subtree replacement must invalidate the stable period.
                        if(++interrupted>3) throw;
                        body="";found=ended=false;
                    }
                    if(clock.ElapsedMilliseconds>=timeout) break;
                    if(Collecting && found) answer.Record(body,clock.ElapsedMilliseconds);
                    if(!found || !ended || body.Length==0) previous=null;
                    else if(body!=previous) {previous=body;since=clock.ElapsedMilliseconds;}
                    else if(clock.ElapsedMilliseconds-since>=stable) {status="completed";break;}
                } else {
                    if(signals.changes>0) {status="changed";break;}
                    // Compare scoped metadata only on watchdog ticks if events are missing.
                    var snap=new Snapshot(pid);
                    stats=snap.Stats();
                    string key=Digest(json.Serialize(snap.nodes));
                    if(previous!=null && key!=previous) {status="changed";break;}
                    previous=key;
                }
                long remaining=timeout-clock.ElapsedMilliseconds;
                if(remaining<=0) break;
                int delay=(int)Math.Min(remaining,2500);
                if(AwaitAnswer && previous!=null)
                    delay=(int)Math.Min(delay,Math.Max(1,stable-(clock.ElapsedMilliseconds-since)));
                if(signals.wake.WaitOne(delay)) {
                    // Coalesce bursts. No tree traversal in callbacks.
                    int pause=(int)Math.Min(450,timeout-clock.ElapsedMilliseconds);
                    if(pause>0) Thread.Sleep(pause);
                    signals.wake.Reset();
                } else polls++;
            }
            events=signals.changes;
        }
        Snapshot.Check(pid);
        if(Collecting) {
            var result=status=="completed" ? answer.CheckedResult(page,previous) : null;
            return new {status, result, anchorFound=found,markerFound=ended,events,subscriptions=regs,checks,
                timerWakes=polls,elapsedMs=clock.ElapsedMilliseconds,answer.updates,answer.rewrites,
                answer.firstTextMs,interrupted,verified=result!=null};
        }
        using(var self=Process.GetCurrentProcess())
            return new {status, match, stats,anchorFound=found,markerFound=ended,events,subscriptions=regs,
                checks,timerWakes=polls,elapsedMs=clock.ElapsedMilliseconds,cpuMs=(int)self.TotalProcessorTime.TotalMilliseconds};
    }
}
