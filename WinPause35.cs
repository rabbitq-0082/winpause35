// Windows 11: 延长现有的 Windows 更新暂停日期。仅操作已确认的系统日历。
// Compile x64 with .NET Framework 4.8, /link:WUInterop.dll (MakeWUI.cs), System.Windows.Forms, Microsoft.CSharp.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using NativeUIA;
using System.Windows.Forms;
using System.Xml.Linq;
using System.Reflection;
using A = NativeUIA.IUIAutomationElement;
[assembly:AssemblyTitle("Windows 更新自动延期")]
[assembly:AssemblyDescription("使用 Windows 更新的日历延长现有暂停日期。仅限当前用户。")]
[assembly:AssemblyVersion("1.0.1.0")]
internal static class WinPause {
    const string Title="Windows 更新自动延期";
    const string Mark="WinPause35.Calendar.1";
    static readonly string Exe=Assembly.GetExecutingAssembly().Location;
    static readonly string Dir=Path.GetDirectoryName(Exe);
    static readonly string LogPath=Path.Combine(Dir,"运行记录.txt");
    static readonly string Stamp=Path.Combine(Dir,"last-ok.txt");
    static readonly string Sid=WindowsIdentity.GetCurrent().User.Value;
    static readonly XNamespace NS="http://schemas.microsoft.com/windows/2004/02/mit/task";
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static string Day(DateTime d){return d.ToString("yyyy-MM-dd",Inv);}
    static void Log(string s) {
        File.AppendAllText(LogPath,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",Inv)+"   "+s+Environment.NewLine,Encoding.UTF8);
    }
    static void Assert(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
    static string TaskXML(DateTime now) {
        Func<string,object,XElement> el=(k,v)=>new XElement(NS+k,v);
        var principal=new XElement(NS+"Principal",new XAttribute("id","Owner"),
            el("UserId",Sid),el("LogonType","InteractiveToken"),el("RunLevel","LeastPrivilege"));
        var triggers=new XElement(NS+"Triggers",
            new XElement(NS+"CalendarTrigger",el("Enabled",true),el("StartBoundary",Day(now)+"T10:00:00"),
                el("ScheduleByDay",el("DaysInterval",1))),
            new XElement(NS+"LogonTrigger",el("Enabled",true),el("UserId",Sid),el("Delay","PT45S")),
            new XElement(NS+"SessionStateChangeTrigger",el("Enabled",true),el("UserId",Sid),el("Delay","PT15S"),el("StateChange","SessionUnlock")));
        return new XElement(NS+"Task",new XAttribute("version","1.3"),
            new XElement(NS+"RegistrationInfo",el("Author",Mark),el("Description",
            "每日 10:00 仅延长已经暂停的 Windows 更新，登录及解锁补跑。手动继续更新后不重新暂停。双击原程序管理或卸载。")),
            triggers,el("Principals",principal),
            new XElement(NS+"Settings",el("MultipleInstancesPolicy","IgnoreNew"),el("DisallowStartIfOnBatteries",false),
                el("StopIfGoingOnBatteries",false),el("AllowHardTerminate",true),el("StartWhenAvailable",true),
                el("RunOnlyIfNetworkAvailable",false),el("AllowStartOnDemand",true),el("Enabled",true),
                el("Hidden",false),el("RunOnlyIfIdle",false),el("WakeToRun",false),el("ExecutionTimeLimit","PT4M"),el("Priority",7)),
            new XElement(NS+"Actions",new XAttribute("Context","Owner"),
                new XElement(NS+"Exec",el("Command",Exe),el("Arguments","--daily"),el("WorkingDirectory",Dir)))
            ).ToString();
    }
    static dynamic Folder(){
        dynamic sc=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
        sc.Connect();return sc.GetFolder(@"\");
    }
    static dynamic FindTask(dynamic folder){
        dynamic job;
        try{job=folder.GetTask(Title);}
        catch(Exception e){if(e.HResult==unchecked((int)0x80070002))return null;throw;}
        CheckXML((string)job.Xml,false);return job;
    }
    static void CheckXML(string xml,bool full){
        var t=XElement.Parse(xml);
        var a=t.Descendants(NS+"Exec").Single();
        var principal=t.Descendants(NS+"Principal").Single();
        var user=(string)principal.Element(NS+"UserId");
        Assert((string)t.Element(NS+"RegistrationInfo").Element(NS+"Author")==Mark &&
            string.Equals((string)a.Element(NS+"Command"),Exe,StringComparison.OrdinalIgnoreCase) &&
            (string)a.Element(NS+"Arguments")=="--daily" && t.Element(NS+"Actions").Elements().Count()==1 &&
            (user==Sid || string.Equals(user,WindowsIdentity.GetCurrent().Name,StringComparison.OrdinalIgnoreCase)) &&
            (string)principal.Element(NS+"LogonType")=="InteractiveToken" && (string)principal.Element(NS+"RunLevel")!="HighestAvailable",
            "系统有同名任务或任务内容已变更，已保留原任务。请在任务计划程序中查看。");
        if(!full)return;
        var cal=t.Descendants(NS+"CalendarTrigger").Single();
        Assert(t.Element(NS+"Triggers").Elements().Count()==3 && t.Descendants(NS+"LogonTrigger").Count()==1 &&
            (string)t.Descendants(NS+"StateChange").Single()=="SessionUnlock" &&
            (int)cal.Descendants(NS+"DaysInterval").Single()==1 &&
            DateTime.Parse((string)cal.Element(NS+"StartBoundary"),Inv).TimeOfDay==TimeSpan.FromHours(10) &&
            (bool)t.Descendants(NS+"StartWhenAvailable").Single() &&
            !((bool)t.Descendants(NS+"DisallowStartIfOnBatteries").Single()) &&
            !((bool)t.Descendants(NS+"StopIfGoingOnBatteries").Single()),"任务触发器或电源条件与预期不符。");
    }
    static string Register(dynamic folder) {
        var xml=TaskXML(DateTime.Now);
        CheckXML(xml,true);
        bool created=false;
        try{
            folder.RegisterTask(Title,xml,2,Sid,null,3,null);created=true; // TASK_CREATE only
            dynamic job=folder.GetTask(Title);
            CheckXML((string)job.Xml,true);
            Assert((bool)job.Enabled,"新建任务未启用。");
            string result="已注册并回读任务。每天 10:00，登录和解锁后补跑。下次计划时间 "+((DateTime)job.NextRunTime).ToString("yyyy-MM-dd HH:mm",Inv);
            Log(result);return result;
        }catch{
            if(created){
                try{dynamic own=FindTask(folder);if(own!=null){folder.DeleteTask(Title,0);Log("本次新建任务回读失败，已撤销。");}}
                catch(Exception x){Log("请在任务计划程序检查本次任务，无法撤销。"+x.Message);}
            }
            throw;
        }
    }
    // Calendar arithmetic. Every visible cell is checked against the same selected-date anchor.
    static DateTime ParseDay(string raw) {
        raw=Regex.Replace((raw??"").Normalize(NormalizationForm.FormKC),@"[\p{Cf}\u200B-\u200F\u202A-\u202E\u2066-\u2069]","").Trim();
        var en=Regex.Match(raw,@"\b[A-Za-z]{3,9} [0-3]?[0-9],? 20[0-9]{2}\b");
        DateTime parsed;
        if(en.Success&&DateTime.TryParse(en.Value,CultureInfo.GetCultureInfo("en-US"),DateTimeStyles.None,out parsed))return parsed.Date;
        var m=Regex.Match(raw, @"(?<!\d)(20\d{2})\s*[年/\-.]\s*(\d{1,2})\s*[月/\-.]\s*(\d{1,2})(?!\d)");
        if(!m.Success)return DateTime.MinValue;
        DateTime ret;
        return DateTime.TryParseExact(m.Groups[1].Value+"-"+m.Groups[2].Value.PadLeft(2,'0')+"-"+m.Groups[3].Value.PadLeft(2,'0'),
            "yyyy-MM-dd",Inv,DateTimeStyles.None,out ret)?ret:DateTime.MinValue;
    }
    static int Index(int[] days,int sel,DateTime current,DateTime today){
        int ahead=(today.AddDays(35)-current).Days;
        if(sel<0||sel>=days.Length||days.Length>42||ahead<0||current<today||sel+ahead>=days.Length)return -1;
        if(days.Length<2)return -1;
        for(int i=0;i<days.Length;i++)if(current.AddDays(i-sel).Day!=days[i])return -1;
        return sel+ahead;
    }
    static bool Due(DateTime now,string last){
        return last!=Day(now) && (now.Hour>=10 || last!=Day(now.AddDays(-1)));
    }
    static bool Banner(string name){
        return name!=null && Regex.IsMatch(name,@"更新已暂停|已暂停更新|已暂停.*(?:直到|至)|updates?\s+paused|paused\s+until",RegexOptions.IgnoreCase);
    }
    static bool MatchingDates(DateTime status,DateTime picker,bool resume,bool check){
        return resume && !check && status!=DateTime.MinValue && status==picker;
    }
    // Retry only an empty or missing frame, before any selection.
    static bool ShouldReopen(int emptyReads,double seconds,bool sawContent,bool reopened,bool verifying){
        return !verifying && !sawContent && !reopened && emptyReads>=3 && seconds>=8;
    }
    static void Test(){
        var begin=new DateTime(2024,1,1);
        for(int i=0;i<3660;i++){
            var now=begin.AddDays(i);
            var ds=Enumerable.Range(0,36).Select(n=>now.AddDays(n).Day).ToArray();
            for(int j=0;j<=35;j++)Assert(Index(ds,j,now.AddDays(j),now)==35,"跨月定位不正确");
            ds[6]=0;Assert(Index(ds,34,now.AddDays(34),now)==-1,"未拒绝中断的序列");
            Assert(Index(ds,-1,now,now)==-1&&Index(ds,0,now.AddDays(36),now)==-1,"未拒绝缺失的选中日期或缩短请求");
        }
        var t=new DateTime(2026,12,13);
        Assert(ParseDay("更新已暂停，直到 2027/1/17 为止")==t.AddDays(35)&&ParseDay("2027年1月17日")==t.AddDays(35),"日期解析错误");
        Assert(ParseDay("2027/02/29")==DateTime.MinValue && !Banner("暂停更新") && Banner("更新已暂停，直到 2027/1/17 为止"),"状态识别错误");
        Assert(!Due(t.AddHours(10),Day(t))&&!Due(t,Day(t.AddDays(-1)))&&Due(t.AddHours(10),Day(t.AddDays(-1)))&&Due(t,Day(t.AddDays(-2))),"时间判定错误");
        Assert(ParseDay("\u200e2027\u200f/\u200e1\u200e/\u200e17\u200e")==t.AddDays(35),"方向符号处理失败");
        Assert(MatchingDates(t,t,true,false) && !MatchingDates(t,t.AddDays(1),true,false) &&
            !MatchingDates(t,t,false,false) && !MatchingDates(t,t,true,true) &&
            !MatchingDates(DateTime.MinValue,DateTime.MinValue,true,false),"页面交叉核验错误");
        Assert(!ShouldReopen(2,9,false,false,false) && !ShouldReopen(4,7,false,false,false) &&
            ShouldReopen(5,10,false,false,false) && !ShouldReopen(5,10,true,false,false) &&
            !ShouldReopen(5,10,false,true,false) && !ShouldReopen(5,10,false,false,true),"空窗口重试条件错误");
        var failureDay=t.AddDays(1);
        Assert(Due(failureDay.AddHours(10),Day(t)) && Day(failureDay.AddDays(35))=="2027-01-18" &&
            Index(Enumerable.Range(0,36).Select(n=>failureDay.AddDays(n).Day).ToArray(),34,t.AddDays(35),failureDay)==35,
            "跨年补跑测试失败");
        CheckXML(TaskXML(t),true);
    }

    // Only the genuine Windows Settings process is considered. No pixel clicks or key simulation.
    [DllImport("user32.dll",SetLastError=true)]static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")]static extern bool CloseDesktop(IntPtr d);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr hwnd,int command);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr hwnd);
    delegate bool ChildCallback(IntPtr hwnd,IntPtr param);
    [DllImport("user32.dll")]static extern bool EnumChildWindows(IntPtr parent,ChildCallback cb,IntPtr param);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    static bool Unlocked(){IntPtr d=OpenInputDesktop(0,false,0x0100);if(d==IntPtr.Zero)return false;CloseDesktop(d);return true;}
    static bool Genuine(int id){
        try {
            using(var p=Process.GetProcessById(id)){
                if(!p.ProcessName.Equals("SystemSettings",StringComparison.OrdinalIgnoreCase))return false;
                return p.MainModule.FileName.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),@"ImmersiveControlPanel\SystemSettings.exe"),StringComparison.OrdinalIgnoreCase);
            }
        }catch{return false;}
    }
    static IUIAutomation api;
    static IUIAutomation UI {get{if(api==null)api=(IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("e22ad333-b25f-460c-83d0-0581107395c9")));return api;}}
    static List<A> Find(A parent,int scope,IUIAutomationCondition condition){
        var ar=parent.FindAll((TreeScope)scope,condition);var v=new List<A>();
        if(ar!=null){int n=ar.Length;for(int i=0;i<n;i++)v.Add(ar.GetElement(i));}
        return v;
    }
    static bool IsSettings(int pid){
        try{using(var p=Process.GetProcessById(pid))return p.ProcessName.Equals("SystemSettings",StringComparison.OrdinalIgnoreCase);}
        catch{return false;}
    }
    static bool dayNote=false;
    static List<A> Windows(int pid){
        var rs=new List<A>();
        foreach(A w in Find(UI.GetRootElement(),2,UI.CreateTrueCondition())){
            try{
                int owner=w.CurrentProcessId;
                if(pid>0 && pid==owner){rs.Add(w);continue;}
                if(IsSettings(owner)||(w.CurrentClassName=="ApplicationFrameWindow" && (w.CurrentName=="设置"||w.CurrentName=="Settings")))rs.Add(w);
            }catch(COMException){}
        }
        return rs;
    }
    class Page{public A win,picker;public int pid;public DateTime current;public IntPtr frame;}
    static string Value(A p){
        try{var v=p.GetCurrentPattern(10002) as IUIAutomationValuePattern;return v!=null?v.CurrentValue:p.CurrentName;}
        catch(COMException){return p.CurrentName;}
    }
    // Some Settings pages expose their controls through the child HWND only.
    static List<A> SettingsContent(A frame,IntPtr hwnd,out A content){
        content=frame;
        var items=Find(frame,4,UI.CreateTrueCondition());
        if(items.Count!=0 || hwnd==IntPtr.Zero)return items;
        var children=new List<IntPtr>();
        EnumChildWindows(hwnd,delegate(IntPtr h,IntPtr unused){
            int id;GetWindowThreadProcessId(h,out id);
            if(id!=0 && Genuine(id))children.Add(h);
            return children.Count<12;
        },IntPtr.Zero);
        foreach(var h in children){
            try{
                var child=UI.ElementFromHandle(h);
                if(child==null||!Genuine(child.CurrentProcessId))continue;
                var tree=Find(child,4,UI.CreateTrueCondition());
                if(tree.Count>items.Count){items=tree;content=child;}
                if(tree.Count>15)break;
            }catch(COMException){}
        }
        if(items.Count>0)Log("从系统设置子窗口读到 "+items.Count+" 个控件。");
        return items;
    }
    static Page ReadPage(ref bool sawContent,ref string status){
        var wins=Windows(-1);
        status=wins.Count==0?"未找到设置窗口":"设置窗口未显示更新控件";
        foreach(var w in wins){
            var hwnd=w.CurrentNativeWindowHandle;
            A content;
            var all=SettingsContent(w,hwnd,out content);
            if(all.Count==0){
                status="设置窗口为空，最小化="+(hwnd!=IntPtr.Zero && IsIconic(hwnd));
                continue;
            }
            sawContent=true;
            status="已读到 "+all.Count+" 个控件，等待 Windows 更新页面";
            var banners=new List<A>();var buttons=new List<A>();
            var candidates=new List<A>();var actions=new List<A>();
            foreach(A b in all){
                string id=b.CurrentAutomationId??"";
                int type=b.CurrentControlType;
                if(type==50020 && Regex.IsMatch(id,@"^SystemSettings_MusUpdate_UpdateStatus\d*_DescriptionTextBlock$") && Banner(b.CurrentName))banners.Add(b);
                if(type==50000 && Regex.IsMatch(id,@"^SystemSettings_MusUpdate_UpdateActionButton\d*_Button$"))actions.Add(b);
                if(type==50000 && Regex.IsMatch(id,@"^SystemSettings_MusUpdate_PauseUpdate\d*_Button$"))buttons.Add(b);
                if((b.CurrentClassName??"").IndexOf("CalendarDatePicker",StringComparison.OrdinalIgnoreCase)>=0)candidates.Add(b);
            }
            if(buttons.Count>0)candidates=buttons;
            if(candidates.Count!=1 || actions.Count!=1)continue;
            var p=candidates[0];int pid=p.CurrentProcessId;
            if(!Genuine(pid) || actions[0].CurrentProcessId!=pid)continue;
            string action=actions[0].CurrentName??"";
            bool resume=action=="继续更新"||action=="恢复更新"||action=="Resume updates";
            bool check=action=="检查更新"||action=="Check for updates";
            var value=ParseDay(Value(p));if(value==DateTime.MinValue)value=ParseDay(p.CurrentName);
            var bannerDate=banners.Count==1 && banners[0].CurrentProcessId==pid ? ParseDay(banners[0].CurrentName) : DateTime.MinValue;
            status="主标题 "+Day(bannerDate)+"，日历 "+Day(value)+"，继续更新="+resume+"，检查更新="+check;
            if(MatchingDates(bannerDate,value,resume,check))
                return new Page{win=content,picker=p,pid=pid,current=bannerDate,frame=hwnd};
            if(check && banners.Count==0 && value==DateTime.MinValue && !Banner(p.CurrentName) && buttons.Count==1)
                return new Page{win=content,picker=p,pid=pid,current=DateTime.MinValue,frame=hwnd};
        }
        return null;
    }
    static Page WaitPage(DateTime expect){
        var sw=Stopwatch.StartNew();string why="",previous=null;
        bool sawContent=false,reopened=false;
        int emptyReads=0,unpausedPid=-1;
        double unpausedSince=0;
        bool verifying=expect!=DateTime.MinValue;
        do{
            if(!Unlocked())throw new OperationCanceledException("桌面已锁定，解锁后补跑。");
            try{
                var pg=ReadPage(ref sawContent,ref why);
                if(previous!=why){Log(why);previous=why;}
                if(pg!=null && pg.current!=DateTime.MinValue && (!verifying || pg.current==expect))return pg;
                if(pg!=null && pg.current==DateTime.MinValue && !verifying){
                    if(unpausedPid!=pg.pid){unpausedPid=pg.pid;unpausedSince=sw.Elapsed.TotalSeconds;}
                    if(sw.Elapsed.TotalSeconds-unpausedSince>=6){
                        if(PauseHint().Length==0)return pg;
                        why="系统仍记录暂停日期，等待设置页面同步";
                    }
                }else unpausedPid=-1;
            }catch(COMException e){why="设置页面暂时不可用 (0x"+e.HResult.ToString("X8")+")";unpausedPid=-1;}
            if(!sawContent)emptyReads++;
            if(ShouldReopen(emptyReads,sw.Elapsed.TotalSeconds,sawContent,reopened,verifying)){
                if(!Unlocked())throw new OperationCanceledException("桌面已锁定，解锁后补跑。");
                Log("设置窗口持续为空或已消失，重新打开 Windows 更新一次。");
                reopened=true;api=null;OpenUpdatePage();sw.Restart();
            }
            Thread.Sleep(600);
        }while(sw.Elapsed.TotalSeconds<25);
        throw new InvalidOperationException((verifying?"未能复核选定日期 "+Day(expect):"读取暂停日期超时，未选择日期")+"。"+why+"。");
    }
    class Cell{public int day;public bool selected,enabled;public double x,y;public IUIAutomationSelectionItemPattern act;}
    static Cell Target(Page page,DateTime today,bool probe){
        var cells=new List<Cell>();var viewers=new List<A>{page.win};
        viewers.AddRange(Windows(page.pid).Where(w=>w.CurrentProcessId==page.pid && UI.CompareElements(w,page.win)==0));
        var marked=new HashSet<string>();
        foreach(A win in viewers){
            var gridDays=Find(win,4,UI.CreateOrCondition(UI.CreatePropertyCondition(30012,"CalendarViewDayItem"),UI.CreatePropertyCondition(30003,50029)));
            foreach(A item in gridDays){
                if(!(item.CurrentClassName??"").Contains("Calendar"))continue;
                if(item.CurrentProcessId!=page.pid)continue;
                var rc=item.CurrentBoundingRectangle;
                if(rc.right<=rc.left||rc.bottom<=rc.top||item.CurrentIsOffscreen!=0)continue;
                string label=item.CurrentName??"";
                var dt=ParseDay(label);var d=Regex.Match(label,@"(?<!\d)([0-3]?\d)(?!\d)");
                if(dt==DateTime.MinValue&&!d.Success)continue;
                int day=dt==DateTime.MinValue?int.Parse(d.Groups[1].Value,Inv):dt.Day;
                var pat=item.GetCurrentPattern(10010) as IUIAutomationSelectionItemPattern;
                if(pat==null)continue;
                string coord=rc.top+"#"+rc.left;
                if(!marked.Add(coord))continue;
                cells.Add(new Cell{day=day,x=rc.left,y=rc.top,selected=pat.CurrentIsSelected!=0,enabled=item.CurrentIsEnabled!=0,act=pat});
            }
        }
        cells=cells.OrderBy(c=>Math.Round(c.y)).ThenBy(c=>c.x).ToList();
        if(!dayNote && cells.Count>0){Log("日历共 "+cells.Count+" 项，选中项 "+cells.Count(c=>c.selected)+"，日号 "+string.Join(",",cells.Select(c=>c.day)));dayNote=true;}
        if(cells.Count<2)return null;
        if(cells.Count(c=>c.selected)!=1){
            if(cells.Count(c=>c.selected)!=0 || cells.Count!=36 || !cells.Select(c=>c.day).SequenceEqual(Enumerable.Range(0,36).Select(i=>today.AddDays(i).Day)))return null;
            cells[(page.current-today).Days].selected=true;
        }
        int pos=cells.FindIndex(c=>c.selected);
        int index=Index(cells.Select(c=>c.day).ToArray(),pos,page.current,today);
        if(index<0||!cells[index].enabled||(!probe && cells[index].selected))return null;
        // At least two consecutive dates and a selected anchor with the exact date from the page.
        if(index-pos!=(today.AddDays(35)-page.current).Days)return null;
        return cells[index];
    }
    static void CheckCurrent(Page page,DateTime today){
        for(int i=0;i<4;i++){
            Assert(Unlocked() && DateTime.Today==today,"桌面已锁定或日期已变更，本次跳过。");
            var date=ParseDay(Value(page.picker));
            if(date==DateTime.MinValue)date=ParseDay(page.picker.CurrentName);
            if(date==page.current)return;
            if(date!=DateTime.MinValue)break;
            Thread.Sleep(200);
        }
        throw new InvalidOperationException("暂停日期已变更或无法读取，本次跳过。");
    }
    static Cell GetDay(Page page,DateTime today,bool probe){
        Assert(page.current>=today && page.current<=today.AddDays(35),"暂停范围异常。");
        var opener=page.picker.GetCurrentPattern(10000) as IUIAutomationInvokePattern;
        Assert(page.picker.CurrentIsEnabled!=0 && opener!=null,"暂停日历不可用。");
        CheckCurrent(page,today);
        opener.Invoke();
        var sw=Stopwatch.StartNew();
        do{
            Thread.Sleep(500);
            try{var c=Target(page,today,probe);if(c!=null)return c;}
            catch(COMException){}
        }while(sw.Elapsed.TotalSeconds<12);
        throw new InvalidOperationException("无法核对日历的选中项、连续日号和目标日期。未点击任何日期。");
    }
    static void SaveSuccess(DateTime today){File.WriteAllText(Stamp,Day(today),Encoding.UTF8);}
    static void OpenUpdatePage(){Process.Start(new ProcessStartInfo("ms-settings:windowsupdate"){UseShellExecute=true});}
    static string Extend(bool first){
        DateTime today=DateTime.Today;var target=today.AddDays(35);
        bool wasOpen=Windows(-1).Count>0;
        Log("WinPause35 1.0.1 开始核对系统日期，模式="+(first?"手动":"自动")+"，原有设置窗口="+wasOpen+"。");
        OpenUpdatePage();
        Thread.Sleep(1700);
        var pg=WaitPage(DateTime.MinValue);
        if(pg.current==DateTime.MinValue){
            if(first)throw new InvalidOperationException("系统当前未暂停。请先手动选定暂停日期，再启动程序。");
            File.WriteAllText(Stamp,"manual",Encoding.UTF8);Log("已恢复更新，关闭自动延期。需要时先手动暂停，再双击程序恢复自动延期。");return "已恢复更新，未操作。";
        }
        Log("Windows 更新主页显示暂停至 "+Day(pg.current)+"，本次目标 "+Day(target));
        Assert(pg.current>=today,"暂停已到期，未重新开启。");
        bool changed=pg.current<target;
        if(changed||first&&pg.current==target){
            var chosen=GetDay(pg,today,!changed);
            if(changed){
                CheckCurrent(pg,today);
                Assert(chosen.act.CurrentIsSelected==0,"日历选中项已变更，未操作。");
                // On WinUI's single-selection calendar AddToSelection activates an unselected day.
                // Avoid clearing the current selection first, which could momentarily resume updates.
                chosen.act.AddToSelection();
                Thread.Sleep(1200);
                pg=WaitPage(target);
                Thread.Sleep(750);
                pg=WaitPage(target);
            }else{
                Assert(chosen.selected,"日历选中日和暂停状态不一致。");
                Log("日历验证通过，现有日期已是上限，未缩短原暂停期。");
            }
        }
        Assert(pg.current>=target,"未确认延期生效。");
        string txt=(changed?"已延长并回读至 ":"已核对，暂停至 ")+Day(pg.current);
        Log(txt);
        if(!first)SaveSuccess(today);
        if(!wasOpen && !first){
            var h=pg.frame;
            if(h!=IntPtr.Zero && GetForegroundWindow()==h) ShowWindowAsync(h,6);
        }
        return txt;
    }

    static string PauseHint(){
        try{
            using(var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsUpdate\UpdatePolicy\PolicyState",false)){
                if(key==null)return "";
                DateTimeOffset quality,feature;
                if(Convert.ToInt32(key.GetValue("QualityUpdatesPaused"))==1 && Convert.ToInt32(key.GetValue("FeatureUpdatesPaused"))==1 &&
                    DateTimeOffset.TryParse(Convert.ToString(key.GetValue("PauseQualityUpdatesEndTime")),Inv,DateTimeStyles.AssumeUniversal,out quality) &&
                    DateTimeOffset.TryParse(Convert.ToString(key.GetValue("PauseFeatureUpdatesEndTime")),Inv,DateTimeStyles.AssumeUniversal,out feature) &&
                    quality.LocalDateTime.Date==feature.LocalDateTime.Date && quality.LocalDateTime>DateTime.Now && feature.LocalDateTime>DateTime.Now)
                    return "\r\n系统记录的暂停日期为 "+Day(quality.LocalDateTime)+"，请以设置页面为准。";
            }
        }catch{}
        return "";
    }
    // A daily warning must not keep the scheduled task and mutex alive indefinitely.
    sealed class Notice : Form {
        protected override bool ShowWithoutActivation {get{return true;}}
        public Notice(string msg){
            Text=Title;
            StartPosition=FormStartPosition.CenterScreen;
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=false;MinimizeBox=false;
            AutoScaleMode=AutoScaleMode.Font;
            AutoSize=true;AutoSizeMode=AutoSizeMode.GrowAndShrink;
            var body=new Label{AutoSize=true,Text=msg,UseMnemonic=false,
                Padding=new Padding(18),MaximumSize=new System.Drawing.Size(510,0)};
            Controls.Add(body);
        }
    }
    static void Notify(string msg){
        using(var notice=new Notice(msg+"\r\n\r\n详情见程序旁的运行记录。此提示将在 12 秒后关闭。"))
        using(var timer=new System.Windows.Forms.Timer{Interval=12000}){
            timer.Tick+=delegate{timer.Stop();notice.Close();};
            timer.Start();Application.Run(notice);
        }
    }
    static void Info(string msg){MessageBox.Show(msg,Title,MessageBoxButtons.OK,MessageBoxIcon.Information,MessageBoxDefaultButton.Button1,MessageBoxOptions.DefaultDesktopOnly);}
    static int Run(string mode){
        if(mode=="--self-test"){Test();return 0;}
        if(mode=="--xml"){Test();File.WriteAllText(Path.Combine(Dir,"task-test.xml"),TaskXML(DateTime.Now),Encoding.Unicode);return 0;}
        if(mode=="--daily"){
            string last=File.Exists(Stamp)?File.ReadAllText(Stamp).Trim():"";
            if(last=="manual"||!Due(DateTime.Now,last))return 0;
            if(!Unlocked()){Log("桌面锁定，待解锁后补跑。");return 0;}
            try{Extend(false);}catch(OperationCanceledException ex){Log(ex.Message);}
            return 0;
        }
        Test();
        dynamic folder=Folder();
        dynamic existing=FindTask(folder);
        if(mode=="--install"){
            // No GUI calls from unattended setup. Windows Settings must already be paused.
            if(existing!=null){CheckXML((string)existing.Xml,true);Log("任务已存在，已核对。");return 0;}
            Register(folder);return 0;
        }
        if(existing!=null){
            string note="任务已注册"+((bool)existing.Enabled?"":"（已禁用）")+"。\r\n下次计划时间  "+((DateTime)existing.NextRunTime).ToString("yyyy-MM-dd HH:mm",Inv)+
                "\r\n\r\n是    立即核验日期，并恢复自动延期\r\n否    移除本程序的任务，保留当前暂停日期\r\n取消    不更改";
            var confirm=MessageBox.Show(note,Title,MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button3);
            if(confirm==DialogResult.Cancel)return 0;
            if(confirm==DialogResult.No){
                if(MessageBox.Show("确定移除“"+Title+"”任务？不会恢复更新或重启。",Title,MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return 0;
                CheckXML((string)folder.GetTask(Title).Xml,false);
                folder.DeleteTask(Title,0);
                if(FindTask(folder)!=null)throw new InvalidOperationException("任务仍在，请在任务计划程序核实。");
                Log("已移除自动延期任务，保留当前暂停日期。");Info("已移除任务。Windows 当前的暂停截止日期保持不变。");return 0;
            }
            CheckXML((string)existing.Xml,true);
        }
        Assert(Unlocked(),"请在登录并解锁后双击运行。");
        string read=Extend(true);
        SaveSuccess(DateTime.Today);
        string summary;
        if(existing==null)summary=Register(folder);
        else{existing.Enabled=true;CheckXML((string)folder.GetTask(Title).Xml,true);summary="已核对任务，每天 10:00 执行。";}
        Info(read+"。\r\n"+summary+"\r\n\r\n手动继续更新后，程序不会重新暂停。需要重新启用时，先手动暂停再双击本程序。请保留程序位置，每月安排时间安装安全补丁。");
        return 0;
    }
    [MTAThread] static int Main(string[] args){
        string mode=args.Length>0?args[0]:"";
        if(mode!="" && mode!="--daily" && mode!="--self-test" && mode!="--xml" && mode!="--install")return 2;
        bool created;
        using(var guard=new Mutex(true,@"Local\WinPause35.Calendar."+Sid,out created)){
            if(!created)return 3;
            try{
                return Run(mode);
            }catch(Exception e){
                string reason=e.Message+" (0x"+e.HResult.ToString("X8")+")"+(mode=="--daily"?PauseHint():"");
                try{Log("未完成 "+mode+"  "+reason+" "+e.StackTrace);}catch{}
                if(mode=="--daily"){
                    try{if(Unlocked())Notify("今天未能确认延期，下次解锁或登录时会再试。\r\n"+reason);}catch{}
                }else if(mode==""){
                    MessageBox.Show("未能完成核验或安装。\r\n"+reason+
                        "\r\n\r\n请检查“设置 → Windows 更新”的实际暂停日期。运行记录位于程序同一文件夹。",Title,MessageBoxButtons.OK,MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button1,MessageBoxOptions.DefaultDesktopOnly);
                }
                return 1;
            }finally{guard.ReleaseMutex();}
        }
    }
}
