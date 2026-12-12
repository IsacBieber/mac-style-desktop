using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;

using MacDesk.Core;

namespace MacDeskNative {
 // `MacDesk.exe --bench [out.txt]`: renders the real UI code offscreen (windows are created
 // but never shown) against a throw-away data folder seeded from this PC's Start menu, and
 // reports milliseconds per frame. Touches neither the screen nor the user's desktop.json.
 internal static class Bench {
  // Older Framework versions can still report timings without allocation counters.
  static readonly Func<long> Allocated = AllocationCounter();
  static Func<long> AllocationCounter() {
   var method = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes);
   return method == null ? null : (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), method);
  }

  internal sealed class Stat {
   public readonly string Name; double sum, max; int n;
   internal long Bytes = -1;
   public Stat(string name) { Name = name; }
   public void Add(double ms) { sum += ms; n++; if (ms > max) max = ms; }
   public double Max { get { return max; } }
   public override string ToString() {
    string timing = String.Format("{0,-28} avg {1,6:0.00} ms   max {2,6:0.00} ms   frames {3}", Name, n == 0 ? 0 : sum / n, max, n);
    return Bytes < 0 || n == 0 ? timing : timing + String.Format("   {0:0.0} B/op", (double)Bytes / n);
   }
  }

  internal static Stat Time(string name, int frames, Action frame) {
   var stat = new Stat(name);
   long before = Allocated == null ? 0 : Allocated();
   for (int i = 0; i < frames; i++) {
    long t0 = Stopwatch.GetTimestamp();
    frame();
    stat.Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
   }
   if (Allocated != null) stat.Bytes = Allocated() - before;
   return stat;
  }

  // The open/close transition of a real folder, offscreen: structural invariants (icons stay
  // inside the glass, move monotonically, land exactly on the open panel's pixels, reversal is
  // continuous) and the cost of a transition frame.
  internal static Stat[] Transition(FolderLayer layer) {
   Rectangle work = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
   var tile = new Rectangle(work.Left + 676, work.Top + 30, Metrics.DesktopIcon, Metrics.DesktopIcon);
   layer.PrepareTransitionForTest(work, tile);
   string problem = layer.CheckTransitionInvariants();
   if (problem != null) throw new InvalidOperationException("Transition invariant failed: " + problem);
   var invariants = new Stat("transition invariants: OK (inside frame, monotonic, lands on layout, reversible)");
   invariants.Add(0);
   // The first frame of an open clears and presents the whole layer once; report it apart.
   var first = new Stat("open/close first frame");
   first.Add(layer.TransitionFrameMs(0));
   var frames = new Stat("open/close transition frame");
   double worst = 0, worstP = 0;
   for (int k = 1; k <= 240; k++) {
    double p = (k <= 120 ? k : 240 - k) / 120.0; // open, then close
    double ms = layer.TransitionFrameMs(p);
    frames.Add(ms);
    if (ms > worst) { worst = ms; worstP = p; }
   }
   layer.TransitionFrameMs(1); // leave it open for the panel benches
   var slowest = new Stat("slowest transition frame at p=" + worstP.ToString("0.000"));
   slowest.Add(worst);
   return new[] { invariants, first, frames, slowest };
  }

  static void SeedReminders(AppController app) {
   string today = Reminders.TodayKey();
   string[] titles = { "交季度报告", "回复设计稿意见", "MacDesk 发布检查", "给妈妈打电话", "买咖啡豆", "整理下载文件夹", "预约体检" };
   for (int i = 0; i < titles.Length; i++) app.AddTodo(titles[i], i == 0 ? Reminders.AddDays(today, -1) : i == 4 ? "" : today);
   app.SetCalendarNote(today, "下午三点评审");
  }

  // The glass popups: open/close frames and the tick animation of the day card, plus PNG
  // snapshots (MACDESK_BENCH_FRAMES) of the day card, agenda, alert and toast.
  static Stat[] Popups(AppController app) {
   string dir = Environment.GetEnvironmentVariable("MACDESK_BENCH_FRAMES");
   Rectangle work = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
   string today = Reminders.TodayKey();
   var stats = new System.Collections.Generic.List<Stat>();
   using (var sheet = new DaySheet(app)) {
    sheet.PrepareForTest(DaySheet.SheetMode.Day, today, work);
    var cold = new Stat("day card first render");
    cold.Add(sheet.FrameMsForTest(0, true));
    stats.Add(cold);
    if (dir != null) using (var shot = sheet.RenderSnapshot()) Save(shot, Path.Combine(dir, "day-sheet.png"));
    int k = 0;
    stats.Add(Time("day card open/close frame", 240, delegate { int i = k++; sheet.FrameMsForTest((i < 120 ? i : 240 - i) / 120.0, false); }));
    stats.Add(Time("day card fresh content", 24, delegate {
     using (var next = new DaySheet(app)) {
      next.PrepareForTest(DaySheet.SheetMode.Day, today, work);
      next.FrameMsForTest(0, true);
     }
    }));
    using (var sample = new Bitmap(DaySheet.CardWidth, Math.Max(work.Height, 800))) {
     using (var g = Graphics.FromImage(sample))
     using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(Point.Empty, sample.Size), Color.MidnightBlue, Color.DarkGoldenrod, 28f))
      g.FillRectangle(brush, 0, 0, sample.Width, sample.Height);
     stats.Add(Time("day card frosted redraw", 24, delegate {
      sheet.UseBackdropForTest(sample);
      sheet.FrameMsForTest(1, true);
     }));
     if (dir != null) using (var shot = sheet.RenderSnapshot()) Save(shot, Path.Combine(dir, "day-frosted.png"));
    }
    sheet.TickFirstForTest();
    stats.Add(Time("day card tick animation", 240, delegate { sheet.StepForTest(1 / 240.0); sheet.FrameMsForTest(1, true); }));
    sheet.BeginNewForTest();
    stats.Add(Time("day card typing redraw", 120, delegate { sheet.HandleChar('字'); sheet.FrameMsForTest(1, true); }));
    sheet.PrepareForTest(DaySheet.SheetMode.Agenda, today, work);
    if (dir != null) using (var shot = sheet.RenderSnapshot()) Save(shot, Path.Combine(dir, "agenda-sheet.png"));
   }
   if (dir != null) {
    using (var alert = new AlertSheet(app)) {
     alert.SizeCardForTest(alert.Measure("移除“开发空间”？", "文件夹里的快捷入口会一起移除，原有应用和文件会保留。", "移除"));
     using (var shot = alert.RenderSnapshot()) Save(shot, Path.Combine(dir, "alert.png"));
    }
    using (var toast = new Toast(app)) {
     toast.SizeCardForTest(toast.Measure("目标已不存在，请编辑入口更新路径。", work.Width));
     using (var shot = toast.RenderSnapshot()) Save(shot, Path.Combine(dir, "toast.png"));
    }
   }
   return stats.ToArray();
  }

  static void FullDay(string root, StringBuilder report) {
   string day = Reminders.TodayKey();
   CoreTests.SeedFullDay(root, day);
   using (var app = new AppController(root, false))
   using (var sheet = new DaySheet(app)) {
    report.AppendLine("Stress test: " + app.Data.todos.Count + " reminders on one day");
    sheet.PrepareForTest(DaySheet.SheetMode.Day, day, new Rectangle(0, 0, 1280, 800));
    sheet.FrameMsForTest(1, true);
    int frame = 0;
    report.AppendLine(Time("long day scroll + render", 480, delegate {
     if (frame++ % 24 == 0) sheet.HandleKey(System.Windows.Forms.Keys.PageDown);
     sheet.StepForTest(1 / 240.0);
     sheet.FrameMsForTest(1, true);
    }).ToString());
    DateTime month = Reminders.Parse(day);
    report.AppendLine(Time("calendar markers", 500, delegate {
     TodoQueries.DayMarkers(app.Data, month.Year, month.Month);
    }).ToString());
    int edit = 0;
    report.AppendLine(Time("save reminder rename", 10, delegate {
     app.Service.RenameTodo("todo0", "修改 " + edit++);
    }).ToString());
    sheet.BenchmarkReflow(report);
   }
  }

  static void BusyAgenda(string root, StringBuilder report) {
   DateTime today = Reminders.Today();
   CoreTests.SeedBusyAgenda(root, today);
   using (var start = new System.Threading.ManualResetEventSlim(false))
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = new DaySheet(app)) {
    IntPtr handle = app.Home.Handle;
    sheet.PrepareForTest(DaySheet.SheetMode.Agenda, Reminders.Key(today), new Rectangle(0, 0, 1280, 800));
    sheet.RefreshForTest();
    report.AppendLine(Time("4800 agenda refresh", 40, sheet.RefreshForTest).ToString());
    // Keep the writer waiting to measure the key handler and layout alone.
    app.QueueReminderWork(s => start.Wait(20000));
    try {
     report.AppendLine(Time("4800 agenda pending add", 12, delegate {
      sheet.HandleChar('新');
      sheet.HandleKey(System.Windows.Forms.Keys.Enter);
     }).ToString());
     if (app.Data.todos.Count != 4800 || sheet.RowCount != 4815)
      throw new InvalidOperationException("Pending rows do not match the 4800 reminders, 12 additions and three layout rows.");
    } finally { start.Set(); }
    app.Quit();
    if (app.Data.todos.Count != 4812) throw new InvalidOperationException("Queued additions were not committed on exit.");
   }
  }

  static void CalendarHistory(StringBuilder report) {
   var data = new DesktopData();
   DateTime first = new DateTime(2020, 1, 1);
   for (int i = 0; i < 5000; i++) {
    string key = Reminders.Key(first.AddDays(i));
    data.notes[key] = "历史备忘";
    data.todos.Add(new DeskTodo { id = "entry" + i, title = "历史提醒", due = key, done = i % 3 == 0 });
   }
   int n = 0;
   Action query = delegate {
    DateTime month = first.AddMonths(n++);
    var marks = TodoQueries.DayMarkers(data, month.Year, month.Month);
    var expected = TodoQueries.DayMark.Note;
    if ((month - first).Days % 3 != 0) expected |= TodoQueries.DayMark.OpenTodos;
    if (marks[1] != expected) throw new InvalidOperationException("Month marker mismatch");
   };
   report.AppendLine(Time("5000 notes distinct months", 160, query).ToString());
   n = 0;
   report.AppendLine(Time("5000 notes month markers", 600, delegate {
    n %= 120;
    query();
   }).ToString());
  }

  static void LabelLookups(StringBuilder report) {
   using (var labels = new TextSprites()) {
    var titles = new string[16];
    for (int i = 0; i < titles.Length; i++) titles[i] = "提醒测试 " + i;
    Action rows = delegate {
     foreach (string title in titles)
      labels.Get(title, Ui.Cjk, FontStyle.Regular, Theme.Body, Theme.Label, 0.15f, 240);
    };
    rows();
    report.AppendLine(Time("16 cached reminder labels", 1000, rows).ToString());
   }
  }

  // Premultiplied snapshot over a neutral backdrop so translucency is visible.
  static void Save(Bitmap shot, string path) {
   using (var copy = new Bitmap(shot.Width, shot.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
   using (var g = Graphics.FromImage(copy)) {
    g.Clear(Color.FromArgb(255, 40, 44, 52));
    g.DrawImage(shot, 0, 0, shot.Width, shot.Height);
    copy.Save(path, System.Drawing.Imaging.ImageFormat.Png);
   }
  }

  internal static int Run(string output) {
   string root = Path.Combine(Path.GetTempPath(), "MacDeskBench-" + Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(root);
   var report = new StringBuilder();
   report.AppendLine("MacDesk offscreen benchmark  " + DateTime.Now.ToString("s"));
   try {
    using (var app = new AppController(root, false, true)) {
     int items = 0; foreach (var g in app.Data.groups) items += g.items.Count;
     report.AppendLine("groups " + app.Data.groups.Count + ", items " + items);
     SeedReminders(app);
     using (var desk = new DesktopFolderForm(app))
      foreach (Stat s in desk.Bench()) report.AppendLine(s.ToString());
     foreach (Stat s in app.Home.Bench()) report.AppendLine(s.ToString());
     foreach (Stat s in Popups(app)) report.AppendLine(s.ToString());
     DeskGroup biggest = null;
     foreach (var g in app.Data.groups) if (biggest == null || g.items.Count > biggest.items.Count) biggest = g;
     if (biggest != null) using (var panel = new FolderLayer(app, biggest.id)) {
      panel.WarmCaches(true); // measure steady rendering with already-loaded icons and labels
      foreach (Stat s in Transition(panel)) report.AppendLine(s.ToString());
      foreach (Stat s in panel.Bench()) report.AppendLine(s.ToString());
     }
     if (biggest != null) using (var panel = new FolderLayer(app, biggest.id))
      foreach (Stat s in panel.BenchLargePicker()) report.AppendLine(s.ToString());
     app.Quit();
    }
    using (var app = new AppController(Path.Combine(root, "drag"), false)) {
     var fixture = FolderLayer.DragFixture(app.Service.Root, 2000);
     app.Service.AddGroup(fixture);
     using (var panel = new FolderLayer(app, fixture.id))
      foreach (Stat s in panel.BenchDragTargets()) report.AppendLine(s.ToString());
    }
    FullDay(Path.Combine(root, "full-day"), report);
    CalendarHistory(report);
    LabelLookups(report);
    BusyAgenda(Path.Combine(root, "busy-agenda"), report);
    string shots = Environment.GetEnvironmentVariable("MACDESK_BENCH_FRAMES");
    DaySheet.CheckPendingAdds(Path.Combine(root, "queued-adds"), shots);
    report.AppendLine("day card pending adds + ordered saves + conflict: OK");
    DaySheet.CheckDraftRecovery(Path.Combine(root, "draft-recovery"), shots);
    DaySheet.CheckUnwritableDrafts(Path.Combine(root, "draft-unwritable"), shots);
    report.AppendLine("day card save conflict + restart + retry: OK");
    report.AppendLine("day card unwritable draft + conflict + discard: OK");
   } catch (Exception ex) {
    report.AppendLine("FAILED: " + ex);
    File.WriteAllText(output, report.ToString(), Encoding.UTF8);
    return 1;
   } finally {
    try { Directory.Delete(root, true); } catch { }
   }
   File.WriteAllText(output, report.ToString(), Encoding.UTF8);
   return 0;
  }
 }
}
