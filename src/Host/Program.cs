using MacDesk.Core;
using System.Collections.Generic;
using System;using System.IO;using System.Drawing;using System.Diagnostics;using System.Threading;using System.Windows.Forms;using System.Runtime.InteropServices;using System.Reflection;using System.Security.Cryptography;using System.Text;using System.Web.Script.Serialization;
[assembly: AssemblyTitle("MacDesk Native Desktop")]
[assembly: AssemblyDescription("Mac Style Glass Desktop Folders and Widgets for Windows 11")]
[assembly: AssemblyCompany("IsacBieber")]
[assembly: AssemblyProduct("MacDesk")]
[assembly: AssemblyCopyright("Copyright (C) 2026 IsacBieber")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

namespace MacDeskNative {
 public static class NativeDesktop {
  // Keep Home above the verified Shell desktop, below ordinary windows. Never reparent,
  // alter Explorer, use TOPMOST, intercept hotkeys, or make a desktop HWND our owner.
  const int LayerMessage=0x8000+0x3E1;
  const uint PositionFlags=0x0001|0x0002|0x0010|0x0200;
  delegate bool EnumProc(IntPtr h,IntPtr p);
  delegate void WinEventProc(IntPtr hook,uint evt,IntPtr h,int obj,int child,uint thread,uint time);
  [StructLayout(LayoutKind.Sequential)]struct RECT {public int L,T,R,B;}
  [DllImport("user32.dll",SetLastError=true)]static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int z,uint flags);
  [DllImport("user32.dll")]static extern bool EnumWindows(EnumProc proc,IntPtr p);
  [DllImport("user32.dll")]static extern IntPtr GetShellWindow();
  [DllImport("user32.dll")]static extern IntPtr GetDesktopWindow();
  [DllImport("user32.dll")]static extern bool IsWindow(IntPtr h);
  [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")]static extern int GetWindowLong(IntPtr h,int index);
  [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out RECT r);
  [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr h,StringBuilder b,int count);
  [DllImport("user32.dll",SetLastError=true)]static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
  [DllImport("user32.dll",SetLastError=true)]static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEventProc proc,uint process,uint thread,uint flags);
  [DllImport("user32.dll")]static extern bool UnhookWinEvent(IntPtr hook);
  [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr h,int attribute,out int value,int size);
  [DllImport("user32.dll")]static extern IntPtr GetWindow(IntPtr h,uint kind);
  [DllImport("user32.dll")]static extern IntPtr GetParent(IntPtr h);
  [DllImport("user32.dll",ExactSpelling=true)]static extern bool GetWindowBand(IntPtr h,out uint band);
  public sealed class WindowFact {public long Handle,Owner,Parent,Previous,Next;public uint Pid;public string Class,ProbeError;public int ExStyle,Band,Cloak,CloakResult,L,T,R,B;public bool RectValid;public bool Visible,Iconic;}
  static WindowFact Observe(IntPtr h){try{return ReadWindow(h);}catch(Exception ex){return new WindowFact{Handle=h.ToInt64(),Class="<probe-failed>",Band=-3,ProbeError=ex.GetType().Name+": "+ex.Message};}}
  static WindowFact ReadWindow(IntPtr h){uint pid=0,band=0;int cloak=0,b=-1,cloakResult=-1;RECT rect=new RECT();bool rectValid=false;var name=new StringBuilder(128);if(h!=IntPtr.Zero){GetWindowThreadProcessId(h,out pid);GetClassName(h,name,name.Capacity);cloakResult=DwmGetWindowAttribute(h,14,out cloak,4);rectValid=GetWindowRect(h,out rect);try{if(GetWindowBand(h,out band))b=(int)band;}catch(EntryPointNotFoundException){b=-2;}}
   return new WindowFact{Handle=h.ToInt64(),Owner=GetWindow(h,4).ToInt64(),Parent=GetParent(h).ToInt64(),Previous=GetWindow(h,3).ToInt64(),Next=GetWindow(h,2).ToInt64(),Pid=pid,Class=name.ToString(),ExStyle=GetWindowLong(h,-20),Band=b,Cloak=cloakResult==0?cloak:-1,CloakResult=cloakResult,RectValid=rectValid,L=rect.L,T=rect.T,R=rect.R,B=rect.B,Visible=IsWindowVisible(h),Iconic=IsIconic(h)};
  }
  static string diagnosticPath;static long traceSequence;static string trigger="initial",queuedTrigger="initial";
  static readonly System.Collections.Generic.Queue<object> traces=new System.Collections.Generic.Queue<object>();
  public static void ConfigureDiagnostics(string root){diagnosticPath=Path.Combine(root,"native-layer.json");}
  static void Trace(string stage,object detail){if(diagnosticPath==null)return;try{if(traces.Count>=128)traces.Dequeue();traces.Enqueue(new{seq=++traceSequence,utc=DateTime.UtcNow.ToString("o"),stage=stage,trigger=trigger,pending=pending,home=home.ToInt64(),detail=detail});}catch(Exception ex){Debug.WriteLine(ex);}}
  public static void FlushDiagnostics(){if(diagnosticPath==null)return;try{File.WriteAllText(diagnosticPath,new JavaScriptSerializer{MaxJsonLength=int.MaxValue}.Serialize(traces.ToArray()),new UTF8Encoding(false));}catch(Exception ex){Debug.WriteLine(ex);}}
  public struct LayerItem {public IntPtr Window;public bool Desktop,Eligible;}
  public static bool PlanLayer(LayerItem[] windows,IntPtr home,out IntPtr after,out bool move) {
   after=IntPtr.Zero;move=false;bool seen=false,ordinaryBelow=false;
   foreach(LayerItem item in windows) {
    if(item.Window==home){seen=true;continue;}
    if(item.Desktop){move=!seen||ordinaryBelow;return true;}
    if(item.Eligible){after=item.Window;if(seen)ordinaryBelow=true;}
   }
   return false;
  }
  static IntPtr home,companion,foregroundHook,reorderHook;static LayerWindow layer;
  public static void SetCompanion(IntPtr window){companion=window;}
  static readonly WinEventProc eventProc=OnEvent;
  static bool pending,applying,fallbackApplied;
  public static string LayerError {get;private set;}
  public static string ForegroundHookError {get;private set;}
  public static string ReorderHookError {get;private set;}
  public static bool ForegroundHookReady {get{return foregroundHook!=IntPtr.Zero;}}
  public static bool ReorderHookReady {get{return reorderHook!=IntPtr.Zero;}}
  public static string HookError {get{return ForegroundHookError==null?ReorderHookError:ReorderHookError==null?ForegroundHookError:ForegroundHookError+"; "+ReorderHookError;}}
  public static string LastError {get{return HookError==null?LayerError:LayerError==null?HookError:HookError+"; "+LayerError;}}
  public static bool AllowFallback(bool desktopAvailable,ref bool applied){if(desktopAvailable){applied=false;return false;}if(applied)return false;applied=true;return true;}
  sealed class LayerWindow:NativeWindow {
   public LayerWindow(IntPtr h){AssignHandle(h);}
   protected override void WndProc(ref Message m){
    if(m.Msg==LayerMessage){if(m.WParam==new IntPtr(2)){if(diagnosticPath!=null)Trace("snapshot",new{requestNonce=m.LParam.ToInt64(),window=Observe(home)});FlushDiagnostics();return;}pending=false;trigger=m.WParam==new IntPtr(1)?"explicit-maintenance-command":queuedTrigger;Trace("dispatch",new{window=m.HWnd.ToInt64(),command=m.WParam.ToInt64()});Maintain();if(m.WParam==new IntPtr(1))FlushDiagnostics();return;}
    bool gone=m.Msg==0x82;IntPtr destroyed=m.HWnd;
    try{base.WndProc(ref m);}finally{if(gone&&home==destroyed)Release();}
   }
  }
  static void Release(){if(foregroundHook!=IntPtr.Zero)UnhookWinEvent(foregroundHook);if(reorderHook!=IntPtr.Zero)UnhookWinEvent(reorderHook);foregroundHook=reorderHook=IntPtr.Zero;home=IntPtr.Zero;pending=false;fallbackApplied=false;layer=null;LayerError=null;ForegroundHookError=null;ReorderHookError=null;}
  static void Queue(){if(pending||home==IntPtr.Zero||!IsWindow(home))return;pending=true;queuedTrigger=trigger;bool posted=PostMessage(home,LayerMessage,IntPtr.Zero,IntPtr.Zero);int error=posted?0:Marshal.GetLastWin32Error();if(!posted){pending=false;LayerError="PostMessage: "+error;}Trace("queue",new{posted=posted,error=error});}
  static void OnEvent(IntPtr hook,uint evt,IntPtr h,int obj,int child,uint thread,uint time){try{
   if(evt==3){trigger="foreground:"+h.ToInt64();Queue();return;}
   if(evt!=0x8004||obj!=0||child!=0)return;
   IntPtr shell=GetShellWindow();uint pid;GetWindowThreadProcessId(shell,out pid);
   if(h==IntPtr.Zero||h==GetDesktopWindow()||IsDesktopSurface(h,pid)){trigger="reorder:"+h.ToInt64();Queue();}
  }catch(Exception ex){LayerError=ex.Message;}}
  static bool IsDesktopSurface(IntPtr h,uint shellPid){
   if(shellPid==0||h==IntPtr.Zero||!IsWindowVisible(h))return false;
   uint pid;GetWindowThreadProcessId(h,out pid);if(pid!=shellPid)return false;
   var name=new StringBuilder(128);GetClassName(h,name,name.Capacity);string c=name.ToString();if(c!="Progman"&&c!="WorkerW")return false;
   RECT r,t;if(!GetWindowRect(h,out r)||!GetWindowRect(home,out t))return false;
   int x=t.L+(t.R-t.L)/2,y=t.T+Math.Min(304,(t.B-t.T)/2);
   return r.L<=x&&r.R>x&&r.T<=y&&r.B>y;
  }
  static void Maintain(){
   if(applying||home==IntPtr.Zero||!IsWindow(home)||!IsWindowVisible(home)||IsIconic(home)){if(diagnosticPath!=null)Trace("skip",new{applying=applying,window=Observe(home)});return;}
   WindowFact before=diagnosticPath==null?null:Observe(home);object plan=null;bool? positioned=null;long? actualInsertAfter=null;int positionError=0;
   applying=true;try{
    IntPtr shell=GetShellWindow();uint shellPid;GetWindowThreadProcessId(shell,out shellPid);
    var list=new System.Collections.Generic.List<LayerItem>();
    EnumWindows(delegate(IntPtr h,IntPtr p){bool desktop=IsDesktopSurface(h,shellPid);int cloak=0;bool visible=IsWindowVisible(h)&&!IsIconic(h);if(visible){int hr=DwmGetWindowAttribute(h,14,out cloak,4);if(hr!=0)cloak=0;}
     list.Add(new LayerItem{Window=h,Desktop=desktop,Eligible=h!=companion&&visible&&cloak==0&&(GetWindowLong(h,-20)&8)==0});return !desktop;},IntPtr.Zero);
    IntPtr after;bool move;bool found=PlanLayer(list.ToArray(),home,out after,out move);
    if(diagnosticPath!=null){IntPtr desktop=IntPtr.Zero;foreach(var item in list)if(item.Desktop){desktop=item.Window;break;}plan=new{shell=Observe(shell),desktop=Observe(desktop),after=Observe(after),point=new{x=before.L+(before.R-before.L)/2,y=before.T+Math.Min(304,(before.B-before.T)/2)},found=found,move=move,fallbackBefore=fallbackApplied,items=list.ConvertAll(v=>new{window=v.Window.ToInt64(),desktop=v.Desktop,eligible=v.Eligible})};}
    if(!found){
     if(AllowFallback(false,ref fallbackApplied)){LayerError="No verified desktop surface; keeping ordinary non-topmost state";}
     return;
    }
    AllowFallback(true,ref fallbackApplied);
    if(move){actualInsertAfter=after.ToInt64();positioned=SetWindowPos(home,after,0,0,0,0,PositionFlags);positionError=positioned.Value?0:Marshal.GetLastWin32Error();if(!positioned.Value){LayerError="SetWindowPos: "+positionError;return;}}
    if(companion!=IntPtr.Zero&&IsWindow(companion)&&(GetWindowLong(companion,-16)&0x40000000)==0){SetWindowPos(companion,home,0,0,0,0,PositionFlags);}
    LayerError=null;
   }catch(Exception ex){LayerError=ex.Message;}finally{try{if(diagnosticPath!=null)Trace("pass",new{before=before,plan=plan,actualInsertAfter=actualInsertAfter,positioned=positioned,error=positionError,after=Observe(home),layerError=LayerError,hookError=HookError});}catch(Exception ex){Debug.WriteLine(ex);}finally{applying=false;}}
  }
  public static void Lower(IntPtr window){
   if(window==IntPtr.Zero||!IsWindow(window))return;
   if((GetWindowLong(window,-16)&0x40000000)!=0){NativeDesktopHost.EnsureChildTopOrder(window,companion);if(layer!=null&&layer.Handle!=IntPtr.Zero)layer.ReleaseHandle();Release();return;} // child follows its real desktop surface; keep above SysListView32 inside SHELLDLL_DefView
   if(home!=window){if(layer!=null&&layer.Handle!=IntPtr.Zero)layer.ReleaseHandle();Release();home=window;layer=new LayerWindow(window);}
   // Retry missing hooks on explicit Lower/HandleCreated, not from a recurring timer.
   if(foregroundHook==IntPtr.Zero){foregroundHook=SetWinEventHook(3,3,IntPtr.Zero,eventProc,0,0,0);int error=Marshal.GetLastWin32Error();ForegroundHookError=foregroundHook==IntPtr.Zero?"Foreground hook: "+error:null;}
   if(reorderHook==IntPtr.Zero){reorderHook=SetWinEventHook(0x8004,0x8004,IntPtr.Zero,eventProc,0,0,0);int error=Marshal.GetLastWin32Error();ReorderHookError=reorderHook==IntPtr.Zero?"Desktop reorder hook: "+error:null;}
   trigger="explicit-lower";if(diagnosticPath!=null)Trace("lower",new{window=Observe(home),foregroundHook=ForegroundHookReady,reorderHook=ReorderHookReady,hookError=HookError});Maintain();Queue(); // HandleCreated can precede visibility; maintain again after this stack.
  }
 }
 public static class Program {
  [STAThread]public static int Main(string[] args){
   if(args.Length>0&&args[0]=="--bench")return Bench.Run(args.Length>1?Path.GetFullPath(args[1]):Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"bench.txt"));
   string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MacDesk");bool launch=false,diagnostics=false,selfTest=Array.IndexOf(args,"--self-test")>=0;
   try{root=ParseArguments(args,out launch,out diagnostics,out selfTest);if(diagnostics)WriteLog(Path.Combine(root,"native-start.txt"),DateTime.Now.ToString("o")+" PID="+Process.GetCurrentProcess().Id+" Root="+root+Environment.NewLine+String.Join(Environment.NewLine,args));if(selfTest){SelfTest();return 0;}
    if(launch){string exe=Assembly.GetExecutingAssembly().Location;EntryServices.Open(new DeskItem{type="app",target=exe,arguments="--root \""+root+"\""});return 0;}
    string name;using(var hash=SHA256.Create())name="Local\\MacDeskNative-"+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(root.ToLowerInvariant()))).Replace("-","").Substring(0,16);
    bool created;using(var mutex=new Mutex(true,name,out created)){if(!created)return 0;Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
     NativeDesktop.ConfigureDiagnostics(root);
     Exception startupThreadEx=null;
     ThreadExceptionEventHandler bootHandler=delegate(object sender,ThreadExceptionEventArgs e){startupThreadEx=e.Exception;WriteLog(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"startup-thread-error.log"),DateTime.Now.ToString("o")+" "+e.Exception+Environment.NewLine);};
     Application.ThreadException+=bootHandler;
     using(NativeDesktopHost.Prepare())using(var app=new AppController(root)){if(startupThreadEx!=null)throw startupThreadEx;Application.ThreadException-=bootHandler;ThreadExceptionEventHandler errorHandler=delegate(object sender,ThreadExceptionEventArgs e){WriteLog(Path.Combine(root,"native-error.log"),DateTime.Now.ToString("o")+" "+e.Exception+Environment.NewLine);app.ReportError(e.Exception);};Application.ThreadException+=errorHandler;AnimationClock.LogPath=Path.Combine(root,"native-stall.log");try{WriteStatus(app,root,"constructed");EventHandler ready=null;ready=delegate{Application.Idle-=ready;WriteStatus(app,root,"ready");};Application.Idle+=ready;Application.Run(app);WriteStatus(app,root,"exited");}finally{Application.ThreadException-=errorHandler;}}
    }return 0;
   }catch(Exception ex){if(selfTest){WriteLog(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"self-test-error.log"),ex.ToString());return 1;}WriteLog(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"startup-error.log"),ex.ToString());if(!launch)MessageBox.Show(ex.Message,"MacDesk · 启动失败",MessageBoxButtons.OK,MessageBoxIcon.Warning);return 1;}
  }
  static void WriteLog(string path,string message){try{Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,message);}catch{Debug.WriteLine(message);}}
  public static string ParseArguments(string[] args,out bool launch,out bool diagnostics,out bool selfTest){string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MacDesk");launch=false;diagnostics=false;selfTest=false;bool hasRoot=false;for(int i=0;i<args.Length;i++){switch(args[i]){case "--root":if(hasRoot||i+1>=args.Length||String.IsNullOrWhiteSpace(args[i+1])||args[i+1].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException("--root 必须指定且只能指定一次测试数据目录。");hasRoot=true;root=args[++i];break;case "--launch":launch=true;break;case "--diagnostics":diagnostics=true;break;case "--self-test":selfTest=true;break;default:throw new ArgumentException("不支持的启动参数："+args[i]);}}if(launch&&selfTest)throw new ArgumentException("启动与自测模式不能混用。");root=Path.GetFullPath(root);string drive=Path.GetPathRoot(root);if(root.Length>drive.Length)root=root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);return root;}
  static void WriteStatus(AppController app,string root,string phase){try{var h=app.Home;var c=app.DesktopFolders;IntPtr ch=c!=null&&!c.IsDisposed&&c.IsHandleCreated?c.Handle:IntPtr.Zero;IntPtr hh=!h.IsDisposed&&h.IsHandleCreated?h.Handle:IntPtr.Zero;var status=new{phase=phase,pid=Process.GetCurrentProcess().Id,root=app.Service.Root,groups=app.Data.groups.ConvertAll(g=>new{id=g.id,title=g.title,count=g.items.Count,desktopX=g.desktopX,desktopY=g.desktopY}),foldersHandle=ch.ToInt64(),foldersVisible=c!=null&&!c.IsDisposed&&c.Visible,homeHandle=hh.ToInt64(),visible=!h.IsDisposed&&h.Visible,title=h.Text,x=h.Left,y=h.Top,width=h.Width,height=h.Height,desktop=new{policy=h.DesktopChildMode?"desktop-view-child-no-global-zorder":"home-only-nontopmost-zorder",hostHealthy=NativeDesktopHost.IsHosted(hh),host=NativeDesktopHost.Parent.ToInt64(),hostError=NativeDesktopHost.Error,hostChildren=NativeDesktopHost.DescribeHostChildren(),foregroundHook=NativeDesktop.ForegroundHookReady,reorderHook=NativeDesktop.ReorderHookReady,hookError=NativeDesktop.HookError,layerError=NativeDesktop.LayerError}};WriteLog(Path.Combine(root,"native-session.json"),new JavaScriptSerializer().Serialize(status));NativeDesktop.FlushDiagnostics();}catch(Exception ex){Debug.WriteLine(ex);}}
  static void Check(bool value,string name){if(!value)throw new Exception("Self test failed: "+name);}
  // `--self-test`: backend tests (Core/CoreTests) + frontend unit checks. No window is shown.
  public static void SelfTest(){
   string baseDir=AppDomain.CurrentDomain.BaseDirectory;
   if(baseDir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows),StringComparison.OrdinalIgnoreCase))baseDir=Environment.CurrentDirectory;
   string root=Path.Combine(baseDir,"IntegrationTests",Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(root);
   // Host: startup arguments.
   bool launch,diagnostics,selfTest;
   Check(ParseArguments(new[]{"--diagnostics","--root",root+Path.DirectorySeparatorChar},out launch,out diagnostics,out selfTest)==root&&diagnostics,"canonical explicit root");
   foreach(var bad in new[]{new[]{"--root"},new[]{"--root","--diagnostics"},new[]{"--rooot",root},new[]{"--root",root,"--root",root},new[]{"--self-test","--launch"}}){bool rejected=false;try{ParseArguments(bad,out launch,out diagnostics,out selfTest);}catch(ArgumentException){rejected=true;}Check(rejected,"invalid startup arguments fail closed");}
   // Backend.
   CoreTests.Run(Path.Combine(root,"core"));
   CheckBackdropSampling();
   CheckFolderGlass();
   CheckCompactCalendar();
   HomeForm.CheckCalendarInput(Path.Combine(root, "calendar-input"));
   HomeForm.CheckWidgetInput(Path.Combine(root, "widget-input"));
   CheckDesktopGrid();
   CheckTextField();
   CheckIconRequests(root);
   CheckBitmapCache();
   DaySheet.CheckRowReuse(Path.Combine(root, "day-rows"));
   DaySheet.CheckReflow(Path.Combine(root, "day-reflow"));
   DaySheet.CheckAgendaOrder(Path.Combine(root, "agenda-order"));
   // Frontend: springs, controller wiring, folder transition.
   var spring=new Spring(0,0.3,0.8);spring.Target=1;for(int i=0;i<240;i++)spring.Step(1/240.0);var spring60=new Spring(0,0.3,0.8);spring60.Target=1;for(int i=0;i<60;i++)spring60.Step(1/60.0);
   Check(spring.Settled&&spring60.Settled&&Math.Abs(spring.Value-1)<0.001,"interactive springs settle the same at 60 and 240 Hz");
   string uiRoot=Path.Combine(root,"ui");Directory.CreateDirectory(uiRoot);
   using(var app=new AppController(uiRoot,false,true)){
    Check(app.Data.groups.Count==4,"controller seeds starter folders before Home");
    string g=app.Data.groups[0].id;
    Check(app.RenameGroupInline(g,"重命名")&&app.Data.groups[0].title=="重命名","controller forwards to the backend");
    Check(!app.RenameGroupInline(g,"  "),"controller ignores empty inline rename");
    // Folder morph must not shake: once the contents are full size they may not move again.
    // Folder open/close: icons stay inside the glass, move monotonically, land exactly where the
    // open panel draws them, and reversing half-way is continuous.
    using(var layer=new FolderLayer(app,app.Data.groups[0].id)){var wa=Screen.PrimaryScreen.WorkingArea;layer.PrepareTransitionForTest(wa,new Rectangle(wa.Left+676,wa.Top+30,Metrics.DesktopIcon,Metrics.DesktopIcon));string problem=layer.CheckTransitionInvariants();Check(problem==null,"folder transition: "+problem);}
    var gridFixture = new DeskGroup { id = "folder-handoff-test", title = "Folder handoff" };
    gridFixture.items.Add(EntryServices.FromPath(uiRoot));
     gridFixture.items[0].title = "nonapp fixture folder";
    for (int i = 0; i < 21; i++) {
      if (i % 3 == 1) {
       var url = EntryServices.FromUrl("https://example.test/" + i);
       url.title = "nonapp fixture URL " + i;
       gridFixture.items.Add(url);
      }
     else gridFixture.items.Add(new DeskItem {
      id = DesktopStore.NewId(), title = "App " + i, type = "app", target = Path.Combine(uiRoot, "fixture-" + i + ".exe")
     });
    }
    var preview = new List<DeskItem>(DesktopFolderForm.PreviewApps(gridFixture));
    Check(preview.Count == 9 && preview[0] == gridFixture.items[1] && preview[1] == gridFixture.items[3] &&
     preview.TrueForAll(item => item.type == "app"), "desktop preview skips folders and URLs and fills nine app slots");
     gridFixture.items.Add(new DeskItem {
      id = DesktopStore.NewId(), type = "file", title = "nonapp fixture file", target = Path.Combine(uiRoot, "fixture.txt")
     });
    app.Service.AddGroup(gridFixture);
     app.Service.AddItem(g, EntryServices.FromUrl("https://nonapp.test/"));
    using (var layer = new FolderLayer(app, gridFixture.id)) {
     layer.PrepareTransitionForTest(new Rectangle(0, 0, 960, 480), new Rectangle(32, 30, Metrics.DesktopIcon, Metrics.DesktopIcon));
      string problem = layer.CheckTransitionHandoffs(14, "nonapp");
     Check(problem == null, "folder grid handoff: " + problem);
    }
     using (var shortcuts = new ToolStripMenuItem()) {
      app.PopulateOtherShortcuts(shortcuts);
      Check(shortcuts.DropDownItems.Count == 2, "tray shows only groups with non-app shortcuts");
      var category = (ToolStripMenuItem)shortcuts.DropDownItems[1];
      Check(category.Text == gridFixture.title &&
       category.DropDownItems.Count == 9, "tray groups non-app shortcuts and leaves out apps");
     }
    using (var layer = new FolderLayer(app, gridFixture.id)) {
     string problem = layer.CheckPickerWindow();
     Check(problem == null, "picker window: " + problem);
    }
    CheckReminderUi(app);
    app.Quit();
   }
   CheckLongDay(Path.Combine(root, "long-day"));
   DaySheet.CheckQueuedTicks(Path.Combine(root, "queued-ticks"));
   DaySheet.CheckQueuedEditing(Path.Combine(root, "queued-edits"));
   DaySheet.CheckPendingAdds(Path.Combine(root, "queued-adds"));
   DaySheet.CheckDraftRecovery(Path.Combine(root, "draft-recovery"));
   DaySheet.CheckUnwritableDrafts(Path.Combine(root, "draft-unwritable"));
   FolderLayer.CheckDragBehavior(Path.Combine(root, "drag"));
   File.WriteAllText(Path.Combine(root,"PASS.txt"),"Backend (CoreTests) and frontend self-tests passed.");
  }

  static void CheckLongDay(string root) {
   const string day = "2028-02-29";
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = new DaySheet(app)) {
    for (int i = 0; i < 20; i++) app.AddTodo("事项 " + i, day);
    sheet.PrepareForTest(DaySheet.SheetMode.Day, day, new Rectangle(0, 0, 960, 540));
    Check(sheet.RowAtForTest(63) == -1 && sheet.RowAtForTest(64) == 0 && sheet.RowAtForTest(104) == 1,
     "day card hit testing respects the header and exact row edges");
    sheet.BeginNewForTest();
    for (int i = 0; i < 120; i++) sheet.StepForTest(1 / 60.0);
    Check(sheet.RowAtForTest(274) == 20, "scroll to the add row");
    app.AddTodo("新增", day);
    sheet.RefreshForTest();
    for (int i = 0; i < 120; i++) sheet.StepForTest(1 / 60.0);
    Check(sheet.RowAtForTest(274) == 21 && !sheet.StepForTest(1 / 60.0), "new reminder keeps the input visible after reflow");
    sheet.HandleChar('撤');
    sheet.HandleKey(Keys.Escape);
    sheet.HandleChar('留');
    app.RegisterPopup(sheet);
    string first = app.Data.todos[0].id;
    app.ToggleTodoSoon(first, true);
    Check(app.HasPendingTicks && !app.Service.FindTodo(first).done, "tick is pending before exit");
    app.QueueReminderWork(s => s.RenameTodo(first, "队列中的修改"));
    app.Quit();
   }
   var saved = new DeskService(root).Data.todos;
   Check(saved.Count == 22 && saved[21].due == day && saved[21].title == "留", "exit commits only the active edit once");
   Check(saved[0].done && saved[0].title == "队列中的修改", "exit waits for queued edits and flushes pending ticks");
  }
  // The shared in-place text field (rename, day card): caret editing without a focused control.
  static bool Released(Bitmap image) {
   try { return image.Width == 0; } catch (ArgumentException) { return true; }
  }

  static void CheckBitmapCache() {
   var cache = new BitmapCache<int>(2);
   var first = new Bitmap(1, 1);
   var second = new Bitmap(2, 1);
   var replacement = new Bitmap(3, 1);
   try {
    cache.Add(1, first);
    cache.Add(2, second);
    Check(cache.Get(1) == first, "reading a bitmap keeps it recent");
    cache.Add(3, null);
    Bitmap image;
    Check(Released(second) && !cache.TryGet(2, out image) && cache.TryGet(3, out image) && image == null,
     "eviction releases the oldest image and remembers a missing icon");
    cache.Add(1, replacement);
    cache.Add(1, replacement);
    Check(Released(first) && cache.Get(1).Width == 3, "replacing a bitmap releases only its previous pixels");
   } finally { cache.Clear(); }
   Check(Released(replacement) && cache.Get(1) == null, "clearing the cache releases remaining pixels");

   using (var sprites = new TextSprites()) {
    Func<string, Color, int, Bitmap> label = (text, color, width) =>
     sprites.Get(text, Ui.Cjk, FontStyle.Regular, 12.5f, color, 0.15f, width);
    var hot = label("长期保留", Color.White, 120);
    Check(hot != label("长期保留", Color.Gray, 120) && hot != label("长期保留", Color.White, 60),
     "sprite key includes color and clipping width");
    for (int i = 0; i < 300; i++) {
     label("新行" + i, Color.White, 120);
     Check(hot == label("长期保留", Color.White, 120), "visible text stays cached as new rows scroll in");
    }
    sprites.Clear();
    Check(Released(hot) && label("长期保留", Color.White, 120).Width > 0, "reopen a cleared sprite cache");
   }
  }

  static void CheckIconRequests(string root) {
   var left = new DeskItem { type = "app", target = "path|name", icon = "icon" };
   var right = new DeskItem { type = "app", target = "path", icon = "name|icon" };
   Check(!new IconKey(left).Equals(new IconKey(right)), "icon key keeps target and icon fields separate");
   var requests = new IconLoader.Requests();
   var preview = new DeskItem { type = "app", target = "preview" };
   var shared = new DeskItem { type = "app", target = "shared" };
   var current = new DeskItem { type = "app", target = "current" };
   var loading = new DeskItem { type = "app", target = "loading" };
   requests.Request(preview, new IconKey(preview), false, false);
   requests.Request(shared, new IconKey(shared), false, false);
   for (int i = 0; i < 100; i++) {
    requests.ResetPanel();
    var stale = new DeskItem { type = "app", target = "old" + i };
    requests.Request(stale, new IconKey(stale), true, false);
    requests.Request(preview, new IconKey(preview), true, false);
   }
   requests.ResetPanel();
   requests.Request(loading, new IconKey(loading), true, true);
   requests.Request(current, new IconKey(current), true, false);
   requests.Request(current, new IconKey(current), true, false);
   requests.Request(shared, new IconKey(shared), true, false);
   Check(requests.Take() == current && requests.Take() == shared && requests.Take() == preview && requests.Take() == null,
    "icon queue prioritizes current viewport, keeps desktop previews, skips stale, duplicate and in-flight requests");
   var ready = new HashSet<IconKey> { new IconKey(loading) };
   Check(requests.PanelNeeds(ready), "visible in-flight icon completion refreshes the panel");
   requests.ResetPanel();
   Check(!requests.PanelNeeds(ready), "hidden panel ignores late icon completions");

   // Exercise the actual worker, WinForms timer and cache using a local test image.
   string image = Path.Combine(root, "icon.png");
   using (var sample = new Bitmap(16, 16)) {
    using (var g = Graphics.FromImage(sample)) g.Clear(Color.SteelBlue);
    sample.Save(image, System.Drawing.Imaging.ImageFormat.Png);
   }
   int batches = 0, received = 0;
   var items = new List<DeskItem>();
   using (var loader = new IconLoader(() => true, keys => { batches++; received += keys.Count; })) {
    for (int i = 0; i < 6; i++) {
     var item = new DeskItem { type = "app", target = Path.Combine(root, "item" + i + ".exe"), icon = image };
     items.Add(item);
     Check(loader.Get(item, true) == null, "cold icon queues a background request");
    }
    loader.StartBatch();
    var wait = Stopwatch.StartNew();
    while (received < items.Count && wait.ElapsedMilliseconds < 5000) {
     Application.DoEvents();
     System.Threading.Thread.Sleep(1);
    }
    Check(batches == 2 && received == items.Count, "six icons publish in two batches");
    foreach (var item in items) {
     Bitmap icon = loader.Get(item, true);
     Check(icon != null && icon.GetPixel(icon.Width / 2, icon.Height / 2).ToArgb() == Color.SteelBlue.ToArgb(), "worker publishes the requested icon");
    }
   }
  }

  static void CheckTextField() {
   var f = new TextField { MaxLength = 10 };
   f.Reset("abc", true);
   f.HandleChar('x');
   Check(f.Text == "x" && f.Caret == 1, "typing replaces a selected field");
   f.HandleKey(Keys.Home); f.Insert("12");
   Check(f.Text == "12x" && f.Caret == 2, "insert at the caret");
   f.HandleKey(Keys.Right); f.HandleKey(Keys.Back);
   Check(f.Text == "12" && f.Caret == 2, "backspace removes the character before the caret");
   f.HandleKey(Keys.Left); f.HandleKey(Keys.Delete);
   Check(f.Text == "1", "delete removes the character after the caret");
   f.HandleKey(Keys.Control | Keys.A); f.HandleKey(Keys.Back);
   Check(f.Text == "", "select all, then backspace clears");
   f.Insert("a\r\nb\nc");
   Check(f.Text == "a b c", "pasted line breaks become spaces");
   f.Insert("0123456789");
   Check(f.Text.Length == 10, "max length");
   const string rocket = "\U0001F680";
   f.Reset("123456789", false);
   f.Insert(rocket);
   Check(f.Text == "123456789", "paste cannot split a surrogate pair at the length limit");
   f.HandleChar(rocket[0]); f.HandleChar(rocket[1]);
   Check(f.Text == "123456789", "typing cannot split a surrogate pair at the length limit");
   f.Reset("选中", true);
   f.Insert("");
   Check(f.Text == "选中" && f.AllSelected, "empty paste preserves a selection");
   f.HandleChar(rocket[0]);
   Check(f.Text == "选中" && f.AllSelected, "partial WM_CHAR does not overwrite selection");
   f.HandleChar(rocket[1]);
   Check(f.Text == rocket && f.Caret == 2, "complete WM_CHAR pair replaces selection");
   f.Insert("字");
   f.HandleKey(Keys.Left); f.HandleKey(Keys.Back);
   Check(f.Text == "字" && f.Caret == 0, "backspace removes one complete surrogate pair");
   f.Reset("", false);
   f.HandleChar('\b');
   Check(f.Text == "", "control characters are not inserted");
   Check(!f.HandleKey(Keys.A) && !f.HandleKey(Keys.Enter) && f.HandleKey(Keys.Control | Keys.S), "typing keys reach WM_CHAR; Enter is the owner's; shortcuts are swallowed");
  }

  sealed class KeyProbe : IKeyTarget {
   public string Typed = "";
   public bool HandleKey(Keys k) { return k == Keys.Escape; }
   public bool HandleChar(char c) { Typed += c; return true; }
  }

  // Popups, the day card and the reminders widget, laid out offscreen (nothing is shown).
  static void CheckReminderUi(AppController app) {
   var probe = new KeyProbe();
   app.PushKeyTarget(probe);
   Check(app.KeyboardPopupOpen && app.RouteChar('好') && probe.Typed == "好" && app.RouteKey(Keys.Escape), "keys go to the popup on top");
   app.PopKeyTarget(probe);
   Check(!app.KeyboardPopupOpen && !app.RouteChar('x'), "keys go back to the folder panel (none open here)");

   string today = Reminders.TodayKey(), yesterday = Reminders.AddDays(today, -1);
   Check(Reminders.RelativeDay(yesterday, today) == "昨天" && Reminders.RelativeDay(Reminders.AddDays(today, 1), today) == "明天", "relative day wording");
   var a = app.AddTodo("今天第一项", today);
   var b = app.AddTodo("今天第二项", today);
   var c = app.AddTodo("昨天没做完", yesterday);
   var u = app.AddTodo("没有日期", "");
   Check(a != null && b != null && c != null && u != null, "controller adds reminders");
   Rectangle work = Screen.PrimaryScreen.WorkingArea;
   using (var sheet = new DaySheet(app)) {
    sheet.PrepareForTest(DaySheet.SheetMode.Day, today, work);
    var rects = sheet.RowRects();
    Check(rects.Count == 4, "day card: two reminders, the add row and the note row");
    for (int i = 1; i < rects.Count; i++) Check(Math.Abs(rects[i].Top - rects[i - 1].Bottom) < 0.01f, "day card rows are stacked without gaps or overlap");
    sheet.PrepareForTest(DaySheet.SheetMode.Agenda, today, work);
    Check(sheet.RowCount == 3 + 4 + 1, "agenda: three sections, four reminders, the add row");
    using (var shot = sheet.RenderSnapshot())
     Check(shot.Width == DaySheet.CardWidth + 36 && shot.GetPixel(shot.Width / 2, shot.Height / 2).A > 200 && shot.GetPixel(1, 1).A < 40, "day card: solid glass inside, soft transparent edge");
   }
   using (var alert = new AlertSheet(app)) {
    Size size = alert.Measure("移除“开发空间”？", "文件夹里的快捷入口会一起移除，原有应用和文件会保留。", "移除");
    Check(size.Width == 290 && size.Height > 100 && size.Height < 200, "alert size");
   }
   using (var toast = new Toast(app)) {
    Size one = toast.Measure("目标已不存在。", 1920), two = toast.Measure(new string('长', 80), 1920);
    Check(one.Height == 46 && two.Height == 64 && two.Width <= 560, "toast grows to two lines, never wider than 560");
   }

   app.Home.RefreshData();
   var w = app.Home.ReminderWidget;
   Check(w.VisibleRows == 4 && w.OpenCount == 4, "widget lists overdue, today and undated reminders");
   DeskTodo hit; RectangleF r;
   RectangleF row0 = w.RowRect(0);
   int cy = (int)(row0.Y + row0.Height / 2);
   Check(w.HitTest(new Point(w.CheckColumnRight - 6, cy), out hit, out r) == TodoWidget.HitKind.Check && hit.id == c.id, "widget: first row is the overdue reminder, its ring is hit where it is drawn");
   Check(w.HitTest(new Point(w.Bounds.X + 140, cy), out hit, out r) == TodoWidget.HitKind.Row && hit.id == c.id, "widget: title hit");
   Rectangle plus = w.PlusBounds;
   Check(w.HitTest(new Point(plus.X + plus.Width / 2, plus.Y + plus.Height / 2), out hit, out r) == TodoWidget.HitKind.Plus, "widget: plus button hit");
   Check(w.Bounds.Width == TodoWidget.CardWidth && w.Bounds.Height == TodoWidget.CardHeight, "widget has a fixed size");
   app.ToggleTodoSoon(a.id, true);
   Check(app.Service.FindTodo(a.id).done && app.IsTodoDone(app.Service.FindTodo(a.id)), "a tick is saved (test mode saves at once)");
   app.Home.RefreshData();
   Check(w.OpenCount == 3, "a completed reminder leaves the widget count");
   Check(app.DeleteTodo(u.id) && app.Service.FindTodo(u.id) == null, "delete reminder");
   string g = app.Data.groups[0].id, item = app.Data.groups[0].items.Count > 0 ? app.Data.groups[0].items[0].id : null;
   if (item != null) { app.DeleteItem(g, item); Check(app.Service.FindItem(g, item) == null, "delete icon goes through the confirmation path"); }
  }

  static void CheckFolderGlass() {
   var view = new Rectangle(-210, 95, 96, 64);
   var clip = new Rectangle(view.Left + 13, view.Top + 8, 37, 42);
   var shape = new RectangleF(view.Left + 7.2f, view.Top + 4.6f, 72.4f, 51.7f);
   using (var source = new Bitmap(view.Width, view.Height)) {
    using (var g = Graphics.FromImage(source)) {
     g.Clear(Color.SteelBlue);
     using (var brush = new SolidBrush(Color.Firebrick)) g.FillRectangle(brush, 0, 0, 24, view.Height);
    }
    using (var backdrop = Backdrop.FromImage(source, view))
    using (var full = new Bitmap(view.Width, view.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
    using (var cropped = new Bitmap(clip.Width, clip.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb)) {
     var glass = new FolderGlass(backdrop, view);
     Check(glass.Paint(full, view, shape, 16) && glass.Paint(cropped, clip, shape, 16), "glass paint inside backdrop");
     Check(full.GetPixel(0, 0).A == 0 && full.GetPixel(30, 26).A == 255, "glass keeps transparent exterior and opaque interior");
     Check(full.GetPixel(29, 4).A > 0 && full.GetPixel(29, 4).A < 255, "glass samples partial coverage at a fractional edge");
     Check(full.GetPixel(18, 26).ToArgb() != full.GetPixel(59, 26).ToArgb(), "glass retains screen-aligned backdrop texture");
     for (int y = 0; y < clip.Height; y++)
      for (int x = 0; x < clip.Width; x++)
       Check(cropped.GetPixel(x, y) == full.GetPixel(x + clip.Left - view.Left, y + clip.Top - view.Top), "glass is invariant to canvas clipping");
    }
   }
  }
  static void CheckDesktopGrid() {
   var work = new Rectangle(0, 40, 1920, 1000);
   var size = new Size(DesktopFolderForm.TileWidth, DesktopFolderForm.TileHeight);
   for (int x = 0; x <= work.Right - 356; x += 4) {
    var widgets = new Rectangle(x, 100, 356, 500);
    var grid = new DesktopGrid(work, widgets);
    var used = new HashSet<Point>();
    for (int index = 0; index < 80; index++) {
     Point cell = grid.Cell(index);
     Check(used.Add(cell) && cell.X >= work.Left && cell.X + size.Width <= work.Right, "desktop cells have distinct in-bounds columns");
     Check(!grid.Reserved.IntersectsWith(new Rectangle(cell, size)), "desktop tiles leave the widget clear");
     Check(grid.SlotAt(cell.X + size.Width / 2, cell.Y + 35) == index, "desktop drop index matches layout");
    }
   }
   var left = new DesktopGrid(work, new Rectangle(0, 100, 356, 500));
   var right = new DesktopGrid(work, new Rectangle(work.Right - 356, 100, 356, 500));
   Check(left.Cell(0).X > left.Reserved.Right && right.Cell(0).X == DesktopFolderForm.EdgePad, "desktop moves to the side with room");
   var narrow = new DesktopGrid(new Rectangle(0, 0, 400, 850), new Rectangle(22, 0, 356, 500));
   Check(narrow.Viewport.Top >= narrow.Reserved.Bottom && narrow.MaxScroll(40) > 0, "narrow layout uses a separate scrolling band");
   Point last = narrow.Cell(39);
   Check(last.Y + size.Height - narrow.MaxScroll(40) <= narrow.Viewport.Bottom, "last desktop slot can be scrolled into view");
  }
  static void CheckCompactCalendar() {
   var months = new[] { new DateTime(2026, 2, 1), new DateTime(2026, 11, 1), new DateTime(2026, 5, 1) };
   int previousBottom = 0;
   foreach (DateTime month in months) {
    Rectangle card = HomeForm.CalendarCardBounds(month, false);
    int days = DateTime.DaysInMonth(month.Year, month.Month);
    if (previousBottom != 0) Check(card.Bottom - previousBottom == 34, "calendar grows by one row");
    previousBottom = card.Bottom;
    Check(HomeForm.CalendarCardBounds(month, true).Bottom - card.Bottom == 24, "calendar reserves one note line");
    Check(card.Bottom - HomeForm.DayCircle(month, days).Bottom == 14, "compact padding below the last row");
    for (int day = 1; day <= days; day++) {
     RectangleF cell = HomeForm.DayCircle(month, day);
     Check(HomeForm.HitCalendarDay(Point.Round(new PointF(cell.X + cell.Width / 2, cell.Y + cell.Height / 2)), month) == day, "calendar day hit matches drawing");
    }
    if (month.DayOfWeek != DayOfWeek.Sunday) {
     RectangleF first = HomeForm.DayCircle(month, 1);
     Check(HomeForm.HitCalendarDay(new Point((int)first.X - 20, (int)first.Y + 15), month) == -1, "leading calendar cell is empty");
    }
    RectangleF last = HomeForm.DayCircle(month, days);
    Check(HomeForm.HitCalendarDay(new Point((int)last.X + 15, (int)last.Y + 45), month) == -1, "under the calendar rows is empty");
   }
  }
  static void CheckBackdropSampling() {
   var area = new Rectangle(-53, 17, 83, 59);
   using (var source = new Bitmap(area.Width, area.Height)) {
    using (var g = Graphics.FromImage(source))
    using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(Point.Empty, area.Size), Color.Navy, Color.Orange, 25f))
     g.FillRectangle(brush, new Rectangle(Point.Empty, area.Size));
    using (var backdrop = Backdrop.FromCapture(source, area))
    using (var whole = backdrop.CopyRegion(area))
    using (var crop = backdrop.CopyRegion(new Rectangle(area.X + 17, area.Y + 11, 31, 23)))
    using (var dimmed = backdrop.TakeDimmed()) {
     var dimmedPixel = Color.FromArgb(System.Runtime.InteropServices.Marshal.ReadInt32(dimmed.Pixels, 26 * dimmed.Stride + 40 * 4));
     Check(dimmed.Size == area.Size && dimmedPixel.A == 255, "opaque dimmed backdrop");
     Check(dimmedPixel.GetBrightness() < whole.GetPixel(40, 26).GetBrightness(), "backdrop dimming");
     Check(whole.GetPixel(0, 0) != whole.GetPixel(area.Width - 1, area.Height - 1), "backdrop preserves the gradient");
     for (int y = 0; y < crop.Height; y++)
      for (int x = 0; x < crop.Width; x++)
       Check(crop.GetPixel(x, y) == whole.GetPixel(x + 17, y + 11), "cropped backdrop matches whole-screen sampling");
    }
   }
  }
 }
}
