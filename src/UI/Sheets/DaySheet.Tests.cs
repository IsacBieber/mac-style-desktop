using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using MacDesk.Core;

namespace MacDeskNative {
 internal sealed partial class DaySheet {
  internal void BenchmarkReflow(System.Text.StringBuilder report) {
   // The save and the initial checkbox animation aren't part of the reorder frame.
   Toggle(rows[0].Todo);
   for (int i = 0; i < 53; i++) StepForTest(1 / 60.0);
   scroll.Snap(contentHeight - ViewHeight - RowH * 4);
   FrameMsForTest(1, true);
   report.AppendLine(Bench.Time("5000 reflow start", 1, delegate { StepForTest(0.02); }).ToString());
   if (rows[0].Todo.id != "todo1") throw new Exception("Reflow benchmark never moved the completed row.");
   report.AppendLine(Bench.Time("5000 reflow hit x32", 60, delegate {
    for (int j = 0; j < 32; j++) {
     if (RowAt(new Point(24, HeaderH + j * 7)) < 0) throw new Exception("Reflow missed a visible row.");
    }
   }).ToString());
   report.AppendLine(Bench.Time("5000 reflow step", 72, delegate { StepForTest(1 / 240.0); }).ToString());
   report.AppendLine(Bench.Time("5000 reflow scroll + render", 90, delegate {
    scroll.Target -= 3;
    StepForTest(1 / 240.0);
    FrameMsForTest(1, true);
   }).ToString());
  }

  internal static void CheckAgendaOrder(string root) {
   string today = Reminders.TodayKey(), yesterday = Reminders.AddDays(today, -1), tomorrow = Reminders.AddDays(today, 1);
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = CreateWithUiTarget(app)) {
    var a = app.Service.AddTodo("今天", today);
    var b = app.Service.AddTodo("昨天", yesterday);
    var c = app.Service.AddTodo("未定", "");
    var d = app.Service.AddTodo("明天", tomorrow);
    app.Service.SetTodoDone(a.id, true);
    DrainEdits(app);
    sheet.PrepareForTest(SheetMode.Agenda, today, new Rectangle(0, 0, 960, 540));
    sheet.ExpectAgenda(b.id, c.id);
    app.ToggleTodoSoon(a.id, false);
    sheet.pendingAdds.Add(new DeskTodo { id = "next", due = tomorrow });
    sheet.pendingAdds.Add(new DeskTodo { id = "now", due = today });
    sheet.pendingAdds.Add(new DeskTodo { id = "past", due = yesterday });
    sheet.pendingAdds.Add(new DeskTodo { id = "earlier", due = Reminders.AddDays(today, -2) });
    sheet.pendingAdds.Add(new DeskTodo { id = b.id, due = yesterday }); // published but callback pending
    sheet.RefreshForTest();
    sheet.ExpectAgenda("earlier", b.id, "past", a.id, "now", c.id);
    app.ToggleTodoSoon(a.id, true);
    sheet.todayKey = tomorrow;
    sheet.RefreshForTest();
    sheet.ExpectAgenda("earlier", b.id, "past", "now", d.id, "next", c.id);
    app.Service.SetTodoDue(c.id, Reminders.AddDays(today, -3));
    sheet.RefreshForTest();
    sheet.ExpectAgenda(c.id, "earlier", b.id, "past", "now", d.id, "next");
    sheet.PrepareForTest(SheetMode.Day, today, new Rectangle(0, 0, 960, 540));
    if (sheet.agendaSource != null || sheet.agendaRows.Count != 0) throw new Exception("Day view retained agenda order.");
    if (sheet.rows.Count != 4 || !sheet.rows[0].Saving || sheet.rows[0].Todo.id != "now" ||
        sheet.rows[1].Saving || sheet.rows[1].Todo.id != a.id)
     throw new Exception("Pending additions must precede completed rows and stay on their own day.");
    sheet.pendingAdds.Clear();
    sheet.RefreshForTest();
    if (sheet.rows.Count != 3 || sheet.rows[0].Todo.id != a.id) throw new Exception("Removed preview survived a refresh.");
    app.Quit();
   }
  }

  void ExpectAgenda(params string[] ids) {
   int i = 0;
   foreach (var row in rows) {
    if (row.Kind != RowKind.Todo) continue;
    if (i >= ids.Length || ids[i++] != row.Todo.id) throw new Exception("Agenda order after a tick, save or day change.");
    if (row.Saving != (app.Service.FindTodo(row.Todo.id) == null)) throw new Exception("Pending status disagrees with published IDs.");
   }
   if (i != ids.Length || openCount != i) throw new Exception("Agenda entry count.");
  }

  internal static void CheckReflow(string root) {
   string day = Reminders.TodayKey();
   CoreTests.SeedFullDay(root, day, 24);
   using (var app = new AppController(root, false))
   using (var sheet = new DaySheet(app)) {
    sheet.PrepareForTest(SheetMode.Day, day, new Rectangle(0, 0, 960, 540));
    var reference = new Dictionary<Row, Spring>();
    foreach (var row in sheet.rows) reference.Add(row, new Spring(row.Y, 0.3, 0.9));
    Row first = sheet.rows[0];
    sheet.Toggle(first.Todo);
    sheet.StepForTest(LingerSeconds + 0.01);
    if (sheet.runs.Count != 3 || sheet.rows[23] != first)
     throw new Exception("Expected one run for the open reminders, one for the completed row and one for the footer.");
    var pointer = new Point(24, sheet.HeaderH + RowH / 2);
    sheet.OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, ShadowPad + pointer.X, ShadowPad + pointer.Y, 0));
    sheet.OnCardMouseDown(pointer, MouseButtons.Left);
    int crossings = 0;
    for (int frame = 0; frame < 180; frame++) {
     if (frame == 5) sheet.RefreshForTest(); // a save finishes during reflow
     if (frame == 9) {
      sheet.OnCardMouseUp(pointer, MouseButtons.Left);
      if (!app.Service.FindTodo("todo0").done || app.Service.FindTodo("todo1").done)
       throw new Exception("A press released over a different row changed a reminder.");
      sheet.Toggle(first.Todo); // reverse before reaching the bottom
     }
     if (frame == 15 || frame == 22) {
      app.Service.SetTodoDone("todo7", frame == 15);
      sheet.RefreshForTest(); // split the moving range, then reverse the middle row
     }
     if (frame == 30) sheet.scroll.Target = sheet.contentHeight - sheet.ViewHeight;
     if (frame == 65) sheet.scroll.Target = 0;
     foreach (var row in sheet.rows) {
      var spring = reference[row];
      spring.Target = row.Target;
      spring.Step(1 / 120.0);
     }
     sheet.StepForTest(1 / 120.0);
     foreach (var row in sheet.rows)
      if (Math.Abs(reference[row].Value - row.Y) > 0.001) throw new Exception("Reflow broke position or velocity continuity.");
     // Use the original paint order as an independent reference for every scanline.
     for (int y = sheet.HeaderH; y < sheet.CardSize.Height - BottomPad; y++) {
      int expected = -1;
      for (int i = 0; i < sheet.rows.Count; i++) {
       var row = sheet.rows[i];
       float top = sheet.RowTop(row);
       if (row.Fade.F <= 0.01f || y < top || y >= top + row.Height) continue;
       if (expected >= 0) crossings++;
       expected = i;
      }
      if (sheet.RowAtForTest(y) != expected) throw new Exception("Reflow hit test disagrees with paint order.");
     }
     if (frame % 6 == 0) {
      sheet.FrameMsForTest(1, true);
      if (sheet.hoverRow != sheet.RowAt(pointer)) throw new Exception("Hover stayed on a scrolled-away row.");
     }
    }
    if (crossings == 0 || sheet.runs.Count != 1 || sheet.StepForTest(1 / 60.0))
     throw new Exception("Reflow did not cross and settle.");
    app.Quit();
   }
  }

  internal static void CheckRowReuse(string root) {
   string day = Reminders.TodayKey();
   var work = new Rectangle(0, 0, 1280, 800);
   using (var app = new AppController(root, false))
   using (var sheet = new DaySheet(app)) {
    var one = app.Service.AddTodo("第一条", day);
    var two = app.Service.AddTodo("第二条", day);
    sheet.PrepareForTest(SheetMode.Day, day, work);
    Row first = sheet.rows[0], second = sheet.rows[1];
    app.Service.RenameTodo(one.id, "已修改");
    sheet.RefreshForTest();
    if (sheet.rows[0] != first || first.Todo.title != "已修改" || !first.EffectsSettled || sheet.effectRows.Count != 0)
     throw new Exception("An unchanged row position must reuse layout and read the new snapshot.");
    sheet.Toggle(first.Todo);
    sheet.StepForTest(0.05);
    float mid = first.Check.F;
    sheet.Toggle(first.Todo);
    if (mid <= 0 || mid >= 1 || first.Check.F != mid) throw new Exception("Reversing a tick jumped to an endpoint.");
    for (int i = 0; i < 90; i++) sheet.StepForTest(1 / 60.0);
    if (!first.EffectsSettled || first.Check.F != 0 || sheet.rows[0] != first) throw new Exception("Reversed tick changed row order.");
    sheet.Toggle(first.Todo);
    for (int i = 0; i < 120; i++) sheet.StepForTest(1 / 60.0);
    if (sheet.rows[0] != second || sheet.rows[1] != first || first.Check.F != 1 ||
        first.Y != RowH || second.Y != 0 || sheet.effectRows.Count != 0)
     throw new Exception("Completed reminder failed to land after open rows.");
    app.Service.DeleteTodo(one.id);
    sheet.RefreshForTest();
    if (sheet.states.ContainsValue(first) || sheet.rows[0] != second || second.Todo.id != two.id)
     throw new Exception("Removed reminder retained its row.");
    sheet.PrepareForTest(SheetMode.Agenda, day, work);
    if (sheet.rows[1] != second || second.Y != SectionH || !second.EffectsSettled)
     throw new Exception("Switching to agenda kept a stale day position.");
    sheet.Toggle(second.Todo);
    for (int i = 0; i < 68; i++) sheet.StepForTest(1 / 60.0);
    if (!sheet.rows.Contains(second) || second.Fade.F > 0.01f || sheet.RowAtForTest(sheet.HeaderH + SectionH + 10) != -1)
     throw new Exception("A fully faded agenda row still accepts clicks.");
    for (int i = 68; i < 120; i++) sheet.StepForTest(1 / 60.0);
    if (sheet.states.ContainsValue(second) || sheet.rows.Count != 1 || sheet.rows[0].Kind != RowKind.Add)
     throw new Exception("Completed agenda row did not fade out.");
    app.Quit();
   }
  }

  internal static void CheckDraftRecovery(string root, string shots = null) {
   const string day = "2028-02-29", text = "整理本周设计评审记录";
   var work = new Rectangle(0, 0, 1280, 800);
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = new DaySheet(app)) {
    app.Service.AddTodo("准备展示材料", day);
    app.Service.AddTodo("核对下周日程", day);
    sheet.PrepareForTest(SheetMode.Day, day, work);
    new DeskService(root).SetNote(day, "下午三点，会议室 A");
    foreach (char c in text) sheet.HandleChar(c);
    app.RegisterPopup(sheet);
    app.Quit(); // conflict during final save, before any UI callback
   }
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = CreateWithUiTarget(app)) {
    DrainEdits(app);
    sheet.PrepareForTest(SheetMode.Day, day, work);
    if (sheet.drafts.Count != 1 || sheet.drafts[0].Text != text || app.Data.todos.Count != 2 ||
        sheet.RowAtForTest(sheet.DraftBounds.Bottom - 1) != -1 || sheet.RowAtForTest(sheet.HeaderH) != 0)
     throw new Exception("Draft recovery or banner hit test failed");
    if (shots != null) using (var image = sheet.RenderSnapshot())
     image.Save(System.IO.Path.Combine(shots, "day-unsaved.png"), System.Drawing.Imaging.ImageFormat.Png);
    sheet.HandleChar('新');
    Rectangle retry = sheet.DraftRetryBounds;
    sheet.OnCardMouseUp(new Point(retry.X + 30, retry.Y + 24), MouseButtons.Left);
    if (sheet.drafts.Count != 1) throw new Exception("A release alone triggered retry");
    sheet.OnCardMouseDown(new Point(retry.X + 30, retry.Y + 24), MouseButtons.Left);
    sheet.OnCardMouseUp(new Point(retry.X + 30, retry.Y + 24), MouseButtons.Left);
    sheet.RetryDraft(); // repeated clicks are ignored while an attempt is still in flight
    DrainEdits(app);
    sheet.RefreshForTest();
    if (sheet.drafts.Count != 0 || sheet.EditText != "新" || !sheet.Editing || sheet.RowAtForTest(64) != 0)
     throw new Exception("Retry disturbed the active field or left a stale banner");
    if (shots != null) {
     for (int i = 0; i < 60; i++) sheet.StepForTest(1 / 60.0);
     using (var image = sheet.RenderSnapshot())
      image.Save(Path.Combine(shots, "day-recovered.png"), System.Drawing.Imaging.ImageFormat.Png);
    }
    sheet.HandleKey(Keys.Escape);
   }
   var saved = new DeskService(root);
   if (saved.Data.todos.Count != 3 || saved.Data.todos[2].title != text || saved.GetNote(day) != "下午三点，会议室 A" ||
       saved.ReadReminderDrafts().Count != 0) throw new Exception("Retry after restart failed");
  }

  static DaySheet CreateWithUiTarget(AppController app) {
   IntPtr ui = app.Home.Handle;
   return new DaySheet(app);
  }

  static void DrainEdits(AppController app) {
   using (var done = new ManualResetEventSlim(false)) {
    app.QueueReminderWork(s => done.Set());
    if (!done.Wait(10000)) throw new Exception("Reminder work timed out");
    Application.DoEvents();
   }
  }

  internal static void CheckPendingAdds(string root, string shots = null) {
   string day = Reminders.TodayKey();
   const string title = "同步会议记录";
   var work = new Rectangle(0, 0, 1280, 800);
   using (var start = new ManualResetEventSlim(false))
   using (var firstSaved = new ManualResetEventSlim(false))
   using (var resume = new ManualResetEventSlim(false))
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = CreateWithUiTarget(app)) {
    app.Service.AddTodo("准备评审材料", day);
    app.Service.AddTodo("预约体检", "");
    sheet.PrepareForTest(SheetMode.Day, day, work);
    app.QueueReminderWork(s => start.Wait(10000));
    try {
     foreach (char c in title) sheet.HandleChar(c);
     sheet.HandleKey(Keys.Enter);
     if (!sheet.Editing || sheet.EditText != "" || sheet.rows.Count != 4 || !sheet.rows[1].Saving ||
         sheet.rows[1].Trailing != "保存中" || app.Data.todos.Count != 2)
      throw new Exception("Enter must display a pending row before the writer is released.");
     app.QueueReminderWork(s => { firstSaved.Set(); resume.Wait(10000); });
     foreach (char c in title) sheet.HandleChar(c);
     sheet.HandleKey(Keys.Tab);
     foreach (char c in "更新设计稿") sheet.HandleChar(c);
     for (int i = 0; i < 60; i++) sheet.StepForTest(1 / 60.0);
     if (shots != null) using (var image = sheet.RenderSnapshot()) image.Save(Path.Combine(shots, "day-pending.png"));
     var one = sheet.rows[1];
     var two = sheet.rows[2];
     if (sheet.pendingAdds.Count != 2 || !two.Saving || one.Todo.id == two.Todo.id)
      throw new Exception("Separate queued additions with the same text must have separate identities.");
     var at = new Point(PadX + 12, sheet.HeaderH + RowH + 20);
     sheet.OnCardMouseDown(at, MouseButtons.Left);
     start.Set();
     if (!firstSaved.Wait(10000)) throw new Exception("First queued addition timed out.");
     sheet.RefreshForTest(); // worker published the first save before the UI callbacks
     sheet.OnCardMouseUp(at, MouseButtons.Left);
     if (one.Saving || !two.Saving || sheet.rows[1] != one || sheet.rows.Count != 5 ||
         app.HasPendingTicks || sheet.EditText != "更新设计稿")
      throw new Exception("A pending row was duplicated, toggled or disturbed the next input.");
     resume.Set();
     DrainEdits(app);
     sheet.RefreshForTest();
     if (sheet.pendingAdds.Count != 0 || two.Saving || sheet.rows[2] != two || app.Data.todos.Count != 4 ||
         sheet.EditText != "更新设计稿" || app.Data.todos[2].id != one.Todo.id || app.Data.todos[3].id != two.Todo.id)
      throw new Exception("Saved additions must keep their positions, IDs and current input.");
     if (shots != null) using (var image = sheet.RenderSnapshot()) image.Save(Path.Combine(shots, "day-saved.png"));
     sheet.HandleKey(Keys.Escape);
     sheet.OnCardMouseDown(at, MouseButtons.Left);
     sheet.OnCardMouseUp(new Point(at.X, at.Y + RowH), MouseButtons.Left);
     sheet.OnCardMouseDown(at, MouseButtons.Left);
     sheet.OnCardMouseUp(new Point(TextX + 15, at.Y), MouseButtons.Left);
     if (sheet.Editing || app.HasPendingTicks) throw new Exception("Cross-row or cross-control release triggered an action.");
     var label = new Point(TextX + 15, at.Y);
     sheet.OnCardMouseDown(label, MouseButtons.Left);
     sheet.OnCardMouseUp(label, MouseButtons.Left);
     if (sheet.editTodoId != one.Todo.id || sheet.EditText != title) throw new Exception("Saved reminder cannot be edited.");
     sheet.HandleKey(Keys.Escape);
    } finally { start.Set(); resume.Set(); }

    new DeskService(root).SetNote(day, "保留外部备注");
    start.Reset();
    app.QueueReminderWork(s => start.Wait(10000));
    try {
     sheet.PrepareForTest(SheetMode.Agenda, day, work);
     foreach (char c in "核对时间") sheet.HandleChar(c);
     sheet.HandleKey(Keys.Enter);
     if (!sheet.rows[4].Saving || sheet.rows[5].Kind != RowKind.Section || sheet.rows[6].Todo.due != "")
      throw new Exception("Pending reminder must follow today's items and precede undated ones.");
     sheet.HandleKey(Keys.Escape);
     sheet.PrepareForTest(SheetMode.Day, Reminders.AddDays(day, 1), work);
     if (sheet.rows.Count != 2) throw new Exception("Pending reminder leaked to a different day.");
     sheet.PrepareForTest(SheetMode.Day, day, work);
     if (!sheet.rows[3].Saving) throw new Exception("Switching back lost a pending reminder.");
     sheet.HandleChar('下');
    } finally { start.Set(); }
    DrainEdits(app);
    sheet.RefreshForTest();
    if (sheet.pendingAdds.Count != 0 || sheet.drafts.Count != 1 || sheet.drafts[0].Text != "核对时间" ||
        sheet.rows.Count != 5 || sheet.EditText != "下" || app.Service.ReadReminderDrafts().Count != 1)
     throw new Exception("Failed additions must leave the list and appear once in draft recovery.");
    sheet.HandleKey(Keys.Escape);
    app.Quit();
   }
  }

  internal static void CheckQueuedTicks(string root) {
   string day = Reminders.TodayKey();
   CoreTests.SeedFullDay(root, day, 3);
   using (var gate = new ManualResetEventSlim(false))
   using (var published = new ManualResetEventSlim(false))
   using (var finish = new ManualResetEventSlim(false))
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = CreateWithUiTarget(app)) {
    DrainEdits(app);
    sheet.PrepareForTest(SheetMode.Day, day, new Rectangle(0, 0, 1280, 800));
    var initial = app.Data;
    Row first = sheet.rows[0];
    sheet.Toggle(first.Todo);
    sheet.Toggle(first.Todo);
    if (app.HasPendingTicks || sheet.lingering.Count != 0 || sheet.openCount != 3 || app.Data != initial)
     throw new Exception("Undo before the timer fired left a pending tick or a stale preview.");
    app.ToggleTodoSoon("todo1", true);
    app.ToggleTodoSoon("todo2", true);
    app.ToggleTodoSoon("todo1", false);
    app.FlushTodoTicks();
    DrainEdits(app);
    if (app.HasPendingTicks || app.Data.todos[1].done || !app.Data.todos[2].done)
     throw new Exception("Undo cancelled a neighbouring tick.");

    // The first write is queued but not visible in Data. Repeated reversals
    // must leave the final undo queued, even though it matches that old snapshot.
    app.QueueReminderWork(s => gate.Wait(10000));
    try {
     app.ToggleTodoSoon("todo0", true);
     app.FlushTodoTicks();
     app.QueueReminderWork(s => { published.Set(); finish.Wait(10000); });
     app.ToggleTodoSoon("todo0", false);
     app.ToggleTodoSoon("todo0", true);
     app.ToggleTodoSoon("todo0", false);
     app.FlushTodoTicks();
     gate.Set();
     if (!published.Wait(10000)) throw new Exception("First tick timed out.");
     Application.DoEvents();
     if (!app.Data.todos[0].done || !app.HasPendingTicks || app.IsTodoDone(app.Data.todos[0]))
      throw new Exception("A stale completion replaced the pending undo.");
     finish.Set();
     DrainEdits(app);
     if (app.HasPendingTicks || app.Data.todos[0].done) throw new Exception("Undo did not finish.");
    } finally { gate.Set(); finish.Set(); }
    app.Quit();
   }
   var saved = new DeskService(root).Data.todos;
   if (saved[0].done || saved[0].completed != "" || saved[1].done || !saved[2].done)
    throw new Exception("Unexpected saved states after rapid ticks.");
  }

  internal static void CheckQueuedEditing(string root) {
   const string day = "2028-02-29";
   var problems = new List<string>();
   using (var release = new ManualResetEventSlim(false))
   using (var halfway = new ManualResetEventSlim(false))
   using (var resume = new ManualResetEventSlim(false))
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = CreateWithUiTarget(app)) {
    var todo = app.Service.AddTodo("原名", day);
    app.Service.SetNote(day, "原备注");
    sheet.PrepareForTest(SheetMode.Day, day, new Rectangle(0, 0, 1280, 800));
    app.QueueReminderWork(s => release.Wait(10000));
    try {
     sheet.BeginRename(todo);
     sheet.HandleChar('甲');
     sheet.HandleKey(Keys.Enter);
     sheet.BeginNote();
     sheet.HandleChar('乙');
     sheet.HandleKey(Keys.Enter);
     app.QueueReminderWork(s => { halfway.Set(); resume.Wait(10000); });
     sheet.RefreshForTest();
     sheet.BeginRename(todo);
     if (sheet.EditText != "原名甲") problems.Add("stale title");
     sheet.HandleChar('丙');
     sheet.HandleKey(Keys.Enter);
     sheet.BeginNote();
     if (sheet.EditText != "原备注乙") problems.Add("stale note");
     sheet.HandleChar('丁');
     sheet.HandleKey(Keys.Enter);
     if (app.Service.GetNote(day) != "原备注" || app.Service.FindTodo(todo.id).title != "原名")
      problems.Add("modified published snapshot while queued");
     release.Set();
     if (!halfway.Wait(10000)) throw new Exception("First edit batch timed out");
     Application.DoEvents();
     if (sheet.DisplayTitle(todo) != "原名甲丙" || sheet.DisplayNote() != "原备注乙丁")
      problems.Add("older completion cleared the pending edits");
     resume.Set();
     DrainEdits(app);
     if (sheet.pendingTitles.Count != 0 || sheet.pendingNotes.Count != 0)
      problems.Add("pending text outlived its completion");
     sheet.BeginRename(todo); // the old row may still be on screen before its next rebuild
     if (sheet.EditText != "原名甲丙") problems.Add("stale row reopened after completion");
     sheet.HandleKey(Keys.Escape);
    } finally { release.Set(); resume.Set(); }
   }
   var saved = new DeskService(root);
   if (saved.Data.todos[0].title != "原名甲丙" || saved.GetNote(day) != "原备注乙丁")
    problems.Add("lost text after queue drained");
   if (problems.Count > 0) throw new Exception("Queued edit checks: " + String.Join(", ", problems));
  }

  internal static void CheckUnwritableDrafts(string root, string shots = null) {
   const string day = "2028-02-29";
   using (var app = new AppController(root, false, false, queueReminderWrites: true))
   using (var sheet = CreateWithUiTarget(app)) {
    app.Service.SetNote(day, "初稿");
    sheet.PrepareForTest(SheetMode.Day, day, new Rectangle(0, 0, 1280, 800));
    File.WriteAllText(Path.Combine(root, "UnsavedReminders"), "保留原文件");
    new DeskService(root).SetNote(day, "来自其他窗口");
    sheet.BeginNote();
    sheet.HandleChar('改');
    sheet.HandleKey(Keys.Enter);
    sheet.HandleChar('新');
    DrainEdits(app);
    if (sheet.drafts.Count != 1 || !sheet.memoryOnly.Contains(sheet.drafts[0]) || sheet.drafts[0].Text != "初稿改" || sheet.EditText != "新" ||
        sheet.pendingNotes.Count != 0 || File.ReadAllText(Path.Combine(root, "UnsavedReminders")) != "保留原文件")
     throw new Exception("Unwritable draft directory must retain text without touching other files");
    sheet.RetryDraft();
    DrainEdits(app);
    if (sheet.draftBusy || sheet.drafts.Count != 1 || app.Service.GetNote(day) != "来自其他窗口")
     throw new Exception("Conflicting retry must leave only one draft and protect newer text");
    if (shots != null) {
     sheet.RefreshForTest();
     using (var image = sheet.RenderSnapshot())
      image.Save(Path.Combine(shots, "day-volatile.png"), System.Drawing.Imaging.ImageFormat.Png);
    }
    sheet.DiscardDraft(sheet.drafts[0]);
    DrainEdits(app);
    if (sheet.drafts.Count != 0 || sheet.memoryOnly.Count != 0 || sheet.EditText != "新" ||
        app.Service.GetNote(day) != "来自其他窗口") throw new Exception("Discard affected unrelated text");
   }
  }
 }
}
