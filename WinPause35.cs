// WinPause35 1.1.0. The existing scheduled task calls the x64 Windows executable with --daily.
// Build with .NET Framework 4.8: csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:WinPause35-v3.exe WinPause35.cs
// The registry fields are an undocumented Windows preference, not a service acknowledgement.
// The program never initiates a scan or opens Settings. It never writes to UpdatePolicy.
using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("Windows 更新自动延期")]
[assembly: AssemblyDescription("WinPause35 纯后台版。只处理仍处于暂停状态的现有任务。")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

internal static class WinPause {
    const string Version="1.1.0";
    const string MutexPrefix=@"Local\WinPause35.Calendar.";
    const string UxPath=@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
    const string PolicyPath=@"SOFTWARE\Microsoft\WindowsUpdate\UpdatePolicy\PolicyState";
    const string StatusPath=@"SOFTWARE\Microsoft\WindowsUpdate\UpdatePolicy\Settings";
    const string UtcFormat="yyyy-MM-dd'T'HH:mm:ss'Z'";
    const string DayFormat="yyyy-MM-dd";
    const int OK=0, Error=1, Invalid=2, Busy=3, Pending=10, Hold=11;
    static readonly string[] Ends={"PauseFeatureUpdatesEndTime","PauseQualityUpdatesEndTime","PauseUpdatesExpiryTime"};
    static readonly string[] Begins={"PauseFeatureUpdatesStartTime","PauseQualityUpdatesStartTime","PauseUpdatesStartTime"};
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static readonly string Dir=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    static readonly UTF8Encoding Utf=new UTF8Encoding(true,true);

    static string Day(DateTime local){return local.ToString(DayFormat,Inv);}
    static string Utc(DateTime utc){return utc.ToString(UtcFormat,Inv);}
    static void Require(bool valid,string message){if(!valid)throw new InvalidOperationException(message);}
    static DateTime ParseUtc(string raw){
        DateTime d;
        Require(DateTime.TryParseExact(raw,UtcFormat,Inv,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out d),"日期缺失或格式变化，跳过。");
        return d;
    }
    static DateTime ParseDay(string raw){
        DateTime day;
        Require(DateTime.TryParseExact(raw,DayFormat,Inv,DateTimeStyles.None,out day),"本地日期记录无效，跳过。");
        return day;
    }
    static DateTime LocalDay(string raw){return ParseUtc(raw).ToLocalTime().Date;}
    static string Sha(string text){
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","");
    }
    static void Log(string msg){
        File.AppendAllText(Path.Combine(Dir,"运行记录.txt"),
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",Inv)+"   WinPause35 "+Version+"  "+msg.Replace("\r"," ").Replace("\n"," ")+Environment.NewLine,Utf);
    }
    static void AtomicText(string file,string text){
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                byte[] data=Utf.GetBytes(text);
                stream.Write(data,0,data.Length);
                stream.Flush(true);
            }
            // Antivirus, indexers and other readers may hold an unshareable handle briefly.
            // Only retry file I/O. A retry must never repeat a registry commit.
            for(int attempt=0;;attempt++){
                try{
                    if(File.Exists(temp)){
                        if(File.Exists(file))File.Replace(temp,file,null);
                        else File.Move(temp,file);
                    }
                    Require(File.ReadAllText(file,Utf)==text,"未能核对状态文件。");
                    break;
                }catch(IOException e){
                    int rc=e.HResult & 0xffff;
                    if(attempt>=5 || (rc!=32 && rc!=33 && rc!=1175 && rc!=1176 && rc!=1177))throw;
                    Thread.Sleep(50<<attempt);
                }
            }
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }

    // A single receipt is persisted before the commit. Repeated wake/login calls
    // only observe this exact request until an independent source agrees.
    internal sealed class Receipt {
        internal string State,Requested,Start,Before,Target;
        internal string Pack(){
            string body=String.Join("|","WinPause35-1.1",State,Requested,Start,Before,Target);
            return body+"|"+Sha(body);
        }
        internal static Receipt Parse(string data){
            string[] a=data.Split('|');
            Require(a.Length==7 && a[0]=="WinPause35-1.1","未识别的延期记录。");
            var r=new Receipt{State=a[1],Requested=a[2],Start=a[3],Before=a[4],Target=a[5]};
            Require(data==r.Pack(),"延期记录校验失败。");
            Require(r.State=="pending" || r.State=="confirmed" || r.State=="restored" || r.State=="held","未知的延期状态。");
            DateTime d=ParseDay(r.Requested),target=ParseUtc(r.Target),before=ParseUtc(r.Before);
            Require(target.ToLocalTime().Date==d.AddDays(35) && before<target &&
                    before.ToLocalTime().Date>=d && ParseUtc(r.Start)<before,"延期记录日期关系异常。");
            return r;
        }
    }
    internal sealed class Snapshot {
        internal string UxStart,UxEnd,PolicyStart,PolicyEnd;
        internal bool Paused;
        internal bool InSync {get{return Paused && UxStart==PolicyStart && UxEnd==PolicyEnd;}}
        internal bool Same(Snapshot other){
            return Paused==other.Paused && UxStart==other.UxStart && UxEnd==other.UxEnd &&
                PolicyStart==other.PolicyStart && PolicyEnd==other.PolicyEnd;
        }
        internal string Summary(){
            return !Paused ? "未能确认质量和功能更新均处于暂停状态。" : "设置截止="+UxEnd+"，策略截止="+PolicyEnd+"。";
        }
    }
    internal interface IState {
        Snapshot Read();
        string Last();
        string Load();
        void Save(Receipt r);
        void Success(string day);
        void Write(Snapshot source,string newEnd);
        void Note(string message);
    }

    // Only the three existing end timestamps in the 64-bit UX branch are writable.
    // Open all prerequisite registry keys in the same short transaction to
    // reject stale observations. No change is committed after a conflict.
    [DllImport("KtmW32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle CreateTransaction(IntPtr attr,IntPtr id,uint options,uint level,uint flags,uint timeout,string description);
    [DllImport("KtmW32.dll",SetLastError=true,ExactSpelling=true)]
    static extern bool CommitTransaction(SafeFileHandle tx);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int RegOpenKeyTransactedW(IntPtr root,string subkey,int options,int access,out SafeRegistryHandle key,SafeFileHandle tx,IntPtr extended);
    static readonly IntPtr LocalMachine=new IntPtr(unchecked((int)0x80000002));
    static RegistryKey OpenTransacted(SafeFileHandle tx,IntPtr root,string path,bool writable){
        SafeRegistryHandle key;
        int rc=RegOpenKeyTransactedW(root,path,0,0x0100|0x0001|(writable?0x0002:0),out key,tx,IntPtr.Zero);
        if(rc!=0)throw new Win32Exception(rc);
        try{return RegistryKey.FromHandle(key,RegistryView.Registry64);}
        catch{key.Dispose();throw;}
    }
    static string CommonDate(RegistryKey k,string[] names,int count){
        string common=null;
        for(int i=0;i<count;i++){
            string value=k.GetValue(names[i],null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            Require(value!=null && k.GetValueKind(names[i])==RegistryValueKind.String,"缺少标准日期字段。");
            ParseUtc(value);
            Require(i==0 || value==common,"同组日期不一致，等待 Windows 同步。");
            common=value;
        }
        return common;
    }
    static bool One(RegistryKey k,string name){
        object value=k.GetValue(name);
        return value is int && (int)value==1;
    }
    static Snapshot ReadFields(RegistryKey ux,RegistryKey policy,RegistryKey status){
        Require(ux!=null && policy!=null && status!=null,"Windows 更新状态不可用。");
        var s=new Snapshot();
        s.Paused=One(policy,"QualityUpdatesPaused") && One(policy,"FeatureUpdatesPaused") &&
                 One(status,"PausedQualityStatus") && One(status,"PausedFeatureStatus");
        if(!s.Paused)return s;
        s.UxStart=CommonDate(ux,Begins,3);
        s.UxEnd=CommonDate(ux,Ends,3);
        s.PolicyStart=CommonDate(policy,Begins,2);
        s.PolicyEnd=CommonDate(policy,Ends,2);
        return s;
    }
    static Snapshot ReadWindows(){
        using(var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
        using(var ux=h.OpenSubKey(UxPath,false))
        using(var policy=h.OpenSubKey(PolicyPath,false))
        using(var status=h.OpenSubKey(StatusPath,false)){
            return ReadFields(ux,policy,status);
        }
    }

    // No partial write is allowed. A failed transaction is closed without a commit.
    static void Transaction(Snapshot before,string end,bool rollback,bool commit){
        using(var tx=CreateTransaction(IntPtr.Zero,IntPtr.Zero,0,0,0,5000,null)){
            if(tx==null || tx.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            using(var ux=OpenTransacted(tx,LocalMachine,UxPath,true))
            using(var policy=OpenTransacted(tx,LocalMachine,PolicyPath,false))
            using(var status=OpenTransacted(tx,LocalMachine,StatusPath,false)){
                var actual=ReadFields(ux,policy,status);
                Require(actual.Paused && actual.Same(before) && actual.UxStart==actual.PolicyStart,"写入前系统状态发生变化，已取消。");
                DateTime now=DateTime.UtcNow,desired=ParseUtc(end);
                Require(ParseUtc(actual.UxEnd)>now && ParseUtc(actual.PolicyEnd)>now &&
                        ParseUtc(actual.UxStart)<=now && desired>now,"暂停已结束或时钟异常，未改动。");
                if(rollback){
                    Require(desired<ParseUtc(actual.UxEnd) && actual.PolicyEnd==end,"原策略已改变，不回写过期记录。");
                }else{
                    Require(actual.InSync && desired>ParseUtc(actual.UxEnd) && desired<=now.AddDays(35) &&
                        desired.ToLocalTime().Date==now.ToLocalTime().Date.AddDays(35),"目标日期不适合延期。");
                }
                if(commit){
                    foreach(string name in Ends)ux.SetValue(name,end,RegistryValueKind.String);
                    Require(CommonDate(ux,Ends,3)==end,"事务内回读失败，已取消。");
                }
            }
            if(commit && !CommitTransaction(tx))throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
    sealed class WindowsState:IState {
        readonly string stamp=Path.Combine(Dir,"last-ok.txt");
        readonly string receipt=Path.Combine(Dir,"延期状态.txt");
        public Snapshot Read(){return ReadWindows();}
        public string Last(){return File.Exists(stamp)?File.ReadAllText(stamp,Utf).Trim():"";}
        public string Load(){return File.Exists(receipt)?File.ReadAllText(receipt,Utf).Trim():"";}
        public void Save(Receipt r){
            string valid=r.Pack();Receipt.Parse(valid);
            AtomicText(receipt,valid);
        }
        public void Success(string day){AtomicText(stamp,day);}
        public void Write(Snapshot s,string d){Transaction(s,d,ParseUtc(d)<ParseUtc(s.UxEnd),true);}
        public void Note(string message){Log(message);}
    }
    static bool Due(DateTime local,string last){
        if(last=="manual")return false;
        if(last!=""){
            DateTime prev=ParseDay(last);
            if(prev>=local.Date)return false;
            if(local.Hour<10 && prev==local.Date.AddDays(-1))return false;
        }
        return true;
    }
    static int Stop(IState disk,string why){
        disk.Note("未改动。"+why);
        return Hold;
    }
    static int Discard(IState disk,Receipt r,string why){
        r.State="held";disk.Save(r);
        return Stop(disk,why);
    }
    static int Acknowledge(IState disk,Receipt r,Snapshot s){
        Require(s.InSync && s.UxEnd==r.Target && s.UxStart==r.Start,"核对不符。");
        // The original request day is the success marker, never the later observation day.
        disk.Success(r.Requested);
        r.State="confirmed";
        disk.Save(r);
        disk.Note("已核验 "+r.Requested+" 的请求，设置和策略一致，暂停至 "+Day(LocalDay(r.Target))+"。");
        return OK;
    }
    static int Resolve(IState disk,Receipt r,Snapshot s,DateTime utc,bool undo){
        if(!s.Paused)return Discard(disk,r,"已恢复更新或暂停状态不可确认，停止追踪旧请求。");
        if(s.UxStart!=r.Start || s.PolicyStart!=r.Start)
            return Discard(disk,r,"暂停起始时间已改变，保留当前设置。");
        if(ParseUtc(r.Target)<=utc || ParseUtc(s.UxEnd)<=utc || ParseUtc(s.PolicyEnd)<=utc)
            return Discard(disk,r,"暂停已到期，保留现状。");
        if(s.InSync && s.UxEnd==r.Target){
            if(undo)return Stop(disk,"系统策略已确认新日期，不用旧记录覆盖。");
            return Acknowledge(disk,r,s);
        }
        if(s.InSync && s.UxEnd==r.Before){
            r.State="restored";disk.Save(r);
            disk.Note("日期仍为原值 "+r.Before+"，没有重复写入。");
            return undo?OK:Hold;
        }
        if(s.UxEnd!=r.Target || s.PolicyEnd!=r.Before)
            return Discard(disk,r,"检测到外部日期变更，未覆盖。");
        if(undo){
            Require(ParseUtc(r.Before)>utc,"原截止日已过，无法恢复。");
            disk.Note("准备撤回尚未同步的请求，原截止="+r.Before+"。");
            disk.Write(s,r.Before);
            Snapshot restored=disk.Read();
            Require(restored.InSync && restored.UxStart==r.Start && restored.UxEnd==r.Before,
                    "回滚后未确认原日期，保留核验记录。");
            r.State="restored";disk.Save(r);
            disk.Note("已撤回待核验请求，设置和策略均为 "+r.Before+"。");
            return OK;
        }
        disk.Note("待系统同步。"+s.Summary()+"未记为成功，不重复写入。");
        return Pending;
    }
    static int Run(IState disk,string mode,DateTime utc){
        DateTime local=utc.ToLocalTime();
        var s=disk.Read();
        if(mode=="--status"){
            disk.Note("只读检查。"+s.Summary());
            return !s.Paused?Hold:(s.InSync?OK:Pending);
        }
        Require(mode=="--daily" || mode=="--verify" || mode=="--rollback-pending","参数无效。");
        string history=disk.Load();
        var prev=String.IsNullOrEmpty(history)?null:Receipt.Parse(history);
        bool undo=mode=="--rollback-pending";
        if(prev!=null && prev.State=="pending"){
            int code=Resolve(disk,prev,s,utc,undo);
            if(code!=OK || mode!="--daily" || prev.State!="confirmed")return code;
        }
        if(undo)return Stop(disk,"没有需要撤回的请求。");
        if(!s.Paused)return Stop(disk,"已恢复更新或暂停标志不全。");
        if(!s.InSync)return Stop(disk,"两处状态不一致。"+s.Summary());
        if(ParseUtc(s.UxStart)>utc || ParseUtc(s.UxEnd)<=utc || ParseUtc(s.UxEnd)<=ParseUtc(s.UxStart))
            return Stop(disk,"暂停期无效或已结束。");
        if(mode=="--verify"){disk.Note("没有待确认请求。"+s.Summary());return OK;}
        if(prev!=null){
            if(prev.State=="held" && s.UxStart==prev.Start)
                return Stop(disk,"上一笔请求后发生人工或系统变更，保留当前暂停期。");
            if(prev.State=="confirmed" && s.UxStart==prev.Start && s.UxEnd!=prev.Target)
                return Discard(disk,prev,"检测到已确认日期又被更改，尊重当前选择。");
            if(prev.State=="restored" && ParseDay(prev.Requested)>=local.Date)
                return Stop(disk,"今天的请求已撤回，不再重试。");
        }
        string last=disk.Last();
        if(!Due(local,last))return OK;
        var targetDay=local.Date.AddDays(35);
        if(LocalDay(s.UxEnd)>=targetDay){
            disk.Note("两处日期都已覆盖 "+Day(targetDay)+"，无需延长。");
            disk.Success(Day(local));
            return OK;
        }
        string target=Utc(utc.AddDays(35).AddSeconds(-30));
        if(LocalDay(target)!=targetDay)return Stop(disk,"跨日边界，等待下次检查。");
        var r=new Receipt{State="pending",Requested=Day(local),Start=s.UxStart,Before=s.UxEnd,Target=target};
        // The receipt permits recovery after a crash between commit and readback.
        disk.Save(r);
        disk.Note("准备延期。原截止="+r.Before+"，目标="+r.Target+"。");
        disk.Write(s,r.Target);
        return Resolve(disk,r,disk.Read(),utc,false);
    }

    // Self-test uses memory only. No live registry or schedule calls.
    sealed class Sim:IState {
        internal Snapshot Data;
        internal string Stamp="",Journal="";
        internal int Writes,Successes;
        internal bool FailSave,RejectCommit,SyncNow,ChangeAfterSave;
        internal Sim(string start,string end){
            Data=new Snapshot{Paused=true,UxStart=start,PolicyStart=start,UxEnd=end,PolicyEnd=end};
        }
        public Snapshot Read(){return Data;}
        public string Last(){return Stamp;}
        public string Load(){return Journal;}
        public void Save(Receipt r){
            if(FailSave)throw new IOException();
            Journal=Receipt.Parse(r.Pack()).Pack();
            if(ChangeAfterSave)Data=new Snapshot{Paused=false};
        }
        public void Success(string day){Stamp=day;Successes++;}
        public void Write(Snapshot source,string newEnd){
            if(RejectCommit || !source.Same(Data))throw new IOException();
            Writes++;Data.UxEnd=newEnd;
            if(SyncNow)Data.PolicyEnd=newEnd;
        }
        public void Note(string msg){}
    }
    static int SelfTest(){
        DateTime utc=new DateTime(2026,12,16,11,24,0,DateTimeKind.Local).ToUniversalTime();
        string start=Utc(utc.AddDays(-3)),end=Utc(utc.AddDays(34)),target=Utc(utc.AddDays(35).AddSeconds(-30));
        Func<Sim> fresh=()=>new Sim(start,end);
        Func<Sim,int> daily=x=>Run(x,"--daily",utc);
        int n=0;
        Action<bool> test=ok=>{n++;Require(ok,"自检失败 "+n);};
        var m=fresh();
        test(daily(m)==Pending && m.Writes==1 && m.Data.UxEnd==target && m.Successes==0);
        test(daily(m)==Pending && m.Writes==1);
        test(Run(m,"--daily",utc.AddDays(1))==Pending && m.Writes==1 && m.Stamp=="");
        test(Run(m,"--status",utc)==Pending && m.Successes==0);
        m.Data.PolicyEnd=target;
        test(Run(m,"--verify",utc.AddDays(1))==OK && m.Stamp=="2026-12-16");
        test(daily(m)==OK && m.Writes==1);
        test(Run(m,"--daily",utc.AddDays(1))==Pending && m.Writes==2);
        m=fresh();daily(m);
        test(Run(m,"--rollback-pending",utc)==OK && m.Writes==2 && m.Data.UxEnd==end && m.Stamp=="");
        test(daily(m)==Hold && m.Writes==2);
        m=fresh();daily(m);m.Data.UxEnd=Utc(utc.AddDays(11));
        test(Run(m,"--rollback-pending",utc)==Hold && m.Writes==1);
        m=fresh();m.Data.Paused=false;test(daily(m)==Hold && m.Writes==0);
        m=fresh();daily(m);m.Data.Paused=false;
        test(daily(m)==Hold && m.Writes==1 && m.Successes==0);
        m=fresh();m.Data.PolicyEnd=target;test(daily(m)==Hold && m.Writes==0);
        m=fresh();m.Data.PolicyStart=Utc(utc.AddDays(-1));test(daily(m)==Hold && m.Writes==0);
        m=fresh();m.Data.PolicyEnd=m.Data.UxEnd=Utc(utc.AddSeconds(-1));test(daily(m)==Hold && m.Writes==0);
        m=fresh();m.Stamp="manual";test(daily(m)==OK && m.Writes==0);
        m=fresh();m.Stamp="2026-12-15";
        test(Run(m,"--daily",utc.AddHours(-2))==OK && m.Writes==0);
        test(daily(m)==Pending && m.Writes==1);
        m=fresh();m.Stamp="2026-12-14";test(Run(m,"--daily",utc.AddHours(-2))==Pending);
        m=fresh();m.Stamp="2026-12-16";test(daily(m)==OK && m.Writes==0);
        m=fresh();m.Data.UxEnd=m.Data.PolicyEnd=target;test(daily(m)==OK && m.Writes==0 && m.Successes==1);
        m=fresh();m.SyncNow=true;
        test(daily(m)==OK && m.Writes==1 && m.Successes==1 && m.Stamp=="2026-12-16");
        m.Data.UxEnd=m.Data.PolicyEnd=end;
        test(Run(m,"--daily",utc.AddDays(1))==Hold && m.Writes==1);
        m=fresh();daily(m);m.Journal+="x";bool invalid=false;
        try{daily(m);}catch(InvalidOperationException){invalid=true;}
        test(invalid && m.Writes==1 && m.Successes==0);
        for(int i=0;i<3;i++){
            m=fresh();m.FailSave=i==0;m.RejectCommit=i==1;m.ChangeAfterSave=i==2;
            bool caught=false;
            try{daily(m);}catch(IOException){caught=true;}
            test(caught && m.Writes==0 && m.Successes==0);
        }
        m=fresh();daily(m);m.Data.UxEnd=end;
        test(daily(m)==Hold && m.Writes==1 && m.Successes==0);
        m=fresh();daily(m);m.Data.PolicyEnd=target;
        test(Run(m,"--rollback-pending",utc)==Hold && m.Writes==1);
        m=fresh();test(Run(m,"--verify",utc)==OK && m.Writes==0 && m.Successes==0);
        m=fresh();daily(m);m.Data.UxStart=m.Data.PolicyStart=Utc(utc.AddSeconds(-1));
        test(daily(m)==Hold && m.Writes==1);
        test(LocalDay(target)==new DateTime(2027,1,20));
        return n;
    }
    static int Execute(string mode){
        if(mode=="--self-test"){SelfTest();return OK;}
        if(mode!="--daily" && mode!="--status" && mode!="--verify" && mode!="--rollback-pending" && mode!="--preflight")return Invalid;
        if(!Environment.Is64BitProcess)throw new InvalidOperationException("需要 64 位进程。");
        string owner=WindowsIdentity.GetCurrent().User.Value;
        bool created;
        using(var guard=new Mutex(true,MutexPrefix+owner,out created)){
            if(!created)return Busy;
            try{
                if(mode=="--preflight"){
                    var s=ReadWindows();
                    if(!s.InSync || !s.Paused)return Hold;
                    Transaction(s,Utc(DateTime.UtcNow.AddDays(35).AddSeconds(-30)),false,false);
                    Log("预检通过。只读核对，未提交事务。"+s.Summary());
                    return OK;
                }
                return Run(new WindowsState(),mode,DateTime.UtcNow);
            }finally{guard.ReleaseMutex();}
        }
    }
    [MTAThread] static int Main(string[] args){
        // The daily path has no message loop, UI library, shell activation, or child process.
        try{
            if(args.Length>1)return Invalid;
            return Execute(args.Length==0?"--status":args[0]);
        }catch(Exception e){
            try{Log("操作中止，不计成功。"+e.Message+" (0x"+e.HResult.ToString("X8",Inv)+")");}catch{}
            return Error;
        }
    }
}
