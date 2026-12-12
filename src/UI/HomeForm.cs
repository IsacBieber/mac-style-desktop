using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

using MacDesk.Core;

namespace MacDeskNative {
 // The left column is widgets only (iOS style). Folders live on DesktopFolderForm, never here.
 // Frosted-wallpaper glass, rendered into a persistent layered surface, animated with springs.
 public partial class HomeForm : Form {
  readonly AppController app;
  readonly Timer timer = new Timer();
  readonly LayeredSurface surface = new LayeredSurface();
  readonly FramePump pump;

  readonly Font chevronFont = Ui.MakeFont(Ui.TextSemibold, 17f, FontStyle.Regular);

  static readonly Rectangle ClockCard = new Rectangle(4, 4, 344, 206);
  const int MonthTop = 226, CardWidth = 344, WidgetWidth = 356;
  const int CalendarBottomPadding = 11, NoteHeight = 24;
  static readonly Rectangle PrevMonth = new Rectangle(258, 240, 34, 30);
  static readonly Rectangle NextMonth = new Rectangle(296, 240, 34, 30);
  static readonly Rectangle TodayButton = new Rectangle(196, 241, 58, 28);
  const float CardRadius = 26f;
  const int GridLeft = 22, GridTop = 306, CellW = 44, CellH = 34;

  Bitmap wallpaperPixels;
  const int MaxWidgetHeight = GridTop + 6 * CellH + CalendarBottomPadding + NoteHeight + TodoGap + TodoWidget.CardHeight + 12;

  bool rendering, draggingCard, frameRequested;
  Point mouseClient = new Point(-999, -999);
  Point dragDownScreen, dragOrigLoc, dragTargetLocation;
  enum CalendarTarget { None, PreviousMonth, NextMonth, Today, Day, Widget }
  int monthOffset, hoveredDay = -1, monthWheelDelta, paintedShift;
  DateTime pressedDate;
  CalendarTarget pressedTarget;
  readonly Spring monthHover = new Spring(0, 0.2, 1.0);
  readonly Spring monthSlide = new Spring(0, 0.34, 0.86);
  readonly Spring dayHover = new Spring(0, 0.16, 1.0);
  readonly Spring navPress = new Spring(1, 0.22, 0.55);
  int dayHoverTarget = -1;
  long renderedMinute = -1;
  Rectangle MonthCard, GridRegion, FooterRegion, TodoCard;
  DateTime calendarMonth;
  DesktopData calendarData;
  TodoQueries.MonthData calendarSummary;
  readonly TodoWidget todos;
  const int TodoGap = 14;
  bool gridDirty = true;

  public bool DesktopChildMode { get; private set; }

  internal static DateTime BeijingFromUtc(DateTime utc) {
   if (utc.Kind != DateTimeKind.Utc) throw new ArgumentException("必须传入 UTC 时间。", "utc");
   return DateTime.SpecifyKind(utc.AddHours(8), DateTimeKind.Unspecified);
  }

  public HomeForm(AppController controller) {
   DesktopChildMode = NativeDesktopHost.Parent != IntPtr.Zero;
   if (DesktopChildMode) TopLevel = false;
   app = controller;
   todos = new TodoWidget(controller);
   AutoScaleMode = AutoScaleMode.None;
   FormBorderStyle = FormBorderStyle.None;
   ShowInTaskbar = true;
   TopMost = false;
   StartPosition = FormStartPosition.Manual;
   int initX = (app.Data.homeX >= 0 && app.Data.homeY >= 0) ? app.Data.homeX : 276;
   int initY = (app.Data.homeX >= 0 && app.Data.homeY >= 0) ? app.Data.homeY : 56;
   Location = new Point(initX, initY);
   UpdateCalendarLayout(DisplayedMonth(BeijingFromUtc(DateTime.UtcNow)));
   SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
   AccessibleName = "桌面小组件：北京时间和月历";
   AccessibleDescription = "点击日期查看当天的提醒事项和备注，滚轮切换月份；下方是提醒事项小组件。";
   pump = new FramePump(this, Tick);
   Wallpaper.Changed += OnWallpaperChanged;

   var menu = new ContextMenuStrip();
   PanelDrawing.StyleMenu(menu);
   menu.Items.Add("新建桌面文件夹", null, delegate {
    BeginInvoke((Action)delegate { if (!IsDisposed) app.CreateAndOpenNewGroup(PointToScreen(new Point(480, 120))); });
   });
   menu.Items.Add("新建提醒事项", null, delegate {
    BeginInvoke((Action)delegate { if (!IsDisposed) app.ShowAgenda(RectangleToScreen(TodoCard), RectangleToScreen(TodoCard), true); });
   });
   menu.Items.Add("回到本月", null, delegate { ChangeMonth(-monthOffset); });
   menu.Items.Add(new ToolStripSeparator());
   menu.Items.Add("退出 MacDesk", null, delegate { BeginInvoke((Action)delegate { if (!IsDisposed) app.Quit(); }); });
   ContextMenuStrip = menu;

   timer.Interval = 1000;
   timer.Tick += delegate {
    EnsureZOrder();
    if (todos.DayChanged) {
     todos.Refresh(false);
     gridDirty = true;
     if (app.CurrentDaySheet != null) app.CurrentDaySheet.RefreshData();
    }
    if (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute != renderedMinute) Render();
    else Wallpaper.RefreshIfNeeded();
   };
   timer.Start();
   todos.Refresh(false);
   RefreshData();
  }

  void EnsureZOrder() {
   if (!DesktopChildMode || !IsHandleCreated) return;
   IntPtr folders = app != null && app.DesktopFolders != null && !app.DesktopFolders.IsDisposed && app.DesktopFolders.IsHandleCreated
    ? app.DesktopFolders.Handle : IntPtr.Zero;
   NativeDesktopHost.EnsureChildTopOrder(Handle, folders);
  }

  protected override bool ShowWithoutActivation { get { return true; } }

  protected override CreateParams CreateParams {
   get {
    var p = base.CreateParams;
    if (DesktopChildMode && NativeDesktopHost.Parent != IntPtr.Zero) {
     p.Parent = NativeDesktopHost.Parent;
     p.Style = (p.Style | 0x40000000) & ~unchecked((int)0x80000000);
    } else {
     p.Parent = IntPtr.Zero;
     p.Style = (p.Style | unchecked((int)0x80000000)) & ~0x40000000;
    }
    p.ExStyle = (p.ExStyle | 0x80000 | 0x80) & ~0x40000;
    return p;
   }
  }

  protected override void CreateHandle() {
   if (DesktopChildMode && NativeDesktopHost.Parent != IntPtr.Zero) {
    try {
     base.CreateHandle();
     return;
    } catch (Exception ex) {
     NativeDesktopHost.ResetStaleHandle(this);
     DesktopChildMode = false;
     NativeDesktopHost.DisableChildHosting("HomeForm child hosting fallback: " + ex.Message);
     TopLevel = true;
    }
   } else if (DesktopChildMode) {
    DesktopChildMode = false;
    TopLevel = true;
   }
   base.CreateHandle();
  }

  bool HitsCard(Point pt) { return ClockCard.Contains(pt) || MonthCard.Contains(pt) || TodoCard.Contains(pt); }

  /// Presses on the calendar or the reminders widget drive the day card themselves, so the
  /// card must not treat them as "outside".
  internal bool OwnsSheetPress(Point screen) {
   if (!IsHandleCreated) return false;
   Point p = PointToClient(screen);
   return MonthCard.Contains(p) || TodoCard.Contains(p);
  }
  internal TodoWidget ReminderWidget { get { return todos; } }

  protected override void WndProc(ref Message m) {
   if (m.Msg == 0x7B && ContextMenuStrip != null) {
    long p = m.LParam.ToInt64();
    Point screen = p == -1 ? Cursor.Position : new Point((short)(p & 65535), (short)((p >> 16) & 65535));
    app.ShowDesktopMenu(ContextMenuStrip, screen);
    m.Result = IntPtr.Zero;
    return;
   }
   if (m.Msg == 0x84) {
    long packed = m.LParam.ToInt64();
    var point = PointToClient(new Point((short)(packed & 65535), (short)((packed >> 16) & 65535)));
    if (!HitsCard(point)) { m.Result = new IntPtr(-1); return; }
   }
   if (m.Msg == 0x14) { m.Result = new IntPtr(1); return; }
   base.WndProc(ref m);
  }

  public void RefreshData() {
   if (IsDisposed || Disposing) return;
   todos.Refresh(IsHandleCreated && Visible);
   Render();
   Wake();
  }

  internal void RefreshReminderPreview() {
   if (IsDisposed || Disposing) return;
   calendarData = null; // A pending tick can change counts before the stored snapshot changes.
   todos.Refresh(IsHandleCreated && Visible);
   Wake();
  }

  void ChangeMonth(int delta) {
   if (delta == 0) return;
   int next = ClampOffset(Reminders.Today(), (long)monthOffset + delta);
   if (next == monthOffset) return;
   monthOffset = next;
   if (pressedTarget == CalendarTarget.Day) pressedTarget = CalendarTarget.None;
   // Slide the new month in from the side it came from.
   monthSlide.Value = delta > 0 ? 1 : -1;
   monthSlide.Velocity = 0;
   monthSlide.Target = 0;
   hoveredDay = -1;
   Wake();
  }

  // --- Animation & rendering ------------------------------------------------------------

  void Wake() {
   frameRequested = true;
   if (!IsDisposed && IsHandleCreated) pump.Start();
  }


  bool Tick(double dt) {
   if (draggingCard) {
    ApplyDragTarget();
    return true;
   }
   bool active = false;
   monthHover.Target = MonthCard.Contains(mouseClient) ? 1 : 0;
   if (dayHoverTarget != hoveredDay) { dayHoverTarget = hoveredDay; dayHover.Snap(0); frameRequested = true; }
   dayHover.Target = hoveredDay > 0 ? 1 : 0;
   navPress.Target = pressedTarget == CalendarTarget.PreviousMonth || pressedTarget == CalendarTarget.NextMonth ? 0.88 : 1;
   active |= monthHover.StepChanged(dt);
   active |= monthSlide.StepChanged(dt);
   active |= dayHover.StepChanged(dt);
   active |= navPress.StepChanged(dt);
   bool waiting;
   active |= todos.Step(dt, out waiting);
   if (active || frameRequested) { frameRequested = false; Render(); }
   return active || waiting;
  }

  void OnWallpaperChanged(object sender, EventArgs e) {
   if (IsDisposed || !IsHandleCreated) return;
   BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Render(); });
  }

  // --- Render caches -----------------------------------------------------------------------
  // Everything that does not change between animation frames is rendered once into a layer;
  // a hover / month-slide frame only copies layers and draws the one moving element.
  // Four to six weeks, with or without a footer. Only keep layers at this screen origin.
  readonly Dictionary<Size, Bitmap> cardLayers = new Dictionary<Size, Bitmap>();
  readonly Bitmap[] dateLabels = new Bitmap[3 * 32];
  Bitmap clockPlate, clockCache, headerCache, gridCache, footerCache, todayLabel;
  string footerKey;
  Point cardsOrigin;
  Backdrop cardsSource;
  bool cardsWhileDragging;
  DateTime headerMonth, gridToday;
  readonly System.Drawing.Imaging.ImageAttributes blitAttributes = new System.Drawing.Imaging.ImageAttributes();
  readonly System.Drawing.Imaging.ColorMatrix blitMatrix = new System.Drawing.Imaging.ColorMatrix();
  static readonly Rectangle HeaderRegion = new Rectangle(16, 236, 250, 38);

  static Bitmap Layer(Rectangle region, out Graphics g) {
   var bmp = new Bitmap(Math.Max(1, region.Width), Math.Max(1, region.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
   g = Graphics.FromImage(bmp);
   g.Clear(Color.Transparent);
   Ui.PrepareQuality(g);
   g.TranslateTransform(-region.X, -region.Y);
   return bmp;
  }
  static void Replace(ref Bitmap cache, Bitmap next) { if (cache != null) cache.Dispose(); cache = next; }

  void DrawCard(Graphics g, Rectangle bounds, Bitmap glass) {
   var r = new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height);
   for (int i = 0; i < 3; i++) {
    float spread = 2f + i * 3f;
    var s = new RectangleF(r.X - spread * 0.5f, r.Y + 3f, r.Width + spread, r.Height + spread * 0.6f);
    using (var path = Ui.Squircle(s, CardRadius + spread * 0.5f))
    using (var b = new SolidBrush(Color.FromArgb(14 - i * 3, 0, 0, 0))) g.FillPath(b, path);
   }
   if (glass != null) Material.FillAligned(g, bounds, CardRadius, glass, bounds.Location);
   else using (var shape = Ui.Squircle(r, CardRadius)) Material.Fill(g, shape, null, Color.Transparent, Material.WidgetTint);
   Material.Rim(g, r, CardRadius, 0.7f);
  }

  static readonly string[] WeekLetters = { "日", "一", "二", "三", "四", "五", "六" };
  void DrawCalendarCards(Graphics g, Bitmap glass) {
   DrawCard(g, MonthCard, glass);
   DrawCard(g, TodoCard, glass);
   using (var f = Ui.Centered(false))
    for (int c = 0; c < 7; c++)
     using (var b = new SolidBrush(c == 0 || c == 6 ? Ui.TertiaryLabel : Ui.SecondaryLabel))
      TextStyle.Draw(g, WeekLetters[c], Ui.Cjk, FontStyle.Bold, 12f, b.Color, new RectangleF(GridLeft + c * CellW, 280, CellW, 22), f, 0f);
  }

  void ClearCardLayers() {
   foreach (var layer in cardLayers.Values) layer.Dispose();
   cardLayers.Clear();
  }

  void DrawCards(Graphics g) {
   // While carried, let the compositor show the desktop through a reusable alpha layer.
   // Rebuild the aligned frost once after landing, outside the pointer-move path.
   Backdrop bd = draggingCard ? null : Wallpaper.Current;
   Point origin = draggingCard ? Point.Empty : PointToScreen(Point.Empty);
   DrawCardsAt(g, bd, origin);
  }

  void DrawCardsAt(Graphics g, Backdrop bd, Point origin) {
   if (cardsOrigin != origin || cardsSource != bd || cardsWhileDragging != draggingCard) {
    var area = new Rectangle(origin, new Size(WidgetWidth, MaxWidgetHeight));
    Replace(ref wallpaperPixels, bd == null ? null : bd.CopyWidgetRegion(area));
    Replace(ref clockPlate, null);
    ClearCardLayers();
    cardsOrigin = origin;
    cardsSource = bd;
    cardsWhileDragging = draggingCard;
   }
   // Only the calendar and reminders move when the number of weeks changes.
   if (clockPlate == null) {
    Graphics cg;
    clockPlate = Layer(new Rectangle(0, 0, WidgetWidth, MonthTop), out cg);
    using (cg) DrawCard(cg, ClockCard, wallpaperPixels);
   }
   Bitmap cardsCache;
   if (!cardLayers.TryGetValue(Size, out cardsCache)) {
    if (cardLayers.Count >= 6) ClearCardLayers();
    Graphics cg;
    cardsCache = Layer(new Rectangle(0, MonthTop, Width, Height - MonthTop), out cg);
    try {
     using (cg) DrawCalendarCards(cg, wallpaperPixels);
     cardLayers.Add(Size, cardsCache);
    } catch { cardsCache.Dispose(); throw; }
   }
   var mode = g.CompositingMode;
   g.CompositingMode = CompositingMode.SourceCopy;
   Ui.Blit(g, clockPlate, 0, 0);
   Ui.Blit(g, cardsCache, 0, MonthTop);
   g.CompositingMode = mode;
  }

  void Render() {
   if (IsDisposed || Disposing || rendering || !IsHandleCreated || Width < 1 || Height < 1) return;
   rendering = true;
   try {
    DateTime utc = DateTime.UtcNow, now = BeijingFromUtc(utc);
    long minute = utc.Ticks / TimeSpan.TicksPerMinute;
    DateTime month = DisplayedMonth(now);
    bool changedMonth = month != calendarMonth;
    UpdateCalendarLayout(month);
    int shift = (int)Math.Round(monthSlide.F * 60f);
    if (shift != paintedShift || changedMonth) {
     paintedShift = shift;
     TargetAt(mouseClient, out hoveredDay);
    }
    var g = surface.Begin(Size);
    Ui.PrepareQuality(g);
    DrawCards(g);
    DrawClock(g, now, minute != renderedMinute);
    DrawCalendar(g, now.Date, month);
    todos.Draw(g);
    surface.Present(Handle, DesktopChildMode ? (Point?)null : Location, 255, null);
    renderedMinute = minute;
   } finally { rendering = false; }
  }

  static readonly string[] WeekNames = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
  static readonly string[] MonthNames = { "一月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "十一月", "十二月" };

  void DrawClock(Graphics g, DateTime now, bool minuteChanged) {
   if (clockCache == null || minuteChanged) {
    string time = now.ToString("HH:mm");
    string date = now.Month + "月" + now.Day + "日 " + WeekNames[(int)now.DayOfWeek];
    Graphics cg;
    Replace(ref clockCache, Layer(ClockCard, out cg));
    using (cg) using (var lead = Ui.Leading()) {
     TextStyle.Draw(cg, "北京时间", Ui.Cjk, FontStyle.Regular, 13.5f, Ui.SecondaryLabel, new RectangleF(24, 22, 150, 28), lead, 0.35f);
     TextStyle.Draw(cg, time, Ui.DisplaySemibold, FontStyle.Regular, 74f, Ui.Label, new RectangleF(18, 52, 320, 100), lead, 0f);
     TextStyle.Draw(cg, date, Ui.Cjk, FontStyle.Regular, 16f, Ui.SecondaryLabel, new RectangleF(24, 156, 300, 28), lead, 0.45f);
    }
   }
   Ui.Blit(g, clockCache, ClockCard.X, ClockCard.Y);
  }

  static RectangleF Scale(Rectangle r, float s) {
   float w = r.Width * s, h = r.Height * s;
   return new RectangleF(r.X + (r.Width - w) / 2f, r.Y + (r.Height - h) / 2f, w, h);
  }

  static int ClampOffset(DateTime today, long offset) {
   int index = (today.Year - 1) * 12 + today.Month - 1;
   return (int)Math.Max(-index, Math.Min(9999 * 12 - 1 - index, offset));
  }
  DateTime DisplayedMonth(DateTime today) {
   monthOffset = ClampOffset(today, monthOffset);
   return new DateTime(today.Year, today.Month, 1).AddMonths(monthOffset);
  }

  static int CalendarRows(DateTime month) {
   return ((int)month.DayOfWeek + DateTime.DaysInMonth(month.Year, month.Month) + 6) / 7;
  }

  internal static Rectangle CalendarCardBounds(DateTime month, bool hasNotes) {
   int bottom = GridTop + CalendarRows(month) * CellH + CalendarBottomPadding + (hasNotes ? NoteHeight : 0);
   return Rectangle.FromLTRB(4, MonthTop, 4 + CardWidth, bottom);
  }

  private void UpdateCalendarLayout(DateTime month) {
   var data = app.Data;
   if (month == calendarMonth && data == calendarData) return;
   var summary = new TodoQueries.MonthData(data, month.Year, month.Month,
    app.HasPendingTicks ? new Predicate<DeskTodo>(app.IsTodoDone) : null);
   gridDirty |= month != calendarMonth || calendarSummary == null || calendarSummary.MarkedDays != summary.MarkedDays;
   calendarMonth = month;
   calendarData = data;
   calendarSummary = summary;
   bool hasNotes = summary.MarkedDays != 0;
   int gridHeight = CalendarRows(month) * CellH;
   MonthCard = CalendarCardBounds(month, hasNotes);
   GridRegion = new Rectangle(GridLeft - 4, GridTop - 4, CellW * 7 + 8, gridHeight + 6);
   FooterRegion = new Rectangle(20, GridTop + gridHeight + 1, 312, NoteHeight);
   TodoCard = TodoCardBounds(MonthCard);
   todos.Bounds = TodoCard;
   int height = TodoCard.Bottom + 12;
   if (Size != new Size(WidgetWidth, height)) {
    bool grew = height > Height;
    Size = new Size(WidgetWidth, height);
    if (grew && Visible) FitCalendarOnScreen();
   }
  }

  /// The reminders widget: fixed size, right under the calendar.
  internal static Rectangle TodoCardBounds(Rectangle monthCard) {
   return new Rectangle(monthCard.X, monthCard.Bottom + TodoGap, TodoWidget.CardWidth, TodoWidget.CardHeight);
  }

  void FitCalendarOnScreen() {
   Point position = ClampLocation(Location);
   if (position != Location) Location = position;
  }

  internal Point ClampLocation(Point location) {
   Rectangle work = Screen.PrimaryScreen.WorkingArea;
   Point screen = PointToScreen(Point.Empty);
   int offsetX = screen.X - Left, offsetY = screen.Y - Top;
   int left = Math.Max(0, work.Left - offsetX), top = Math.Max(0, work.Top - offsetY);
   int right = Math.Max(left, work.Right - offsetX - Width), bottom = Math.Max(top, work.Bottom - offsetY - Height);
   return new Point(Math.Max(left, Math.Min(right, location.X)), Math.Max(top, Math.Min(bottom, location.Y)));
  }

  internal static int HitCalendarDay(Point pt, DateTime month) {
   int x = pt.X - GridLeft, y = pt.Y - GridTop;
   if (x < 0 || x >= 7 * CellW || y < 0 || y >= CalendarRows(month) * CellH) return -1;
   int day = (y / CellH) * 7 + x / CellW - (int)month.DayOfWeek + 1;
   return day >= 1 && day <= DateTime.DaysInMonth(month.Year, month.Month) ? day : -1;
  }

  internal static RectangleF DayCircle(DateTime month, int day) {
   int cell = (int)month.DayOfWeek + day - 1;
   return new RectangleF(GridLeft + (cell % 7) * CellW + (CellW - 30) / 2f, GridTop + (cell / 7) * CellH + 1, 30, 30);
  }

  Bitmap DateLabel(int day, bool today, bool weekend) {
   int key = day + (today ? 64 : weekend ? 32 : 0);
   if (dateLabels[key] != null) return dateLabels[key];
   Graphics cg;
   var r = new Rectangle(0, 0, 38, 30);
   var label = Layer(r, out cg);
   using (cg) using (var f = Ui.Centered(false)) {
    Color ink = today ? Color.White : weekend ? Ui.SecondaryLabel : Ui.Label;
    TextStyle.Draw(cg, day.ToString(), today ? Ui.TextSemibold : Ui.TextRegular, FontStyle.Regular, 15.5f, ink, r, f, today ? 0f : 0.35f);
   }
   return dateLabels[key] = label;
  }

  void DrawCalendar(Graphics g, DateTime today, DateTime month) {
   float slide = monthSlide.F;
   float hover = monthHover.F;
   float headerAlpha = 0.35f + 0.65f * (1 - Math.Min(1f, Math.Abs(slide)));
   float gridAlpha = 1 - Math.Min(1f, Math.Abs(slide)) * 0.8f;

   // Header (month name in iOS red + year), cached per month.
   if (headerCache == null || headerMonth != month) {
    Graphics cg;
    Replace(ref headerCache, Layer(HeaderRegion, out cg));
    using (cg) using (var lead = Ui.Leading()) {
     string name = MonthNames[month.Month - 1];
     var nameRect = new RectangleF(24, 238, 160, 34);
     TextStyle.Draw(cg, name, Ui.Cjk, FontStyle.Bold, 16.5f, Ui.Red, nameRect, lead, 0f);
     float nameW = TextStyle.Width(name, Ui.Cjk, FontStyle.Bold, 16.5f);
     TextStyle.Draw(cg, month.Year.ToString(), Ui.TextRegular, FontStyle.Regular, 16f, Ui.SecondaryLabel, new RectangleF(nameRect.X + nameW + 6, 238, 80, 34), lead, 0.3f);
    }
    headerMonth = month;
   }
   Ui.Blit(g, headerCache, HeaderRegion.X + (int)Math.Round(slide * 24), HeaderRegion.Y, headerAlpha, blitAttributes, blitMatrix);

   if (hover > 0.01f || monthOffset != 0) {
    float vis = Math.Max(hover, monthOffset != 0 ? 1f : 0f);
    DrawChevron(g, PrevMonth, "‹", vis, pressedTarget == CalendarTarget.PreviousMonth ? navPress.F : 1f);
    DrawChevron(g, NextMonth, "›", vis, pressedTarget == CalendarTarget.NextMonth ? navPress.F : 1f);
    if (monthOffset != 0) {
     bool over = TodayButton.Contains(mouseClient);
     using (var path = Ui.Squircle(TodayButton, TodayButton.Height / 2f))
     using (var b = new SolidBrush(over ? Theme.ControlFillHover : Theme.ControlFill)) g.FillPath(b, path);
     if (todayLabel == null) {
      Graphics cg;
      todayLabel = Layer(TodayButton, out cg);
      using (cg) using (var f = Ui.Centered(false))
       TextStyle.Draw(cg, "今天", Ui.Cjk, FontStyle.Bold, 12.5f, Ui.Red, TodayButton, f, 0f);
     }
     Ui.Blit(g, todayLabel, TodayButton.X, TodayButton.Y);
    }
   }

   // Day grid (numbers, today's red disc, note dots), cached per month + notes.
   int days = DateTime.DaysInMonth(month.Year, month.Month);
   if (gridCache == null || gridDirty || gridToday != today) {
    Graphics cg;
    Replace(ref gridCache, Layer(GridRegion, out cg));
    using (cg) {
     for (int d = 1; d <= days; d++) {
      int col = ((int)month.DayOfWeek + d - 1) % 7;
      RectangleF circle = DayCircle(month, d);
      bool isToday = month.Year == today.Year && month.Month == today.Month && d == today.Day;
      if (isToday) using (var b = new SolidBrush(Ui.Red)) cg.FillEllipse(b, circle);
      Bitmap label = DateLabel(d, isToday, col == 0 || col == 6);
      Ui.Blit(cg, label, (int)circle.X - 4, (int)circle.Y);
      if ((calendarSummary.MarkedDays & (1u << d)) != 0)
       using (var b = new SolidBrush(isToday ? Ui.Red : Ui.Orange)) cg.FillEllipse(b, circle.X + 15 - 2.5f, circle.Y + CellH - 5.5f, 5, 5);
     }
    }
    gridDirty = false;
    gridToday = today;
   }

   var oldClip = g.Clip;
   g.SetClip(new RectangleF(MonthCard.X + 6, GridRegion.Y, MonthCard.Width - 12, GridRegion.Height));
   int dx = paintedShift;
   bool hoveredIsToday = month.Year == today.Year && month.Month == today.Month && hoveredDay == today.Day;
   if (hoveredDay > 0 && hoveredDay <= days && !hoveredIsToday) {
    // The one live element: the hover disc grows under the number (drawn before the grid).
    float h = dayHover.F;
    RectangleF c = DayCircle(month, hoveredDay);
    var hc = new RectangleF(c.X + dx + 15 * (1 - h), c.Y + 15 * (1 - h), 30 * h, 30 * h);
    using (var b = new SolidBrush(Color.FromArgb((int)(52 * gridAlpha), 255, 255, 255))) g.FillEllipse(b, hc);
   }
   Ui.Blit(g, gridCache, GridRegion.X + dx, GridRegion.Y, gridAlpha, blitAttributes, blitMatrix);
   g.Clip = oldClip;
   oldClip.Dispose();

   string activeNote = hoveredDay > 0 && hoveredDay <= days ? DaySummary(hoveredDay) : null;
   string todayNote = month.Year == today.Year && month.Month == today.Month ? DaySummary(today.Day) : null;
   string footer = activeNote != null ? hoveredDay + "日 · " + activeNote : todayNote != null ? "今天 · " + todayNote : "";
   if (!String.IsNullOrEmpty(footer)) {
    if (footerCache == null || footerKey != footer) {
     Graphics cg;
     Replace(ref footerCache, Layer(FooterRegion, out cg));
     using (cg) using (var lead = Ui.Leading()) TextStyle.Draw(cg, footer, Ui.Cjk, FontStyle.Regular, 13f, Ui.Orange, new RectangleF(24, FooterRegion.Y, 300, 22), lead, 0.3f);
     footerKey = footer;
    }
    Ui.Blit(g, footerCache, FooterRegion.X, FooterRegion.Y);
   }
  }

  // "2 项待办 · 下午三点评审", or null when the day has neither.
  string DaySummary(int day) {
   string note = calendarSummary.Notes[day];
   int count = calendarSummary.Open[day];
   if (count == 0) return note;
   string todo = count + " 项待办";
   return note == null ? todo : todo + " · " + note;
  }

  void DrawChevron(Graphics g, Rectangle r, string glyph, float alpha, float scale) {
   bool over = r.Contains(mouseClient);
   var rr = Scale(r, scale);
   using (var path = Ui.Squircle(rr, rr.Height / 2f))
   using (var b = new SolidBrush(Ui.WithAlpha(over ? Theme.ControlFillHover : Theme.ControlFill, alpha))) g.FillPath(b, path);
   using (var f = Ui.Centered(false)) using (var b = new SolidBrush(Ui.WithAlpha(Ui.Red, alpha))) g.DrawString(glyph, chevronFont, b, new RectangleF(rr.X, rr.Y - 2, rr.Width, rr.Height), f);
  }

  protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Render(); }
  protected override void OnShown(EventArgs e) { base.OnShown(e); FitCalendarOnScreen(); }
  protected override void OnPaint(PaintEventArgs e) { }
  protected override void OnPaintBackground(PaintEventArgs e) { }

  // --- Input ----------------------------------------------------------------------------

  CalendarTarget TargetAt(Point pt, out int day) {
   day = -1;
   if (TodoCard.Contains(pt)) return todos.IsInteractive(pt) ? CalendarTarget.Widget : CalendarTarget.None;
   if (!MonthCard.Contains(pt)) return CalendarTarget.None;
   // Use the last rendered month and transform, even if another wheel event is queued.
   if (pt.X >= MonthCard.Left + 6 && pt.X < MonthCard.Right - 6)
    day = HitCalendarDay(new Point(pt.X - paintedShift, pt.Y), calendarMonth);
   bool navVisible = monthHover.Value > 0.3 || monthOffset != 0;
   if (navVisible && PrevMonth.Contains(pt)) return CalendarTarget.PreviousMonth;
   if (navVisible && NextMonth.Contains(pt)) return CalendarTarget.NextMonth;
   if (monthOffset != 0 && TodayButton.Contains(pt)) return CalendarTarget.Today;
   return day > 0 ? CalendarTarget.Day : CalendarTarget.None;
  }

  protected override void OnMouseDown(MouseEventArgs e) {
   base.OnMouseDown(e);
   if (e.Button != MouseButtons.Left) return;
   int day;
   pressedTarget = TargetAt(e.Location, out day);
   if (pressedTarget == CalendarTarget.Day) pressedDate = calendarMonth.AddDays(day - 1);
   if (pressedTarget == CalendarTarget.Widget) todos.MouseDown(e.Location);
   if (pressedTarget == CalendarTarget.None && HitsCard(e.Location)) {
    draggingCard = true;
    dragDownScreen = PointToScreen(e.Location);
    dragOrigLoc = dragTargetLocation = Location;
    Capture = true;
    Cursor = Cursors.SizeAll;
   }
   Wake();
  }

  protected override void OnMouseMove(MouseEventArgs e) {
   base.OnMouseMove(e);
   if (draggingCard && e.Button == MouseButtons.Left) {
    UpdateDragTarget(PointToScreen(e.Location));
    Wake();
    return;
   }
   Point previous = mouseClient;
   mouseClient = e.Location;
   int day;
   CalendarTarget target = TargetAt(e.Location, out day);
   bool changed = todos.MouseMove(e.Location) || hoveredDay != day || MonthCard.Contains(previous) != MonthCard.Contains(mouseClient) ||
    PrevMonth.Contains(previous) != PrevMonth.Contains(mouseClient) || NextMonth.Contains(previous) != NextMonth.Contains(mouseClient) ||
    TodayButton.Contains(previous) != TodayButton.Contains(mouseClient);
   hoveredDay = day;
   Cursor = target != CalendarTarget.None ? Cursors.Hand : Cursors.Default;
   if (changed) Wake();
  }

  void UpdateDragTarget(Point screen) {
   dragTargetLocation = new Point(dragOrigLoc.X + screen.X - dragDownScreen.X, dragOrigLoc.Y + screen.Y - dragDownScreen.Y);
  }

  void ApplyDragTarget() {
   Point target = ClampLocation(dragTargetLocation);
   if (Location == target) return;
   EnsureZOrder();
   Location = target;
   if (!cardsWhileDragging) Render();
  }

  void FinishDrag(Point? releaseScreen) {
   ApplyDragTarget();
   draggingCard = false;
   Capture = false;
   Cursor = Cursors.Default;
   if (Location != dragOrigLoc) app.SetHomePosition(Left, Top);
   mouseClient = releaseScreen.HasValue ? PointToClient(releaseScreen.Value) : new Point(-999, -999);
   TargetAt(mouseClient, out hoveredDay);
   Wake();
  }

  protected override void OnMouseCaptureChanged(EventArgs e) {
   base.OnMouseCaptureChanged(e);
   if (draggingCard && !Capture && !Disposing && !IsDisposed) FinishDrag(null);
  }

  protected override void OnMouseLeave(EventArgs e) {
   base.OnMouseLeave(e);
   if (draggingCard) return;
   mouseClient = new Point(-999, -999);
   hoveredDay = -1;
   monthWheelDelta = 0;
   pressedTarget = CalendarTarget.None;
   todos.MouseLeave();
   Cursor = Cursors.Default;
   Wake();
  }

  protected override void OnMouseWheel(MouseEventArgs e) {
   base.OnMouseWheel(e);
   if (!MonthCard.Contains(e.Location)) { monthWheelDelta = 0; return; }
   int unit = SystemInformation.MouseWheelScrollDelta;
   monthWheelDelta += e.Delta;
   int steps = monthWheelDelta / unit;
   monthWheelDelta %= unit;
   ChangeMonth(-steps);
  }

  protected override void OnMouseUp(MouseEventArgs e) {
   base.OnMouseUp(e);
   if (e.Button != MouseButtons.Left) return;
   CalendarTarget pressed = pressedTarget;
   pressedTarget = CalendarTarget.None;
   if (draggingCard) {
    Point release = PointToScreen(e.Location);
    UpdateDragTarget(release);
    FinishDrag(release);
    return;
   }
   Wake();
   if (pressed == CalendarTarget.Widget) {
    Action open = todos.MouseUp(e.Location, RectangleToScreen);
    if (open != null) BeginInvoke((Action)delegate { if (!IsDisposed) open(); });
    return;
   }
   int day;
   CalendarTarget target = TargetAt(e.Location, out day);
   if (target != pressed) return;
   if (target == CalendarTarget.PreviousMonth) { ChangeMonth(-1); return; }
   if (target == CalendarTarget.NextMonth) { ChangeMonth(1); return; }
   if (target == CalendarTarget.Today) { ChangeMonth(-monthOffset); return; }
   if (target == CalendarTarget.Day) {
    if (calendarMonth.AddDays(day - 1) != pressedDate) return;
    string dateKey = Reminders.Key(pressedDate);
    Rectangle beside = RectangleToScreen(MonthCard);
    RectangleF circle = DayCircle(calendarMonth, day);
    circle.Offset(paintedShift, 0);
    Point corner = PointToScreen(Point.Round(circle.Location));
    var dayScreen = new RectangleF(corner.X, corner.Y, circle.Width, circle.Height);
    BeginInvoke((Action)delegate { if (!IsDisposed) app.ShowDay(dateKey, beside, dayScreen); });
   }
  }

  protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); if (IsHandleCreated && !draggingCard) Render(); }

  protected override void Dispose(bool disposing) {
   if (disposing) {
    Wallpaper.Changed -= OnWallpaperChanged;
    pump.Dispose();
    timer.Dispose();
    surface.Dispose();
    if (wallpaperPixels != null) wallpaperPixels.Dispose();
    chevronFont.Dispose();
    todos.Dispose();
    blitAttributes.Dispose();
    ClearCardLayers();
    foreach (var label in dateLabels) if (label != null) label.Dispose();
    foreach (var c in new[] { clockPlate, clockCache, headerCache, gridCache, footerCache, todayLabel }) if (c != null) c.Dispose();
    if (ContextMenuStrip != null) ContextMenuStrip.Dispose();
   }
   base.Dispose(disposing);
  }
 }
}
