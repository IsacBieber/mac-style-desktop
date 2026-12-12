using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

using MacDesk.Core;

namespace MacDeskNative {
 // The day card (replaces the old one-line memo dialog). Tapping a calendar day shows that day's
 // reminders and its note; the reminders widget opens it in Agenda mode (overdue / today /
 // undated). iOS Reminders behaviour: tap the ring to complete, tap a title to rename, Enter in
 // "新提醒事项" adds and keeps adding, typing anywhere starts a new reminder, right-click to
 // reschedule or delete. Never activated: keys are routed in (see GlassPopup).
 internal sealed partial class DaySheet : GlassPopup {
  public enum SheetMode { Day, Agenda }
  enum RowKind { Section, Todo, Add, Note }
  enum EditTarget { None, NewTodo, RenameTodo, Note }

  public const int CardWidth = 352;
  const int PadX = 16, RowH = 40, SectionH = 30, NoteH = 46, BottomPad = 8, CheckD = 20;
  int HeaderH { get { return drafts.Count == 0 ? 64 : 120; } }
  const int TextX = PadX + 34;
  const double LingerSeconds = 0.9;

  // Resting rows store the final value inline. Only moving properties need
  // springs and their velocities, including when a tick is reversed mid-flight.
  struct RowMotion {
   double value;
   Spring active;
   public float F { get { return active == null ? (float)value : active.F; } }
   public bool Settled { get { return active == null; } }

   public void Snap(double target) { value = target; active = null; }
   public void MoveTo(double target, double response, double damping) {
    if (active == null) {
     if (value == target) return;
     active = new Spring(value, response, damping);
    }
    active.Target = target;
   }
   public bool Step(double dt) {
    if (active == null) return false;
    bool changed = active.StepChanged(dt);
    if (active.Settled) Snap(active.Target);
    return changed;
   }
  }

  struct RowKey : IEquatable<RowKey> {
   internal RowKind Kind;
   internal string Id;
   public bool Equals(RowKey other) { return Kind == other.Kind && Id == other.Id; }
   public override bool Equals(object obj) { return obj is RowKey && Equals((RowKey)obj); }
   public override int GetHashCode() { return (int)Kind * 397 ^ (Id == null ? 0 : Id.GetHashCode()); }
  }

  sealed class Row {
   public RowKind Kind;
   public DeskTodo Todo;
   public string Text, Trailing;
   public Color TextColor;
   public bool Overdue;
   public float Target, Height;
   public Spring Shift;
   public float Y { get { return Shift == null ? Target : (float)(Target + Shift.Value); } }
   public RowMotion Check, Fade;
   public bool Placed, Used, Saving;
   public bool EffectsSettled { get { return Check.Settled && Fade.Settled; } }
  }

  // A tick usually shifts many adjacent rows by one slot. They share a single
  // displacement from their targets, so positions stay sorted within each run.
  struct RowRun {
   public int Start;
   public Spring Shift;
  }

  SheetMode mode = SheetMode.Day;
  string dateKey = "", todayKey = "";
  Rectangle beside;
  RectangleF anchor;
  int cardX, cardTop, maxCardHeight;
  readonly List<Row> rows = new List<Row>();
  readonly List<RowRun> runs = new List<RowRun>();
  readonly List<Row> effectRows = new List<Row>();
  readonly Dictionary<RowKey, Row> states = new Dictionary<RowKey, Row>();
  readonly List<RowKey> removedRows = new List<RowKey>();
  readonly List<DeskTodo> completedRows = new List<DeskTodo>();
  readonly List<TodoQueries.AgendaRow> agendaRows = new List<TodoQueries.AgendaRow>();
  readonly List<TodoQueries.AgendaRow> agendaAdds = new List<TodoQueries.AgendaRow>();
  List<DeskTodo> agendaSource;
  string agendaDay;
  // Agenda / reorder: reminders ticked in this card stay where they were for a moment
  // (value > 0: seconds left in place; <= 0: fading out of the agenda).
  readonly Dictionary<string, double> lingering = new Dictionary<string, double>();
  readonly List<string> lingeringIds = new List<string>();
  readonly TextField field = new TextField { MaxLength = DeskService.MaxTodoTitle };
  EditTarget edit = EditTarget.None;
  string editTodoId;
  Point? lastImePosition;
  readonly Spring scroll = new Spring(0, 0.11, 1.0);
  float contentHeight;
  int openCount;
  string headerDate, headerDetail, headerYear;
  readonly TextSprites sprites = new TextSprites();
  readonly Reminders.CheckPainter checks = new Reminders.CheckPainter();
  readonly Pen separator = new Pen(Theme.Separator, 1f);
  readonly Font fieldFont = Ui.MakeFont(Ui.Cjk, Theme.Body, FontStyle.Regular);
  readonly Font noteFont = Ui.MakeFont(Ui.Cjk, Theme.Callout, FontStyle.Regular);
  int hoverRow = -1;
  Row pressedRow;
  MouseButtons pressedButton;
  bool pressedCheck;
  bool addButtonHovered, addButtonPressed;
  ContextMenuStrip menu;

  public DaySheet(AppController app) : base(app) {
   Text = "MacDesk 日程";
   AccessibleName = "日程卡片：当天的提醒事项和备注";
   field.Changed += delegate { RedrawCard(); };
   LoadDrafts();
  }

  public SheetMode Mode { get { return mode; } }
  public string DateKey { get { return dateKey; } }
  internal bool Editing { get { return edit != EditTarget.None; } }
  internal string EditText { get { return field.Text; } }
  // Keep the text sharp while opening. The layered window animates opacity on the cached pixels.
  protected override float StartScale { get { return 1f; } }

  // ---- Opening ----------------------------------------------------------------------------

  /// Shows `day` beside `besideScreen` (the calendar card), growing out of `anchorScreen`.
  public void ShowDay(string day, Rectangle besideScreen, RectangleF anchorScreen) { Show(SheetMode.Day, day, besideScreen, anchorScreen, false); }

  /// Shows today's agenda beside `besideScreen` (the reminders widget); optionally starts adding.
  public void ShowAgenda(Rectangle besideScreen, RectangleF anchorScreen, bool startAdding) { Show(SheetMode.Agenda, Reminders.TodayKey(), besideScreen, anchorScreen, startAdding); }

  void Show(SheetMode nextMode, string day, Rectangle besideScreen, RectangleF anchorScreen, bool startAdding) {
   bool switching = IsOpen && (nextMode != mode || day != dateKey);
   if (switching) CommitEdit(true, false);
   if (!IsOpen || switching) { lingering.Clear(); scroll.Snap(0); ClearHover(); }
   mode = nextMode;
   dateKey = day;
   todayKey = Reminders.TodayKey();
   beside = besideScreen;
   anchor = anchorScreen;
   Rectangle work = Screen.FromRectangle(besideScreen).WorkingArea;
   int x = besideScreen.Right + 14;
   if (x + CardWidth > work.Right - 12) x = besideScreen.Left - 14 - CardWidth;
   x = Math.Max(work.Left + 12, Math.Min(work.Right - 12 - CardWidth, x));
   if (Visible && x != cardX) DismissNow(); // the glass was captured for the other side
   cardX = x;
   cardTop = Math.Max(work.Top + 12, besideScreen.Top);
   maxCardHeight = Math.Min(work.Bottom - 12 - cardTop, (int)(work.Height * 0.78));
   if (maxCardHeight < 280) { cardTop = Math.Max(work.Top + 12, work.Bottom - 12 - 280); maxCardHeight = work.Bottom - 12 - cardTop; }
   if (!Visible) {
    foreach (var s in states.Values) s.Placed = false;
    CaptureGlass(new Rectangle(cardX, work.Top, CardWidth, work.Height));
   }
   Rebuild(!switching && Visible);
   if (startAdding) BeginNew();
   if (!Visible) scroll.Snap(scroll.Target);
   Relayout(true);
  }

  /// The data changed (save from here, the widget, or elsewhere).
  internal void RefreshData() {
   if (!IsOpen) return;
   todayKey = Reminders.TodayKey();
   if (mode == SheetMode.Agenda) dateKey = todayKey;
   Rebuild(true);
   Relayout();
  }

  int LayoutHeight { get { return (int)Math.Ceiling(Math.Min(maxCardHeight, HeaderH + contentHeight + BottomPad)); } }

  void Relayout(bool opening = false) {
   var card = new Rectangle(cardX, cardTop, CardWidth, LayoutHeight);
   ClampScroll();
   if (opening || (IsOpen && CardScreenRect != card)) PresentCard(card, anchor, opening);
   else if (!Visible && CardSize != card.Size) SizeCardForTest(card.Size);
   else RedrawCard();
  }

  float ViewHeight { get { return Math.Max(1, LayoutHeight - HeaderH - BottomPad); } }
  void ClampScroll() {
   float max = Math.Max(0, contentHeight - ViewHeight);
   if (scroll.Target > max) scroll.Target = max;
   if (scroll.Target < 0) scroll.Target = 0;
  }

  // ---- Rows -------------------------------------------------------------------------------

  bool ShownDone(DeskTodo t) { return app.IsTodoDone(t); }

  Row AddRow(RowKind kind, string id, DeskTodo todo, string text, Color color, float height, bool animate) {
   var key = new RowKey { Kind = kind, Id = id };
   Row row;
   if (!states.TryGetValue(key, out row)) {
    row = new Row { Kind = kind };
    states.Add(key, row);
   }
   row.Used = true;
   row.Todo = todo;
   row.Text = text;
   row.TextColor = color;
   row.Trailing = null;
   PlaceRow(row, animate);
   row.Height = height;
   rows.Add(row);
   contentHeight += height;
   return row;
  }

  void ClearAgenda() {
   agendaRows.Clear();
   agendaAdds.Clear();
   agendaSource = null;
   agendaDay = null;
  }

  // A save publishes a fresh list. Between saves the order of its dated entries
  // is stable, but pending ticks, lingering rows and unsaved additions can change.
  void OrderAgenda(List<DeskTodo> saved) {
   if (agendaSource != saved || agendaDay != todayKey) {
    TodoQueries.FillAgenda(agendaRows, saved, todayKey);
    agendaSource = saved;
    agendaDay = todayKey;
   }
   TodoQueries.FillAgenda(agendaAdds, previewRows, todayKey, indexOffset: saved.Count);
  }

  // animate: rows that already exist glide to their new places; new ones fade in.
  void Rebuild(bool animate) {
   rows.Clear();
   runs.Clear();
   effectRows.Clear();
   openCount = 0;
   var saved = app.Data.todos;
   CollectPreviews(saved);
   contentHeight = 0;
   if (mode == SheetMode.Day) {
    ClearAgenda();
    // Open first, then done; a reminder ticked a moment ago keeps its old place until it settles.
    completedRows.Clear();
    foreach (var t in saved) {
     if (t.due != dateKey) continue;
     double left;
     bool holding = lingering.TryGetValue(t.id, out left) && left > 0;
     bool shownDone = ShownDone(t) && !holding;
     if (shownDone) completedRows.Add(t);
     else AddTodoRow(t, animate);
    }
    foreach (var t in previewRows)
     if (t.due == dateKey) AddTodoRow(t, animate, saving: true);
    foreach (var t in completedRows) AddTodoRow(t, animate);
    completedRows.Clear();
    AddRow(RowKind.Add, "add", null, "新提醒事项", Theme.BlueOnGlass, RowH, animate);
    AddRow(RowKind.Note, "note", null, null, Theme.Orange, NoteH, animate);
   } else {
    TodoQueries.AgendaSection? previous = null;
    OrderAgenda(saved);
    int i = 0, j = 0;
    while (i < agendaRows.Count || j < agendaAdds.Count) {
     bool takeSaved = j == agendaAdds.Count || (i < agendaRows.Count && agendaRows[i].CompareTo(agendaAdds[j]) < 0);
     var entry = takeSaved ? agendaRows[i++] : agendaAdds[j++];
     if (ShownDone(entry.Todo) && !lingering.ContainsKey(entry.Todo.id)) continue;
     var section = entry.Section;
     if (section != previous) {
      string title = section == TodoQueries.AgendaSection.Overdue ? "已逾期" : section == TodoQueries.AgendaSection.Today ? "今天" : "未定日期";
      Color color = section == TodoQueries.AgendaSection.Overdue ? Theme.Red : section == TodoQueries.AgendaSection.Today ? Theme.Label : Theme.SecondaryLabel;
      AddRow(RowKind.Section, title, null, title, color, SectionH, animate);
      previous = section;
     }
     AddTodoRow(entry.Todo, animate, section == TodoQueries.AgendaSection.Overdue, !takeSaved);
    }
    agendaAdds.Clear();
    AddRow(RowKind.Add, "add", null, "新提醒事项", Theme.BlueOnGlass, RowH, animate);
   }
   previewRows.Clear();
   DateTime day = Reminders.Parse(mode == SheetMode.Day ? dateKey : todayKey);
   headerDate = Reminders.MonthDay(day);
   headerDetail = mode == SheetMode.Day ? Reminders.Weekday(day) : openCount > 0 ? openCount + " 项" : "全部完成";
   headerYear = mode == SheetMode.Day && day.Year != Reminders.Parse(todayKey).Year ? day.Year + "年" : null;
   foreach (var row in rows) {
    bool done = row.Todo != null && ShownDone(row.Todo);
    if (!row.Placed) {
     row.Fade.Snap(animate && row.Kind == RowKind.Todo ? 0 : 1);
     row.Check.Snap(done ? 1 : 0);
     row.Placed = true;
    }
    if (row.Todo != null) {
     row.Check.MoveTo(done ? 1 : 0, 0.28, 0.62);
     double left;
     bool fading = mode == SheetMode.Agenda && done && lingering.TryGetValue(row.Todo.id, out left) && left <= 0;
     row.Fade.MoveTo(fading ? 0 : 1, 0.2, 1.0);
    }
    if (!row.EffectsSettled) effectRows.Add(row);
    if ((edit == EditTarget.NewTodo && row.Kind == RowKind.Add) ||
        (edit == EditTarget.Note && row.Kind == RowKind.Note) ||
        (edit == EditTarget.RenameTodo && row.Todo != null && row.Todo.id == editTodoId)) ScrollIntoView(row);
   }
   foreach (var pair in states) {
    if (!pair.Value.Used) removedRows.Add(pair.Key);
    pair.Value.Used = false;
   }
   foreach (var key in removedRows) states.Remove(key);
   removedRows.Clear();
   if (edit == EditTarget.RenameTodo && !rows.Exists(r => r.Todo != null && r.Todo.id == editTodoId))
    CommitEdit(true, false); // retain changed text even if the row disappeared during a reload
  }

  void AddTodoRow(DeskTodo t, bool animate, bool overdue = false, bool saving = false) {
   bool done = ShownDone(t);
   if (!done) openCount++;
   Row row = AddRow(RowKind.Todo, t.id, t, null, done ? Theme.SecondaryLabel : Theme.Label, RowH, animate);
   row.Overdue = overdue;
   row.Saving = saving;
   if (row.Saving) row.Trailing = "保存中";
  }

  void PlaceRow(Row row, bool animate) {
   double offset = 0, velocity = 0;
   if (animate && row.Placed) {
    offset = row.Target - contentHeight;
    if (row.Shift != null) {
     offset += row.Shift.Value;
     velocity = row.Shift.Velocity;
    }
   }
   // A refresh can split a moving run. Preserve its position and speed without
   // sharing the old spring across runs (each run will be stepped exactly once).
   Spring shift = runs.Count == 0 ? null : runs[runs.Count - 1].Shift;
   bool still = offset == 0 && velocity == 0;
   if (runs.Count == 0 || (shift == null ? !still : shift.Value != offset || shift.Velocity != velocity)) {
    shift = still ? null : new Spring(offset, 0.3, 0.9) { Target = 0, Velocity = velocity };
    runs.Add(new RowRun { Start = rows.Count, Shift = shift });
   }
   row.Shift = shift;
   row.Target = contentHeight;
  }

  float RowTop(Row row) { return HeaderH + row.Y - scroll.F; }

  int FirstRowAt(float y, int lo, int hi) {
   while (lo < hi) {
    int mid = lo + (hi - lo) / 2;
    if (RowTop(rows[mid]) + rows[mid].Height <= y) lo = mid + 1;
    else hi = mid;
   }
   return lo;
  }

  int RowAt(Point p) {
   if (p.Y < HeaderH || p.Y > CardSize.Height - BottomPad + 2 || p.X < 0 || p.X > CardSize.Width) return -1;
   // Later runs paint over earlier ones while rows cross.
   int end = rows.Count;
   for (int r = runs.Count - 1; r >= 0; r--) {
    int start = runs[r].Start;
    int i = FirstRowAt(p.Y, start, end);
    if (i < end && RowTop(rows[i]) <= p.Y && rows[i].Fade.F > 0.01f) return i;
    end = start;
   }
   return -1;
  }

  // ---- Editing ----------------------------------------------------------------------------

  string NewTodoDue { get { return mode == SheetMode.Day ? dateKey : todayKey; } }

  void BeginNew() {
   CommitEdit(true, false);
   edit = EditTarget.NewTodo;
   editTodoId = null;
   field.MaxLength = DeskService.MaxTodoTitle;
   field.Reset("", false);
   Row add = rows.Find(r => r.Kind == RowKind.Add);
   if (add != null) ScrollIntoView(add);
   RedrawCard();
  }

  void BeginRename(DeskTodo t) {
   CommitEdit(true, false);
   // A worker can publish a newer snapshot before the row refresh reaches this window.
   t = app.Service.FindTodo(t.id);
   if (t == null) return;
   edit = EditTarget.RenameTodo;
   editTodoId = t.id;
   field.MaxLength = DeskService.MaxTodoTitle;
   originalText = DisplayTitle(t);
   field.Reset(originalText, false);
   RedrawCard();
  }

  void BeginNote() {
   CommitEdit(true, false);
   edit = EditTarget.Note;
   editTodoId = null;
   originalText = DisplayNote();
   field.MaxLength = Math.Max(200, originalText.Length);
   field.Reset(originalText, false);
   Row note = rows.Find(r => r.Kind == RowKind.Note);
   if (note != null) ScrollIntoView(note);
   RedrawCard();
  }

  // save: keep the text; keepAdding: after adding, open another empty "new reminder" line.
  void CommitEdit(bool save, bool keepAdding) {
   if (edit == EditTarget.None) return;
   EditTarget target = edit;
   string id = editTodoId, text = field.Text.Trim();
   edit = EditTarget.None;
   editTodoId = null;
   lastImePosition = null;
   if (save) {
    if (target == EditTarget.NewTodo && text.Length > 0)
     Submit(new ReminderDraft(ReminderEdit.Add, null, NewTodoDue, "", text));
    else if (target == EditTarget.RenameTodo && text.Length > 0 && id != null && text != originalText)
     Submit(new ReminderDraft(ReminderEdit.Rename, id, dateKey, originalText, text));
    else if (target == EditTarget.Note && text != originalText)
     Submit(new ReminderDraft(ReminderEdit.Note, null, dateKey, originalText, text));
   }
   if (save && target == EditTarget.NewTodo && text.Length > 0) {
    if (keepAdding) {
     edit = EditTarget.NewTodo;
     field.Reset("", false);
     Rebuild(true);
     Relayout();
    } else QueuePreview();
   }
   RedrawCard();
  }

  void ScrollIntoView(Row row) {
   float top = row.Target, bottom = row.Target + row.Height;
   if (top < scroll.Target) scroll.Target = top;
   else if (bottom > scroll.Target + ViewHeight) scroll.Target = bottom - ViewHeight;
   ClampScroll();
  }

  void Toggle(DeskTodo t) {
   bool next = !ShownDone(t);
   // Stay in place for a moment (and in the agenda, fade out afterwards) before reordering.
   if (next) lingering[t.id] = LingerSeconds; else lingering.Remove(t.id);
   app.ToggleTodoSoon(t.id, next, this);
   Rebuild(true);
   RedrawCard();
  }

  // ---- Input ------------------------------------------------------------------------------

  public override bool HandleKey(Keys keyData) {
   if (edit != EditTarget.None) {
    if (keyData == Keys.Enter) { CommitEdit(true, true); return true; }
    if (keyData == Keys.Escape) { CommitEdit(false, false); return true; }
    if (keyData == Keys.Tab && edit == EditTarget.NewTodo) { CommitEdit(true, true); return true; }
    return field.HandleKey(keyData);
   }
   Keys code = keyData & Keys.KeyCode;
   if (keyData == Keys.Escape) { Dismiss(); return true; }
   if (keyData == Keys.Enter || keyData == (Keys.Control | Keys.N)) { BeginNew(); return true; }
   if (code == Keys.Up || code == Keys.PageUp) { scroll.Target -= code == Keys.Up ? RowH : ViewHeight * 0.8f; ClampScroll(); RedrawCard(); return true; }
   if (code == Keys.Down || code == Keys.PageDown) { scroll.Target += code == Keys.Down ? RowH : ViewHeight * 0.8f; ClampScroll(); RedrawCard(); return true; }
   // Plain typing keys fall through so WM_CHAR arrives (type to add); swallow shortcuts.
   bool modifier = (keyData & (Keys.Control | Keys.Alt)) != 0;
   return modifier || code == Keys.Tab || code == Keys.Left || code == Keys.Right || code == Keys.Home || code == Keys.End || code == Keys.Delete || (code >= Keys.F1 && code <= Keys.F24);
  }

  public override bool HandleChar(char c) {
   if (edit != EditTarget.None) { field.HandleChar(c); return true; }
   if (char.IsControl(c)) return true;
   BeginNew();
   field.HandleChar(c);
   return true;
  }

  protected override bool OutsidePaused() { return menu != null && !menu.IsDisposed && menu.Visible; }

  // Presses on the calendar / reminders widget are theirs: they switch this card instead.
  protected override void OnOutsidePress(Point screen) {
   if (app.Home != null && !app.Home.IsDisposed && app.Home.OwnsSheetPress(screen)) return;
   Dismiss();
  }

  protected override void OnDismissing() {
   CommitEdit(true, false);
   if (menu != null && !menu.IsDisposed) menu.Close();
  }

  protected override void OnDismissed() {
   lingering.Clear();
   ClearAgenda();
   states.Clear();
   rows.Clear();
   runs.Clear();
   effectRows.Clear();
   sprites.Clear();
   ClearHover();
  }

  void ClearHover() {
   pressedRetry = null;
   pressedRow = null;
   hoverRow = -1;
   addButtonHovered = addButtonPressed = false;
  }

  bool AddButtonAt(Point p, int row) { return row >= 0 && rows[row].Kind == RowKind.Add && p.X < TextX - 4; }

  protected override void OnCardMouseMove(Point p) {
   if (UpdateHover(p)) RedrawCard();
  }

  bool UpdateHover(Point p) {
   int next = RowAt(p);
   bool overAddButton = AddButtonAt(p, next);
   bool changed = next != hoverRow || overAddButton != addButtonHovered;
   hoverRow = next;
   addButtonHovered = overAddButton;
   Cursor cursor;
   if (DraftBounds.Contains(p)) cursor = Cursors.Hand;
   else if (next < 0 || rows[next].Kind == RowKind.Section || rows[next].Saving) cursor = Cursors.Default;
   else cursor = rows[next].Kind == RowKind.Add && !overAddButton ? Cursors.IBeam : Cursors.Hand;
   if (Cursor != cursor) Cursor = cursor;
   return changed;
  }

  protected override void OnCardMouseLeave() {
   if (hoverRow == -1 && !addButtonPressed && pressedRetry == null && pressedRow == null) return;
   ClearHover();
   RedrawCard();
  }

  protected override void OnCardMouseDown(Point p, MouseButtons button) {
   pressedRetry = button == MouseButtons.Left && !draftBusy && DraftBounds.Contains(p) && DraftRetryBounds.Contains(p)
    ? drafts[0] : null;
   int index = RowAt(p);
   pressedRow = index < 0 || rows[index].Saving ? null : rows[index];
   pressedButton = button;
   pressedCheck = p.X < TextX - 4;
   if (button != MouseButtons.Left || !AddButtonAt(p, index)) return;
   addButtonPressed = true;
   RedrawCard();
  }

  protected override void OnCardMouseWheel(Point p, int delta) {
   scroll.Target -= delta / 120f * RowH * 1.5f;
   ClampScroll();
   RedrawCard();
  }

  protected override void OnCardMouseUp(Point p, MouseButtons button) {
   Row pressed = pressedRow;
   pressedRow = null;
   var retry = pressedRetry;
   pressedRetry = null;
   if (retry != null) {
    if (button == MouseButtons.Left && DraftRetryBounds.Contains(p) && drafts.Count > 0 && drafts[0] == retry) RetryDraft();
    return;
   }
   if (DraftBounds.Contains(p) && (button == MouseButtons.Left || button == MouseButtons.Right)) {
    addButtonPressed = false;
    if (!draftBusy && (button == MouseButtons.Right || !DraftRetryBounds.Contains(p))) ShowDraftMenu(p);
    return;
   }
   bool pressedAdd = button == MouseButtons.Left && addButtonPressed;
   if (pressedAdd) {
    addButtonPressed = false;
    RedrawCard();
   }
   int i = RowAt(p);
   if (i < 0) { if (button == MouseButtons.Left) CommitEdit(true, false); return; }
   Row row = rows[i];
   // A pending write can insert, move or remove a row while the mouse is down.
   if (button != pressedButton || row != pressed || row.Saving) return;
   if (button == MouseButtons.Left && row.Kind == RowKind.Todo && pressedCheck != (p.X < TextX - 4)) return;
   if (button == MouseButtons.Right) {
    if (row.Kind == RowKind.Todo) ShowTodoMenu(row.Todo, p);
    return;
   }
   if (button != MouseButtons.Left) return;
   switch (row.Kind) {
    case RowKind.Todo:
     if (p.X < TextX - 4) { CommitEdit(true, false); Toggle(row.Todo); }
     else if (!(edit == EditTarget.RenameTodo && editTodoId == row.Todo.id)) BeginRename(row.Todo);
     break;
    case RowKind.Add:
     if (edit != EditTarget.NewTodo) BeginNew();
     else if (AddButtonAt(p, i)) {
      if (pressedAdd && !String.IsNullOrWhiteSpace(field.Text)) CommitEdit(true, true);
     } else if (field.Text.Length > 0) {
      using (var g = CreateGraphics()) {
       Ui.PrepareQuality(g);
       field.PlaceCaret(g, fieldFont, p.X - TextX);
      }
     }
     if (IsOpen) app.PushKeyTarget(this);
     lastImePosition = null;
     RedrawCard();
     break;
    case RowKind.Note:
     if (edit != EditTarget.Note) BeginNote();
     break;
    default:
     CommitEdit(true, false);
     break;
   }
  }

  void ShowTodoMenu(DeskTodo t, Point cardPoint) {
   CommitEdit(true, false);
   if (menu != null && !menu.IsDisposed) menu.Dispose();
   menu = new ContextMenuStrip();
   PanelDrawing.StyleMenu(menu);
   string id = t.id, tomorrow = Reminders.AddDays(todayKey, 1), nextWeek = Reminders.AddDays(todayKey, 7);
   string today = todayKey;
   if (t.due != today) AddMenuItem("改到今天", () => app.QueueReminderWork(s => s.SetTodoDue(id, today)));
   if (t.due != tomorrow) AddMenuItem("改到明天", () => app.QueueReminderWork(s => s.SetTodoDue(id, tomorrow)));
   AddMenuItem("推迟一周", () => app.QueueReminderWork(s => s.SetTodoDue(id, nextWeek)));
   if (!String.IsNullOrEmpty(t.due)) AddMenuItem("移除日期", () => app.QueueReminderWork(s => s.SetTodoDue(id, "")));
   menu.Items.Add(new ToolStripSeparator());
   AddMenuItem("重命名", delegate { var current = app.Service.FindTodo(id); if (current != null) BeginRename(current); });
   menu.Items.Add(new ToolStripSeparator());
   ToolStripItem remove = AddMenuItem("删除", () => app.QueueReminderWork(s => s.DeleteTodo(id)));
   remove.Tag = PanelDrawing.Destructive;
   ShowMenuAt(cardPoint);
  }

  void ShowMenuAt(Point cardPoint) {
   var shown = menu;
   shown.Closed += delegate { BeginInvoke((MethodInvoker)delegate { if (!shown.IsDisposed) shown.Dispose(); }); };
   shown.Show(this, new Point(cardPoint.X + ShadowPad, cardPoint.Y + ShadowPad));
  }

  ToolStripItem AddMenuItem(string text, Action action) {
   return menu.Items.Add(text, null, delegate { BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) action(); }); });
  }

  // ---- Animation and drawing ------------------------------------------------------------

  protected override bool CardHasPendingWork { get { return lingering.Count > 0; } }

  protected override bool StepCard(double dt) {
   bool moving = scroll.StepChanged(dt);
   bool shifting = false;
   foreach (var run in runs) {
    if (run.Shift != null) shifting |= run.Shift.StepChanged(dt);
   }
   if (!shifting && runs.Count > 1) {
    runs.Clear();
    runs.Add(new RowRun());
   }
   moving |= shifting;
   int active = 0;
   for (int i = 0; i < effectRows.Count; i++) {
    Row row = effectRows[i];
    moving |= row.Check.Step(dt) | row.Fade.Step(dt);
    if (!row.EffectsSettled) effectRows[active++] = row;
   }
   effectRows.RemoveRange(active, effectRows.Count - active);
   if (lingering.Count > 0) {
    bool rebuild = false;
    lingeringIds.Clear();
    lingeringIds.AddRange(lingering.Keys);
    foreach (var id in lingeringIds) {
     double before = lingering[id], after = before - dt;
     lingering[id] = after;
     if (before > 0 && after <= 0) rebuild = true;
     if (after <= (mode == SheetMode.Day ? 0 : -0.25)) { lingering.Remove(id); rebuild = true; }
    }
    if (rebuild) { Rebuild(true); Relayout(); moving = true; }
   }
   return moving;
  }

  protected override void DrawCard(Graphics g) {
   // Scrolling and reorders can move a new row under a stationary pointer.
   if (MouseCard.X >= 0) UpdateHover(MouseCard);
   float w = CardSize.Width;
   DrawHeader(g, w);
   if (drafts.Count > 0) DrawDraft(g);
   var clip = new RectangleF(0, HeaderH - 2, w, CardSize.Height - HeaderH - BottomPad + 4);
   var old = g.Clip;
   g.SetClip(clip, System.Drawing.Drawing2D.CombineMode.Intersect);
   for (int r = 0; r < runs.Count; r++) {
    int end = r + 1 < runs.Count ? runs[r + 1].Start : rows.Count;
    for (int i = FirstRowAt(clip.Top, runs[r].Start, end); i < end; i++) {
     Row row = rows[i];
     float top = RowTop(row);
     if (top > clip.Bottom) break;
     DrawRow(g, row, i, top, w, i + 1 < rows.Count ? rows[i + 1] : null);
    }
   }
   g.Clip = old;
   old.Dispose();
   if (contentHeight > ViewHeight + 1) DrawScrollHint(g, w);
  }

  void DrawHeader(Graphics g, float w) {
   if (mode == SheetMode.Day) {
    int titleW = sprites.Draw(g, headerDate, Ui.Cjk, FontStyle.Bold, Theme.LargeTitle, Theme.Label, 0.15f, PadX, 34, 220);
    sprites.Draw(g, headerDetail, Ui.Cjk, FontStyle.Regular, Theme.Footnote, Theme.SecondaryLabel, 0.2f, PadX + titleW + 8, 37, 90);
    if (dateKey == todayKey) DrawChip(g, "今天", Theme.Red, w - PadX, 34);
    else if (headerYear != null) sprites.Draw(g, headerYear, Ui.Cjk, FontStyle.Regular, Theme.Footnote, Theme.SecondaryLabel, 0.2f, w - PadX - 44, 37, 60);
   } else {
    int titleW = sprites.Draw(g, "提醒事项", Ui.Cjk, FontStyle.Bold, Theme.LargeTitle, Theme.BlueOnGlass, 0.15f, PadX, 34, 220);
    sprites.Draw(g, headerDetail, Ui.Cjk, FontStyle.Regular, Theme.Footnote, Theme.SecondaryLabel, 0.2f, PadX + titleW + 8, 37, 90);
    DrawChip(g, headerDate, Theme.Red, w - PadX, 34);
   }
  }

  // A solid pill with white text (iOS badge): red text on a tinted pill blurs into the glass.
  void DrawChip(Graphics g, string text, Color color, float right, float cy) {
   var bmp = sprites.Get(text, Ui.Cjk, FontStyle.Bold, Theme.Caption, Color.White, 0.1f, 120);
   if (bmp == null) return;
   float tw = bmp.Width - 2, h = 22, width = tw + 18;
   var r = new RectangleF((float)Math.Round(right - width), (float)Math.Round(cy - h / 2f), (float)Math.Round(width), h);
   using (var path = Ui.Squircle(r, h / 2f))
   using (var b = new SolidBrush(Color.FromArgb(255, color))) g.FillPath(b, path);
   Ui.Blit(g, bmp, (int)Math.Round(r.X + 9) - 1, (int)Math.Round(cy - bmp.Height / 2f));
  }

  void DrawRow(Graphics g, Row row, int index, float top, float w, Row next) {
   float alpha = Math.Max(0, Math.Min(1, row.Fade.F));
   if (alpha <= 0.01f) return;
   float cy = top + row.Height / 2f;
   bool editingThis = (row.Kind == RowKind.Todo && edit == EditTarget.RenameTodo && editTodoId == row.Todo.id) ||
    (row.Kind == RowKind.Add && edit == EditTarget.NewTodo) || (row.Kind == RowKind.Note && edit == EditTarget.Note);
   if (index == hoverRow && row.Kind != RowKind.Section && !row.Saving && !editingThis) {
    using (var path = Ui.Squircle(new RectangleF(6, top + 2, w - 12, row.Height - 4), Theme.RowRadius))
    using (var b = new SolidBrush(Ui.WithAlpha(Theme.ControlFill, 0.7 * alpha))) g.FillPath(b, path);
   }
   int textMax = (int)(w - TextX - PadX);
   switch (row.Kind) {
    case RowKind.Section:
     sprites.Draw(g, row.Text, Ui.Cjk, FontStyle.Bold, Theme.Footnote, row.TextColor, 0.1f, PadX + 2, top + row.Height / 2f + 3, (int)(w - PadX * 2));
     break;
    case RowKind.Todo: {
     checks.Draw(g, new PointF(PadX + 12, cy), CheckD, row.Check.F, row.Saving ? Theme.QuaternaryLabel : Theme.TertiaryLabel, alpha);
     int trailingW = 0;
     if (!editingThis && (row.Overdue || row.Saving)) {
      // Most overdue rows can be offscreen. Only format visible dates, once per layout.
      if (row.Trailing == null) row.Trailing = Reminders.RelativeDay(row.Todo.due, todayKey);
      trailingW = sprites.DrawTrailing(g, row.Trailing, Theme.Footnote, row.Saving ? Theme.SecondaryLabel : Theme.Red,
       CardSize.Width - PadX, cy, 120, alpha);
     }
     if (editingThis) DrawField(g, new RectangleF(TextX, top + 6, textMax, row.Height - 12), null);
     else sprites.Draw(g, DisplayTitle(row.Todo), Ui.Cjk, FontStyle.Regular, Theme.Body, row.TextColor, 0.15f, TextX, cy, Math.Max(20, textMax - trailingW), alpha);
     if (next != null && next.Kind == RowKind.Todo) {
      Color edge = Ui.WithAlpha(Theme.Separator, alpha);
      if (separator.Color != edge) separator.Color = edge;
      g.DrawLine(separator, TextX, top + row.Height - 0.5f, w - PadX, top + row.Height - 0.5f);
     }
     break;
    }
    case RowKind.Add: {
     bool overButton = index == hoverRow && addButtonHovered;
     float diameter = addButtonPressed && overButton ? CheckD - 2 : overButton ? CheckD + 2 : CheckD;
     Reminders.DrawPlusDisc(g, new PointF(PadX + 12, cy), diameter, 1f);
     if (editingThis) {
      TextField.DrawPill(g, new RectangleF(TextX - 7, top + 5, textMax + 10, row.Height - 10), 8f, 0.8f, false);
      DrawField(g, new RectangleF(TextX, top + 6, textMax, row.Height - 12), "新提醒事项");
     } else {
      sprites.Draw(g, row.Text, Ui.Cjk, FontStyle.Regular, Theme.Body, Theme.BlueOnGlass, 0.15f, TextX, cy, textMax);
     }
     break;
    }
    case RowKind.Note: {
     separator.Color = Theme.Separator;
     g.DrawLine(separator, PadX, top + 6.5f, w - PadX, top + 6.5f);
     float ncy = cy + 3;
     sprites.Draw(g, "备注", Ui.Cjk, FontStyle.Regular, Theme.Footnote, Theme.SecondaryLabel, 0.15f, PadX + 2, ncy, 60);
     string note = DisplayNote();
     if (editingThis) DrawField(g, new RectangleF(TextX, ncy - 14, textMax, 28), "添加备注");
     else if (!String.IsNullOrEmpty(note)) sprites.Draw(g, note, Ui.Cjk, FontStyle.Regular, Theme.Callout, Theme.Orange, 0.15f, TextX, ncy, textMax);
     else sprites.Draw(g, "添加备注", Ui.Cjk, FontStyle.Regular, Theme.Callout, Theme.TertiaryLabel, 0.15f, TextX, ncy, textMax);
     break;
    }
   }
  }

  void DrawField(Graphics g, RectangleF r, string placeholder) {
   field.Draw(g, r, edit == EditTarget.Note ? noteFont : fieldFont, false, placeholder, edit == EditTarget.Note ? Theme.Orange : Theme.Label);
   // Let the IME composition / candidate window follow the caret.
   if (app.DesktopFolders != null && !app.DesktopFolders.IsDisposed) {
    Point position = CardToScreen(new PointF(field.CaretPoint.X - 2, field.CaretPoint.Y + 2));
    if (position != lastImePosition && app.DesktopFolders.PlaceImeWindow(position)) lastImePosition = position;
   }
  }

  void DrawScrollHint(Graphics g, float w) {
   float view = ViewHeight, total = contentHeight;
   float h = Math.Max(24, view * view / total);
   float y = HeaderH + (view - h) * Math.Max(0, Math.Min(1, scroll.F / Math.Max(1, total - view)));
   using (var path = Ui.Squircle(new RectangleF(w - 6, y, 3, h), 1.5f))
   using (var b = new SolidBrush(Theme.TertiaryLabel)) g.FillPath(b, path);
  }

  // ---- Layout facts for the self-test -----------------------------------------------------

  /// Lays the card out for `day` (or today's agenda) without showing it.
  internal void PrepareForTest(SheetMode testMode, string day, Rectangle work) {
   mode = testMode;
   todayKey = Reminders.TodayKey();
   dateKey = testMode == SheetMode.Day ? day : todayKey;
   cardX = work.Left + 400;
   cardTop = work.Top + 226;
   maxCardHeight = Math.Min(work.Bottom - 12 - cardTop, (int)(work.Height * 0.78));
   foreach (var s in states.Values) s.Placed = false;
   Rebuild(false);
   SizeCardForTest(new Size(CardWidth, LayoutHeight));
  }
  internal void BeginNewForTest() { BeginNew(); }
  internal void RefreshForTest() { Rebuild(true); Relayout(); }
  internal int RowAtForTest(int y) { return RowAt(new Point(TextX, y)); }
  /// Ticks the first open reminder shown (bench: the check animation).
  internal bool TickFirstForTest() {
   foreach (var row in rows) if (row.Todo != null && !row.Saving && !ShownDone(row.Todo)) { Toggle(row.Todo); return true; }
   return false;
  }

  /// Row rectangles in card coordinates, as drawn when landed and not scrolled.
  internal List<RectangleF> RowRects() {
   var list = new List<RectangleF>();
   foreach (var row in rows) list.Add(new RectangleF(0, HeaderH + row.Target, CardSize.Width, row.Height));
   return list;
  }
  internal int RowCount { get { return rows.Count; } }

  protected override void Dispose(bool disposing) {
   if (disposing) {
    sprites.Dispose();
    checks.Dispose();
    separator.Dispose();
    fieldFont.Dispose();
    noteFont.Dispose();
    if (menu != null) menu.Dispose();
   }
   base.Dispose(disposing);
  }
 }
}
