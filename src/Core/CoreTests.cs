using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace MacDesk.Core {
 // Backend self-tests (run by `MacDesk.exe --self-test`). Exercise DeskService against a
 // throw-away root; no window is created. Keep these passing when changing the backend.
 public static class CoreTests {
  static void Check(bool value, string name) { if (!value) throw new Exception("Self test failed: " + name); }

  internal static void SeedFullDay(string root, string day, int count = DesktopStore.MaxTodos) {
   new DesktopStore(root).Edit(d => {
    for (int i = 0; i < count; i++)
     d.todos.Add(new DeskTodo { id = "todo" + i, title = "提醒事项 " + i, due = day });
   });
  }

  internal static void SeedBusyAgenda(string root, DateTime today) {
   new DesktopStore(root).Edit(d => {
    for (int i = 0; i < 4800; i++)
     d.todos.Add(new DeskTodo { id = "todo" + i, title = "发布前确认 " + i,
      due = today.AddDays(-(i % 30)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });
   });
  }

  internal static void SeedPicker(AppCatalog catalog, string root, int count) {
   var apps = new System.Collections.Generic.List<DeskItem>(count);
   for (int i = 0; i < count; i++) {
    string title = "工具 " + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
    string target = Path.Combine(root, title + ".exe");
    apps.Add(new DeskItem { id = target, type = "app", title = title, target = target });
   }
   catalog.LoadForBenchmark(apps);
  }

  public static void Run(string root) {
   Directory.CreateDirectory(root);
   string file = Path.Combine(root, "原文件.txt");
   File.WriteAllText(file, "UNCHANGED");
   var svc = new DeskService(root);
   int changes = 0;
   svc.Changed += delegate { changes++; };

   svc.AddGroup(new DeskGroup { id = "one", title = "分类一", subtitle = "" });
   svc.AddGroup(new DeskGroup { id = "two", title = "分类二", subtitle = "" });
   svc.AddPaths("one", new[] { file }, -1);
   string first = svc.Data.groups[0].items[0].id;
   svc.AddUrl("one", "https://example.com/", -1);
   string second = svc.Data.groups[0].items[1].id;
   Check(changes == 4, "Changed fires once per successful edit");

   svc.RenameItem("one", first, "重命名文件");
   Check(svc.Data.groups[0].items[0].title == "重命名文件", "rename item");
   svc.RenameGroup("one", "核心开发");
   Check(svc.Data.groups[0].title == "核心开发", "rename group");
   bool threw = false;
   try { svc.RenameGroup("one", "   "); } catch (InvalidDataException) { threw = true; }
   Check(threw && svc.Data.groups[0].title == "核心开发", "empty rename rejected without change");

   var cand = new DeskItem { title = "测试工具", type = "url", target = "https://example.org/tool" };
   Check(svc.ToggleCandidate("one", cand) && svc.Data.groups[0].items.Count == 3, "toggle candidate add");
   Check(!svc.ToggleCandidate("one", cand) && svc.Data.groups[0].items.Count == 2, "toggle candidate remove");
   var candidates = svc.DiscoverApps();
   Check(candidates != null, "discover apps");
   if (candidates.Count > 0) {
    string originalTitle = candidates[0].title;
    candidates[0].title = "外部修改";
    var again = svc.DiscoverApps();
    Check(again[0].title == originalTitle && again[0].id != candidates[0].id, "app discovery returns detached candidates with fresh ids");
   }
   CheckCatalog(Path.Combine(root, "catalog"));

   svc.SetNote("2026-11-21", "发布 MacDesk 2.0");
   Check(svc.GetNote("2026-11-21") == "发布 MacDesk 2.0", "note save");
   svc.SetNote("2026-11-21", "");
   Check(svc.GetNote("2026-11-21") == null, "note clear");
   svc.SetNote("2026-11-22", "里程碑检查");
   svc.ToggleShowLabels();
   Check(svc.Data.showLabels, "toggle labels");

   var beforeMoves = svc.Data;
   int beforeChanges = changes;
   string backups = Path.Combine(root, "Backups");
   int priorBackups = Directory.GetFiles(backups).Length;
   foreach (int gap in new[] { 0, 1 }) {
    svc.MoveGroup("one", gap);
    svc.MoveItem("one", first, "one", gap);
   }
   foreach (int gap in new[] { 1, 2, -1, int.MaxValue }) {
    svc.MoveGroup("two", gap);
    svc.MoveItem("one", second, "one", gap);
   }
   Check(svc.Data == beforeMoves && changes == beforeChanges && Directory.GetFiles(backups).Length == priorBackups,
    "both adjacent gaps, end and clamped moves preserve snapshots, notifications and backups");
   svc.MoveItem("one", first, "one", 2);
   Check(svc.Data.groups[0].items[0].id == second, "same-folder insert gap");
   svc.MoveItem("one", first, "two", -1);
   Check(svc.Data.groups[0].items.Count == 1 && svc.Data.groups[1].items[0].id == first, "cross-folder move");
   svc.MoveGroup("one", 2);
   Check(svc.Data.groups[1].id == "one", "folder reorder");
   Check(changes == beforeChanges + 3, "each real move notifies exactly once");

   var edited = new DeskItem { id = first, title = "新名字", description = "", type = "file", target = file, icon = "", arguments = "" };
   svc.UpdateItem("two", first, svc.FindItem("two", first), edited);
   Check(svc.FindItem("two", first).title == "新名字", "update item");
   threw = false;
   try { svc.UpdateItem("two", first, new DeskItem { id = first, title = "stale" }, edited); } catch (InvalidDataException) { threw = true; }
   Check(threw, "stale update rejected");

   // Pinned layout written by an older version -> order. List is [two, one]; "one" sits left of "two" on the same row.
   new DesktopStore(root).Edit(d => {
    var a = d.groups.Find(g => g.id == "one"); a.desktopX = 300; a.desktopY = 30;
    var b = d.groups.Find(g => g.id == "two"); b.desktopX = 700; b.desktopY = 24;
   });
   svc.Reload();
   Check(svc.MigratePinnedPositionsToOrder() && svc.Data.groups[0].id == "one" && svc.Data.groups[1].id == "two" && svc.Data.groups[0].desktopX == -1, "pinned positions migrate to reading order");
   Check(!svc.MigratePinnedPositionsToOrder(), "migration runs once");
   svc.MoveGroup("two", 0); // restore [two, one] for the checks below

   CheckTodos(svc);

   var fresh = new DesktopStore(root);
   Check(fresh.Data.groups[0].items[0].id == first, "restart persistence");
   Check(fresh.Data.notes["2026-11-22"] == "里程碑检查" && fresh.Data.showLabels, "notes and labels persistence");
   Check(fresh.Data.version == DesktopData.CurrentVersion && fresh.Data.todos.Count == 4, "reminders persistence");
   Check(File.ReadAllText(file) == "UNCHANGED", "never touches source files");
   var old = fresh.Data.groups[0].title;
   try { fresh.Edit(d => { d.groups[0].title = ""; }); throw new Exception("Invalid title accepted"); } catch (InvalidDataException) { }
   Check(fresh.Data.groups[0].title == old, "validation rollback");
   var beforeFailure = fresh.Data;
   try {
    fresh.Edit(d => { d.groups[0].items[0].title = "discard"; d.notes["bad-date"] = "x"; });
    throw new Exception("Invalid date key accepted");
   } catch (InvalidDataException) { }
   Check(fresh.Data == beforeFailure && fresh.Data.groups[0].items[0].title == "新名字" &&
    !fresh.Data.notes.ContainsKey("bad-date"), "failed edit cannot modify published items or notes");
   try {
    fresh.Edit(d => d.notes["2026-02-29"] = "invalid");
    throw new Exception("Impossible note date accepted");
   } catch (InvalidDataException) { }
   fresh.Edit(d => { d.groups[0].items[0].title = "保留"; d.notes["2026-11-22"] = "已更新"; });
   Check(beforeFailure.groups[0].items[0].title == "新名字" && beforeFailure.notes["2026-11-22"] == "里程碑检查",
    "successful edit leaves older snapshots intact");

   string seedRoot = Path.Combine(root, "seed");
   Directory.CreateDirectory(seedRoot);
   var seeded = new DeskService(seedRoot);
   Check(seeded.SeedStarterGroupsIfNew() && seeded.Data.groups.Count == 4 && File.Exists(Path.Combine(seedRoot, "desktop.json")), "seed starter folders");
   Check(!seeded.SeedStarterGroupsIfNew(), "seed only once");
   CheckShortcutTypes(Path.Combine(root, "shortcut-types"));
   CheckVersionMigration(Path.Combine(root, "v1"));
   CheckStoreRoundTrip(Path.Combine(root, "roundtrip"));
   CheckSaveBuffer(Path.Combine(root, "save-buffer"));
   CheckDrafts(Path.Combine(root, "recovery"));
   CheckCalendarMonths();
   CheckAgendaOrder();
   CheckBackupRetention(Path.Combine(root, "prune"));
  }

  static void CheckAgendaOrder() {
   var data = new DesktopData();
   string[] dates = { "2028-02-27", "2028-02-28", "2028-02-29", "2028-03-01", "" };
   for (int i = 0; i < 503; i++)
    data.todos.Add(new DeskTodo { id = "t" + i, due = dates[(i * 7) % dates.Length], done = i % 4 == 0 });
   var rows = new System.Collections.Generic.List<TodoQueries.AgendaRow>();
   foreach (int today in new[] { 2, 0, 3 }) {
    var visible = TodoQueries.Agenda(data, dates[today]);
    TodoQueries.FillAgenda(rows, data.todos, dates[today], t => !t.done);
    int at = 0;
    for (int day = 0; day < dates.Length; day++) {
     if (day > today && dates[day] != "") continue;
     var section = day == today ? TodoQueries.AgendaSection.Today :
      day < today ? TodoQueries.AgendaSection.Overdue : TodoQueries.AgendaSection.Undated;
     foreach (var todo in data.todos) {
      if (todo.done || todo.due != dates[day]) continue;
      Check(visible[at].Todo == todo && visible[at].Section == section &&
       rows[at].Todo == todo && rows[at].Section == section, "agenda preserves insertion order within the same day");
      at++;
     }
    }
    Check(at == visible.Count && at == rows.Count, "agenda excludes future and completed items");
   }
   TodoQueries.FillAgenda(rows, data.todos, dates[2], t => t.id == "t0");
   Check(rows.Count == 1 && rows[0].Todo == data.todos[0], "pending state replaces the stored completion predicate");
   TodoQueries.FillAgenda(rows, null, dates[2], t => true);
   Check(rows.Count == 0, "empty agenda clears previous results");
  }

  static void CheckCalendarMonths() {
   var data = new DesktopData();
   data.notes["2028-02-29"] = "闰日";
   data.notes["2028-03-31"] = "月末";
   data.notes["2028-03-02"] = "";
   data.todos.Add(new DeskTodo { id = "one", due = "2028-03-31", title = "甲" });
   data.todos.Add(new DeskTodo { id = "two", due = "2028-03-31", title = "乙" });
   data.todos.Add(new DeskTodo { id = "three", due = "2028-03-01", title = "丙", done = true });
   data.todos.Add(new DeskTodo { id = "undated", due = "", title = "未定日期" });
   foreach (int size in new[] { 0, 31, 5000 }) {
    for (int i = 0; i < size; i++) data.notes[new DateTime(2001, 1, 1).AddDays(i).ToString("yyyy-MM-dd",
     System.Globalization.CultureInfo.InvariantCulture)] = "历史备注";
    var feb = new TodoQueries.MonthData(data, 2028, 2, null);
    Check(feb.MarkedDays == (1u << 29) && feb.Notes[29] == "闰日", "calendar leap day and month boundary");
    var mar = new TodoQueries.MonthData(data, 2028, 3, null);
    Check(mar.MarkedDays == (1u << 31) && mar.Open[31] == 2 && mar.Notes[31] == "月末", "calendar day 31 and duplicate due dates");
    var pending = new TodoQueries.MonthData(data, 2028, 3, t => t.id != "three");
    Check(pending.Open[1] == 1 && pending.Open[31] == 0 && pending.MarkedDays == ((1u << 31) | 2u),
     "pending completion keeps the note marker");
    var marks = TodoQueries.DayMarkers(data, 2028, 3);
    for (int day = 0; day < marks.Length; day++)
     Check(marks[day] == (day == 31 ? TodoQueries.DayMark.OpenTodos | TodoQueries.DayMark.Note : TodoQueries.DayMark.None),
      "calendar API marker parity");
   }
   var initial = TodoQueries.DayMarkers(data, 2028, 2);
   initial[29] = TodoQueries.DayMark.None;
   Check(TodoQueries.DayMarkers(data, 2028, 2)[29] == TodoQueries.DayMark.Note, "marker results are independent");
   data.notes.Remove("2028-02-29");
   data.todos[0].done = true;
   Check(TodoQueries.DayMarkers(data, 2028, 2)[29] == TodoQueries.DayMark.None &&
    new TodoQueries.MonthData(data, 2028, 3, null).Open[31] == 1, "reused date keys read current note and todo state");
   data.notes["2028-02-30"] = "invalid";
   data.todos.Add(new DeskTodo { due = "2028-02-30" });
   Check(new TodoQueries.MonthData(data, 2028, 2, null).MarkedDays == 0 &&
    new TodoQueries.MonthData(data, 0, 2, null).MarkedDays == 0 &&
    new TodoQueries.MonthData(data, 2028, 13, null).MarkedDays == 0, "invalid dates and months do not mark a day");

   // Alternate months which collide in the date-key table, including leap years,
   // while querying two different snapshots from worker threads.
   var other = new DesktopData();
   DateTime start = new DateTime(2028, 2, 1);
   for (int i = 0; i < 6; i++) {
    DateTime date = start.AddMonths(128 * i);
    data.notes[date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)] = "first";
    other.notes[date.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)] = "second";
   }
   System.Threading.Tasks.Parallel.For(0, 120, i => {
    DateTime date = start.AddMonths(128 * (i % 6));
    var a = new TodoQueries.MonthData(data, date.Year, date.Month, null);
    var b = new TodoQueries.MonthData(other, date.Year, date.Month, null);
    Check(a.Notes[1] == "first" && a.Notes[2] == null && b.Notes[1] == null && b.Notes[2] == "second",
     "concurrent calendar readers keep snapshots and colliding months separate");
   });
  }

  static void CheckDrafts(string root) {
   const string day = "2028-02-29";
   var svc = new DeskService(root);
   var item = svc.AddTodo("初稿", day);
   var change = new ReminderDraft(ReminderEdit.Rename, item.id, day, item.title, "新标题");
   var add = new ReminderDraft(ReminderEdit.Add, null, day, "", "会议 \U0001F680 /Date(0)/");
   var note = new ReminderDraft(ReminderEdit.Note, null, day, "", "/Date(0)/");
   var other = new DeskService(root);
   other.SetNote(day, "别人保存的备注");
   var snapshot = svc.Data;
   foreach (var draft in new[] { change, add, note })
    Check(svc.SaveReminderDraft(draft, false) != null, "conflict must keep draft");
   Check(snapshot == svc.Data && svc.ReadReminderDrafts().Count == 3, "drafts are separate from the published snapshot");
   string dir = Path.Combine(root, "UnsavedReminders");
   string broken = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".json");
   File.WriteAllText(broken, "{");
   var recovered = new DeskService(root);
   var drafts = recovered.ReadReminderDrafts();
   Check(drafts.Count == 3 && drafts.Find(v => v.Id == add.Id).Text == add.Text &&
    drafts.Find(v => v.Id == note.Id).Text == note.Text, "draft Unicode and date-like strings survive restart");
   Check(recovered.SaveReminderDraft(note, true) != null && recovered.GetNote(day) == "别人保存的备注",
    "retry must not overwrite a changed note");
   recovered.RenameTodo(item.id, "他人改名");
   Check(recovered.SaveReminderDraft(change, true) != null && recovered.FindTodo(item.id).title == "他人改名",
    "retry must not overwrite a changed title");
   recovered.DeleteTodo(item.id);
   Check(recovered.SaveReminderDraft(change, true) != null && recovered.FindTodo(item.id) == null,
    "retry cannot recreate a deleted reminder");
   new DeskService(root).SetNote("2028-03-01", "另一处修改");
   Check(recovered.SaveReminderDraft(add, true) == null && recovered.GetNote("2028-03-01") == "另一处修改",
    "manual retry merges an unrelated external change without an extra reload");
   snapshot = recovered.Data;
   int events = 0;
   recovered.Changed += delegate { events++; };
   Check(recovered.SaveReminderDraft(add, true) == null && recovered.Data.todos.Count == 1, "retry is idempotent");
   recovered.DeleteTodo(item.id);
   recovered.SetTodoDone(add.TodoId, false);
   recovered.SetNote(day, "别人保存的备注");
   Check(events == 0 && recovered.Data == snapshot, "unchanged edits and absent deletes don't notify or save");
   recovered.DiscardReminderDraft(note);
   recovered.DiscardReminderDraft(change);
   Check(File.Exists(broken) && recovered.ReadReminderDrafts().Count == 0, "only resolved draft files removed");
   var saved = new DeskService(root);
   Check(saved.Data.todos.Count == 1 && saved.Data.todos[0].title == add.Text && saved.GetNote(day) == "别人保存的备注",
    "recovered data on disk");
   var path = Path.Combine(root, "desktop.json");
   var before = saved.Data;
   File.Move(path, path + ".moved");
   try {
    Check(saved.SaveReminderDraft(note, true) != null && !File.Exists(path) && saved.Data == before,
     "retry must not replace a missing configuration");
    File.WriteAllText(path, "{");
    Check(saved.SaveReminderDraft(add, true) != null && File.ReadAllText(path) == "{" && saved.Data == before,
     "retry must check even an apparent no-op and reject corrupt data");
   } finally {
    if (File.Exists(path)) File.Delete(path);
    File.Move(path + ".moved", path);
   }
  }

  static void CheckCatalog(string root) {
   Directory.CreateDirectory(root);
   var catalog = new AppCatalog(root);
   string cache = Path.Combine(root, "app-catalog-v1.json");
   string target = Path.Combine(root, "shared", "demo.exe");
   var sample = new[] {
    new DeskItem { type = "app", title = "演示", target = target, arguments = "stale", icon = "stale" },
    new DeskItem { type = "app", title = "副本", target = target.ToUpperInvariant() },
    new DeskItem { type = "app", title = "  ", target = Path.Combine(root, "blank.exe") },
    new DeskItem { type = "app", title = "文档", target = Path.Combine(root, "report.txt") },
    new DeskItem { type = "app", title = "Demo Tool", target = Path.Combine(root, "other.lnk") },
    new DeskItem { type = "app", title = "相对路径", target = "relative.exe" }, null
   };
   File.WriteAllText(cache, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(sample));
   var restored = catalog.ReadCache();
   Check(restored.Count == 2 && restored[0].id == target && restored[0].arguments == "" && restored[0].icon == "",
    "catalog restores only distinct application paths and discards stale fields");
   catalog.LoadForBenchmark(restored);
   foreach (var query in new[] { "", "dem", "demo", "demo T", "demo Tools", "demo", "演", "演示", "shared", "", ".LNK" }) {
    var expected = restored.FindAll(item => item.title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
     item.target.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
    var indices = catalog.Search(query);
    Check(indices.Count == expected.Count, "query count matches a full scan: " + query);
    for (int i = 0; i < indices.Count; i++) Check(restored[indices[i]] == expected[i], "query preserves catalog order");
   }
   restored.RemoveAt(1);
   catalog.LoadForBenchmark(restored);
   Check(catalog.Search(".LNK").Count == 0, "refresh invalidates results even for the same query");
   File.WriteAllText(cache, "{");
   Check(catalog.ReadCache() == null, "corrupt catalog is ignored");
  }

  static void CheckSaveBuffer(string root) {
   const string day = "2028-02-29";
   var store = new DesktopStore(root);
   string file = Path.Combine(root, "desktop.json");
   string backups = Path.Combine(root, "Backups");
   string large = new string('中', 210000) + "\\/" + "/Date(0)/";
   store.Edit(d => {
    d.todos.Add(new DeskTodo { id = "Id-0_1", title = "原名", due = day });
    d.notes[day] = large;
   });
   var before = store.Data;
   byte[] old = File.ReadAllBytes(file);
   // Block the backup directory after the temp file is flushed.
   File.WriteAllText(backups, "unrelated");
   try { store.Edit(d => d.notes.Clear()); throw new Exception("Saved without a backup"); }
   catch (IOException) { }
   Check(store.Data == before && File.ReadAllText(backups) == "unrelated" &&
    Convert.ToBase64String(File.ReadAllBytes(file)) == Convert.ToBase64String(old) &&
    Directory.GetFiles(root, "*.tmp").Length == 0, "backup failure keeps disk and snapshot and removes temp");
   File.Delete(backups);
   store.Edit(d => d.notes[day] = "短");
   byte[] small = File.ReadAllBytes(file);
   string backup = Directory.GetFiles(backups)[0];
   Check(small.Length < 500 && new DesktopStore(root).Data.notes[day] == "短" && before.notes[day] == large &&
    Convert.ToBase64String(File.ReadAllBytes(backup)) == Convert.ToBase64String(old),
    "shrinking a document after failure keeps the exact long backup without stale bytes");

   File.WriteAllText(file, File.ReadAllText(file).Replace("短", "长"), new System.Text.UTF8Encoding(false));
   Check(new FileInfo(file).Length == small.Length, "same-length edit fixture");
   var current = store.Data;
   try { store.Edit(d => d.notes[day] = "覆盖"); throw new Exception("Missed a same-length edit"); }
   catch (IOException) { }
   Check(store.Data == current && Directory.GetFiles(backups).Length == 1 && new DesktopStore(root).Data.notes[day] == "长",
    "same-length external change requires full hash comparison");
   store.Reload();
   foreach (var badId in new[] { "", null, "Id-0_1", "a:b", "a\n", "名字", "A\0Z" }) {
    try { store.Edit(d => d.todos.Add(new DeskTodo { id = badId, title = "错误" })); throw new Exception("Bad id accepted"); }
    catch (InvalidDataException) { }
   }
   store.Edit(d => d.todos.Add(new DeskTodo { id = "id-0_1", title = "区分大小写", due = "0001-01-01" }));
   Check(new DesktopStore(root).Data.todos.Count == 2 && store.Data.notes[day] == "长", "successful retry after validation errors");
   Check(DesktopStore.IsDateKey("9999-12-31") && DesktopStore.IsDateKey("2000-02-29") &&
    DesktopStore.IsDateKey("0001-01-01") && !DesktopStore.IsDateKey("1900-02-29") &&
    !DesktopStore.IsDateKey("0000-01-01") && !DesktopStore.IsDateKey("2028-00-01") &&
    !DesktopStore.IsDateKey("2028/02/29") && !DesktopStore.IsDateKey("2028-02-2９"), "strict Gregorian date keys");
  }

  static void CheckStoreRoundTrip(string root) {
   var first = new DeskService(root);
   string title = "中文 \"引号\" / \\ \\/ \\\\/ & < > \U0001F680";
   var added = first.AddTodo(title, "2028-02-29");
   string path = Path.Combine(root, "desktop.json");
   var previous = File.ReadAllBytes(path);
   var stale = new DeskService(root);
   first.SetNote("2028-02-29", "/Date(0)/");
   var copy = new DeskService(root);
   Check(copy.FindTodo(added.id).title == title && copy.GetNote("2028-02-29") == "/Date(0)/", "arbitrary text survives save and reload");
   bool conflict = false;
   try { stale.DeleteTodo(added.id); } catch (IOException) { conflict = true; }
   Check(conflict && stale.FindTodo(added.id) != null && new DeskService(root).GetNote("2028-02-29") == "/Date(0)/",
    "stale writer leaves both snapshots unchanged");
   var backups = Directory.GetFiles(Path.Combine(root, "Backups"));
   Check(backups.Length == 1 && Convert.ToBase64String(File.ReadAllBytes(backups[0])) == Convert.ToBase64String(previous),
    "backup contains exactly the previous committed bytes");
   Check(Directory.GetFiles(root, "*.tmp").Length == 0, "failed edit cleans up its temp file");
   var input = new DeskGroup { id = "input", title = "原名" };
   input.items.Add(new DeskItem { id = "url", type = "url", title = "文档", target = "https://example.org/" });
   copy.AddGroup(input);
   input.title = "外部修改";
   input.items[0].title = "外部修改";
   input.items.Clear();
   Check(copy.GetGroup("input").title == "原名" && copy.FindItem("input", "url").title == "文档", "added group is detached from caller");
   var created = copy.CreateGroupWithUniqueTitle("新增");
   created.title = "外部修改";
   Check(copy.GetGroup(created.id).title == "新增", "returned group is detached from the published snapshot");
  }

  static void CheckTodos(DeskService svc) {
   DeskChange last = DeskChange.None;
   int saves = 0;
   svc.Changed += delegate(object s, EventArgs e) { last = DeskChangedEventArgs.KindsOf(e); saves++; };
   svc.RenameGroup("one", "核心开发组");
   Check(last == DeskChange.Groups, "folder edits report Groups");
   svc.SetNote("2026-11-24", "评审");
   Check(last == DeskChange.Notes, "note edits report Notes");
   int before = saves;
   svc.SetNote("2026-11-24", " 评审 ");
   Check(saves == before, "unchanged note is not saved again");
   svc.SetNote("2026-11-24", "");
   svc.ToggleShowLabels(); svc.ToggleShowLabels();
   Check(last == DeskChange.Prefs, "preference edits report Prefs");

   var t1 = svc.AddTodo("  写周报 ", "2026-11-20");
   Check(t1.title == "写周报" && last == DeskChange.Todos && t1.created.Length > 0, "add reminder trims, stamps and reports Todos");
   var t2 = svc.AddTodo("发布检查", "2026-11-23");
   var t3 = svc.AddTodo("买咖啡豆", "");
   var t4 = svc.AddTodo("更早的逾期", "2026-11-18");
   var agenda = TodoQueries.Agenda(svc.Data, "2026-11-23");
   Check(agenda.Count == 4 && agenda[0].Todo.id == t4.id && agenda[1].Todo.id == t1.id && agenda[0].Section == TodoQueries.AgendaSection.Overdue &&
    agenda[2].Todo.id == t2.id && agenda[2].Section == TodoQueries.AgendaSection.Today &&
    agenda[3].Todo.id == t3.id && agenda[3].Section == TodoQueries.AgendaSection.Undated, "agenda: overdue oldest first, then today, then undated");

   svc.SetTodoDone(t2.id, true);
   Check(svc.FindTodo(t2.id).done && svc.FindTodo(t2.id).completed.Length > 0, "completing a reminder stamps it");
   before = saves;
   svc.SetTodoDone(t2.id, true);
   Check(saves == before, "completing twice does not save again");
   Check(TodoQueries.Agenda(svc.Data, "2026-11-23").Count == 3, "completed reminders leave the agenda");
   var t5 = svc.AddTodo("同日第二项", "2026-11-23");
   var day = TodoQueries.ForDay(svc.Data, "2026-11-23");
   Check(day.Count == 2 && day[0].id == t5.id && day[1].id == t2.id, "day list puts completed reminders last");
   svc.SetTodoDone(t2.id, false);
   Check(!svc.FindTodo(t2.id).done && svc.FindTodo(t2.id).completed == "", "reopening clears the stamp");

   int openCount;
   var preview = TodoQueries.AgendaPreview(svc.Data, "2026-11-23", t => !t.done, 4, out openCount);
   Check(openCount == 5 && preview.Count == 4 && preview[0].Todo.id == t4.id && preview[1].Todo.id == t1.id &&
    preview[2].Todo.id == t2.id && preview[3].Todo.id == t5.id, "widget preview keeps agenda priority and stable order under a row limit");

   before = saves;
   svc.SetTodosDone(new System.Collections.Generic.Dictionary<string, bool> { { t1.id, true }, { t5.id, true }, { "gone", true } });
   Check(saves == before + 1 && svc.FindTodo(t1.id).done && svc.FindTodo(t5.id).done, "batched ticks save once and skip deleted reminders");
   svc.SetTodosDone(new System.Collections.Generic.Dictionary<string, bool> { { t1.id, false }, { t5.id, false } });
   before = saves;
   var previous = svc.Data;
   svc.SetTodosDone(new System.Collections.Generic.Dictionary<string, bool> { { "gone", true } });
   svc.SetTodosDone(new System.Collections.Generic.Dictionary<string, bool> { { t5.id, false } });
   bool reportedMissing = false;
   try { svc.SetTodoDone("gone", true); } catch (InvalidDataException) { reportedMissing = true; }
   Check(reportedMissing && saves == before && svc.Data == previous, "single batch ignores absent and unchanged reminders, direct edit reports absence");
   svc.SetTodosDone(new System.Collections.Generic.Dictionary<string, bool> { { t5.id, true } });
   Check(saves == before + 1 && svc.FindTodo(t5.id).done && svc.FindTodo(t5.id).completed.Length > 0 &&
    !previous.todos[4].done, "single batch stamps a copy at the original index");
   svc.SetTodosDone(new System.Collections.Generic.Dictionary<string, bool> { { t5.id, false }, { t1.id, false } });
   Check(saves == before + 2 && svc.FindTodo(t5.id).completed == "", "batch skips unchanged prefix and clears final stamp");

   svc.RenameTodo(t3.id, "买豆子");
   svc.SetTodoDue(t3.id, "2026-11-25");
   Check(svc.FindTodo(t3.id).title == "买豆子" && svc.FindTodo(t3.id).due == "2026-11-25", "rename and reschedule");
   before = saves;
   svc.RenameTodo(t3.id, " 买豆子 ");
   svc.SetTodoDue(t3.id, "2026-11-25");
   svc.RenameGroup("one", " 核心开发组 ");
   Check(saves == before, "unchanged names and dates skip saves and notifications");
   var marks = TodoQueries.DayMarkers(svc.Data, 2026, 11);
   Check(new TodoQueries.MonthData(svc.Data, 2026, 11, null).Open[23] == 2 &&
    new TodoQueries.MonthData(svc.Data, 2026, 11, t => t.done || t.id == t2.id).Open[23] == 1,
    "calendar day counts include pending ticks without changing the snapshot");
   Check((marks[25] & TodoQueries.DayMark.OpenTodos) != 0 && (marks[22] & TodoQueries.DayMark.Note) != 0 &&
    marks[24] == TodoQueries.DayMark.None && (marks[20] & TodoQueries.DayMark.OpenTodos) != 0, "calendar day markers");
   svc.SetTodoDue(t3.id, "");
   Check(svc.FindTodo(t3.id).due == "", "remove a reminder's date");

   var snapshot = svc.Data;
   foreach (var bad in new[] { new[] { "   ", "" }, new[] { "x", "2026-02-30" }, new[] { "x", "11/23" }, new[] { new string('长', DesktopStore.MaxTodoTitle + 1), "" } }) {
    bool rejected = false;
    try { svc.AddTodo(bad[0], bad[1]); } catch (InvalidDataException) { rejected = true; }
    Check(rejected && svc.Data == snapshot, "invalid reminder rejected without change");
   }
   bool missing = false;
   try { svc.RenameTodo("missing", "x"); } catch (InvalidDataException) { missing = true; }
   Check(missing, "editing a deleted reminder fails");
   svc.DeleteTodo(t4.id);
   Check(svc.FindTodo(t4.id) == null && svc.Data.todos.Count == 4, "delete reminder");
  }

  static void CheckVersionMigration(string root) {
   Directory.CreateDirectory(root);
   string path = Path.Combine(root, "desktop.json");
   File.WriteAllText(path, "{\"version\":1,\"groups\":[{\"id\":\"g1\",\"title\":\"旧文件夹\",\"subtitle\":\"\",\"items\":[],\"desktopX\":-1,\"desktopY\":-1}],\"notes\":{\"2026-01-02\":\"旧备忘\"},\"showLabels\":false,\"homeX\":-1,\"homeY\":-1}", new System.Text.UTF8Encoding(false));
   var upgraded = new DeskService(root);
   Check(upgraded.Data.version == 2 && upgraded.Data.todos.Count == 0 && upgraded.GetNote("2026-01-02") == "旧备忘" && upgraded.Data.groups[0].title == "旧文件夹", "version 1 file loads as version 2");
   upgraded.AddTodo("新待办", "");
   Check(File.ReadAllText(path).Contains("\"version\":2") && new DesktopStore(root).Data.todos.Count == 1, "first save writes version 2");
   File.WriteAllText(path, "{\"version\":3,\"groups\":[]}");
   bool refused = false;
   try { new DesktopStore(root); } catch (InvalidDataException) { refused = true; }
   Check(refused, "a newer data version is refused, not rewritten");
  }

  static void CheckBackupRetention(string dir) {
   Directory.CreateDirectory(dir);
   var now = new DateTime(2026, 11, 23, 12, 0, 0);
   const string suffix = "-0000000-0123456789abcdef0123456789abcdef.json";
   Func<int, int, string> past = (d, k) => Path.Combine(dir, "data-" + now.AddDays(-d).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "-12000" + k + suffix);
   for (int i = 0; i < 60; i++) File.WriteAllText(Path.Combine(dir, "data-20261123-" + (100000 + i) + suffix), "");
   for (int d = 1; d <= 40; d++)
    for (int k = 0; k < 3; k++) File.WriteAllText(past(d, k), "");
   string[] unrelated = { "readme.txt", "data-20250101-manual.json", "data-20250101-120000-0000000-x.json",
    "data-20250101-246000" + suffix, "data-20250229-120000" + suffix, "data-20250101-120000" + suffix.Replace('f', 'x') };
   foreach (string name in unrelated) File.WriteAllText(Path.Combine(dir, name), "keep");
   DesktopStore.PruneBackups(dir, now);
   foreach (string name in unrelated) Check(File.Exists(Path.Combine(dir, name)), "preserve unrelated file " + name);
   Check(Directory.GetFiles(dir).Length == unrelated.Length + DesktopStore.KeepRecentBackups + DesktopStore.KeepDailyBackupDays - 1, "backup retention count");
   Check(File.Exists(Path.Combine(dir, "data-20261123-100059" + suffix)) && !File.Exists(Path.Combine(dir, "data-20261123-100000" + suffix)) &&
    File.Exists(past(1, 2)) && !File.Exists(past(1, 1)) && File.Exists(past(29, 2)) && !File.Exists(past(30, 2)) && File.Exists(Path.Combine(dir, "readme.txt")),
    "backup retention keeps the newest, then one per recent day");
  }

  static void CheckShortcutTypes(string root) {
   Directory.CreateDirectory(root);
   string directory = Directory.CreateDirectory(Path.Combine(root, "target folder")).FullName;
   string document = Path.Combine(root, "document.txt");
   File.WriteAllText(document, "test");
   string[] targets = { directory, document, Path.Combine(Environment.SystemDirectory, "cmd.exe") };
   string[] types = { "file", "file", "app" };
   var group = new DeskGroup { id = "legacy", title = "Legacy shortcuts" };
   object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
   try {
    for (int i = 0; i < targets.Length; i++) {
     string path = Path.Combine(root, i + ".lnk");
     object shortcut = ((dynamic)shell).CreateShortcut(path);
     try {
      ((dynamic)shortcut).TargetPath = targets[i];
      ((dynamic)shortcut).Save();
     } finally {
      Marshal.ReleaseComObject(shortcut);
     }
     DeskItem item = EntryServices.FromPath(path);
     Check(item.type == types[i] && item.target == path, "shortcut classification preserves its launch target");
     item.type = "app"; // Older imports marked every .lnk as an app.
     group.items.Add(item);
    }
   } finally {
    Marshal.ReleaseComObject(shell);
   }
   var store = new DesktopStore(root);
   store.Edit(data => data.groups.Add(group));
   store.Reload();
   for (int i = 0; i < targets.Length; i++)
    Check(store.Data.groups[0].items[i].type == types[i], "legacy shortcut classification on load");
  }
 }
}
