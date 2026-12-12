using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using MacDesk.Core;

namespace MacDeskNative {
 public partial class HomeForm {
  // Offscreen benchmark: hover across calendar days, flip months, then drag the widgets.
  internal Bench.Stat[] Bench() {
   IntPtr h = Handle;
   string dir = Environment.GetEnvironmentVariable("MACDESK_BENCH_FRAMES");
   Render();
   if (dir != null) surface.SaveSnapshot(System.IO.Path.Combine(dir, "home.png"));
   mouseClient = new Point(MonthCard.X + 60, MonthCard.Y + 120);
   int k = 0;
   var hover = MacDeskNative.Bench.Time("calendar day hover", 20 * 12, delegate {
    hoveredDay = 1 + (k++ / 12);
    Tick(1 / 240.0);
   });
   hoveredDay = -1;
   k = 0;
   var flip = MacDeskNative.Bench.Time("calendar month slide", 6 * 60, delegate {
    if (k++ % 60 == 0) ChangeMonth(1);
    Tick(1 / 240.0);
   });
   var first = new Bench.Stat("month first frame");
   var resized = new Bench.Stat("month first + resize");
   var following = new Bench.Stat("month following frame");
   for (int i = 0; i < 48; i++) {
    int oldHeight = Height;
    long stamp = System.Diagnostics.Stopwatch.GetTimestamp();
    ChangeMonth(i < 24 ? 1 : -1);
    Tick(1 / 240.0);
    long after = System.Diagnostics.Stopwatch.GetTimestamp();
    (Height == oldHeight ? first : resized).Add((after - stamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
    Tick(1 / 240.0);
    following.Add((System.Diagnostics.Stopwatch.GetTimestamp() - after) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
   }
   monthSlide.Snap(0);
   Render();
   if (dir != null) surface.SaveSnapshot(System.IO.Path.Combine(dir, "calendar-settled.png"));
   todos.Refresh(false);
   k = 0;
   var widget = MacDeskNative.Bench.Time("reminders widget hover", 240, delegate {
    RectangleF r = todos.RowRect((k++ / 12) % Math.Max(1, todos.VisibleRows));
    var at = Point.Round(new PointF(r.X + 150, r.Y + r.Height / 2));
    frameRequested |= todos.MouseMove(at);
    mouseClient = at;
    Tick(1 / 240.0);
   });
   todos.MouseLeave();
   if (dir != null) { Render(); surface.SaveSnapshot(System.IO.Path.Combine(dir, "home-widgets.png")); }
   var uncached = MacDeskNative.Bench.Time("month new card layer", 12, delegate {
    ClearCardLayers();
    ChangeMonth(1);
    Tick(1 / 240.0);
   });
   var drag = BenchDrag();
   pump.Stop();
   return new[] { hover, flip, first, resized, following, uncached, widget, drag };
  }

  private Bench.Stat BenchDrag() {
   Point original = Location;
   dragOrigLoc = dragTargetLocation = original;
   dragDownScreen = PointToScreen(new Point(12, 22));
   draggingCard = true;
   try {
    int sample = 0;
    return MacDeskNative.Bench.Time("clock and calendar drag", 240, delegate {
     for (int i = 0; i < 4; i++) {
      int index = sample++;
      Point client = PointToClient(new Point(dragDownScreen.X + index % 340, dragDownScreen.Y + (index % 128) / 2));
      OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, client.X, client.Y, 0));
     }
     Tick(1 / 240.0);
    });
   } finally {
    Location = original;
    draggingCard = false;
   }
  }

  internal static void CheckWidgetInput(string root) {
   string today = Reminders.TodayKey();
   CoreTests.SeedFullDay(root, today, 3);
   using (var app = new AppController(root, false, false, queueReminderWrites: true)) {
    var home = app.Home;
    var widget = home.todos;
    app.Service.SetTodoDue("todo0", Reminders.AddDays(today, -1));
    home.RefreshData();
    var first = new Point(widget.CheckColumnRight - 6, (int)widget.RowRect(0).Y + 16);
    var second = new Point(first.X, (int)widget.RowRect(1).Y + 16);
    var label = new Point(first.X + 70, first.Y);
    var plus = new Point(widget.PlusBounds.X + 10, widget.PlusBounds.Y + 10);
    Func<Rectangle, Rectangle> screen = r => r;
    widget.MouseDown(first);
    if (widget.MouseUp(label, screen) != null) throw new Exception("Checkbox press opened an agenda.");
    widget.MouseDown(plus);
    widget.MouseUp(first, screen);
    widget.MouseDown(first);
    widget.MouseUp(second, screen);
    widget.MouseDown(first);
    widget.MouseLeave();
    widget.MouseUp(first, screen);
    if (app.HasPendingTicks) throw new Exception("Widget release switched controls or reminders.");
    widget.MouseDown(plus);
    if (widget.MouseUp(plus, screen) == null || widget.MouseUp(plus, screen) != null)
     throw new Exception("Widget plus must open exactly once per press.");
    widget.MouseDown(first);
    app.Service.SetTodoDue("todo0", Reminders.AddDays(today, 1));
    widget.Refresh(false);
    widget.MouseUp(first, screen);
    if (app.HasPendingTicks) throw new Exception("A reordered widget ticked a different reminder.");

    app.Service.SetTodoDue("todo0", Reminders.AddDays(today, -1));
    widget.Refresh(false);
    int opaque = TrailingInk(widget);
    var click = new MouseEventArgs(MouseButtons.Left, 1, first.X, first.Y, 0);
    home.OnMouseDown(click);
    app.Service.RenameTodo("todo0", "同一条提醒的新标题");
    widget.Refresh(false);
    home.OnMouseUp(click);
    if (!app.IsTodoDone(app.Data.todos[0]) || widget.OpenCount != 2)
     throw new Exception("A fresh snapshot broke a valid widget click.");
    bool waiting;
    for (int i = 0; i < 60; i++) widget.Step(1 / 60.0, out waiting);
    int faded = TrailingInk(widget);
    if (faded == 0 || faded >= opaque / 2) throw new Exception("Overdue label did not fade with its title.");
    app.Quit();
   }
  }

  static int TrailingInk(TodoWidget widget) {
   Rectangle card = widget.Bounds;
   using (var image = new Bitmap(card.Width, card.Height)) {
    using (var g = Graphics.FromImage(image)) {
     g.TranslateTransform(-card.X, -card.Y);
     widget.Draw(g);
    }
    int ink = 0;
    var row = widget.RowRect(0);
    for (int y = (int)row.Top - card.Top; y < row.Bottom - card.Top; y++)
     for (int x = card.Width - 80; x < card.Width; x++) ink += image.GetPixel(x, y).A;
    return ink;
   }
  }

  internal static void CheckCalendarInput(string root) {
   using (var app = new AppController(root, false, false, queueReminderWrites: true)) {
    var home = app.Home;
    IntPtr window = home.Handle;
    var problems = new List<string>();
    var month = home.calendarMonth;
    int days = DateTime.DaysInMonth(month.Year, month.Month);
    foreach (int shift in new[] { -60, -33, 0, 33, 60 }) {
     home.monthSlide.Snap(shift / 60.0);
     home.Render();
     for (int day = 1; day <= days; day++) {
      var bounds = DayCircle(month, day);
      var center = new Point((int)bounds.X + 15 + shift, (int)bounds.Y + 15);
      int actual;
      var target = home.TargetAt(center, out actual);
      Rectangle card = home.MonthCard;
      bool visible = center.X >= card.Left + 6 && center.X < card.Right - 6;
      if (visible ? target != CalendarTarget.Day || actual != day : target == CalendarTarget.Day) {
       problems.Add("drawn day hit at offset " + shift);
       break;
      }
     }
    }
    var at = new Point(GridLeft + 3 * CellW, GridTop + 60);
    home.OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, at.X, at.Y, -30));
    if (home.monthOffset != 0) problems.Add("partial wheel step");
    home.OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, at.X, at.Y, -90));
    if (home.monthOffset != 1) problems.Add("accumulated wheel step");
    home.OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, at.X, at.Y, 240));
    if (home.monthOffset != -1) problems.Add("multiple wheel steps");
    if (problems.Count > 0) throw new Exception("Calendar input: " + String.Join(", ", problems));
    home.CheckCalendarData();
    CheckGlassPixels();
   }
  }

  void CheckCalendarData() {
   ChangeMonth(Int32.MaxValue);
   if (DisplayedMonth(Reminders.Today()) != new DateTime(9999, 12, 1)) throw new Exception("Upper calendar bound");
   ChangeMonth(Int32.MinValue);
   if (DisplayedMonth(Reminders.Today()) != DateTime.MinValue) throw new Exception("Lower calendar bound");
   monthOffset = 0;
   monthSlide.Snap(0);
   var now = Reminders.Today();
   var months = new[] { new DateTime(2026, 2, 1), new DateTime(2026, 11, 1), new DateTime(2026, 5, 1) };
   var origin = new Point(15, 22);
   using (var source = new Bitmap(48, 48))
   using (var bg = Graphics.FromImage(source))
   using (var buffer = new Bitmap(WidgetWidth, MaxWidgetHeight))
   using (var g = Graphics.FromImage(buffer)) {
    var area = new Rectangle(origin, buffer.Size);
    bg.Clear(Color.DarkBlue);
    using (var blue = Backdrop.FromImage(source, area)) {
     foreach (var month in months) {
      UpdateCalendarLayout(month);
      DrawCardsAt(g, blue, origin);
      int height = Height;
      app.Service.SetNote(Reminders.Key(month), "本月备注");
      UpdateCalendarLayout(month);
      DrawCardsAt(g, blue, origin);
      if (Height != height + NoteHeight || DaySummary(1) != "本月备注") throw new Exception("Marked month layout");
     }
     if (cardLayers.Count != 6) throw new Exception("Missing calendar layout variant");
     var last = cardLayers[Size];
     DrawCardsAt(g, blue, origin);
     if (last != cardLayers[Size]) throw new Exception("Static card layer was rebuilt");
     origin.Offset(10, 13);
     DrawCardsAt(g, blue, origin);
     if (cardLayers.Count != 1 || cardLayers[Size] == last) throw new Exception("Stale glass after move");
     Color before = buffer.GetPixel(60, 60);
     bg.Clear(Color.DarkRed);
     using (var red = Backdrop.FromImage(source, area)) {
      DrawCardsAt(g, red, origin);
      if (buffer.GetPixel(60, 60) == before || cardLayers.Count != 1) throw new Exception("Stale glass after wallpaper switch");
     }
    }
   }
   var leap = new DateTime(2028, 2, 1);
   var todo = app.Service.AddTodo("月底", "2028-02-29");
   UpdateCalendarLayout(leap);
   if (DaySummary(29) != "1 项待办" || calendarSummary.MarkedDays != 1u << 29) throw new Exception("Leap day marker");
   app.ToggleTodoSoon(todo.id, true);
   UpdateCalendarLayout(leap);
   if (calendarSummary.MarkedDays != 0 || DaySummary(29) != null || app.Service.FindTodo(todo.id).done)
    throw new Exception("Calendar did not reflect pending completion");
   app.ToggleTodoSoon(todo.id, false);
   UpdateCalendarLayout(leap);
   if (DaySummary(29) != "1 项待办") throw new Exception("Calendar did not reflect pending undo");
   UpdateCalendarLayout(DisplayedMonth(now));
  }

  static void CheckGlassPixels() {
   var format = System.Drawing.Imaging.PixelFormat.Format32bppPArgb;
   var source = new Point(7, 9);
   var rect = new Rectangle(12, 14, 136, 112);
   using (var texture = new Bitmap(160, 142, format))
   using (var reference = new Bitmap(160, 142, format))
   using (var result = new Bitmap(160, 142, format)) {
    using (var g = Graphics.FromImage(texture))
    using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(Point.Empty, texture.Size),
     Color.FromArgb(170, 0, 22, 60), Color.FromArgb(230, 230, 160, 50), 45f)) g.FillRectangle(b, 0, 0, texture.Width, texture.Height);
    using (var g = Graphics.FromImage(reference))
    using (var brush = new TextureBrush(texture, System.Drawing.Drawing2D.WrapMode.Clamp))
    using (var path = Ui.Squircle(rect, CardRadius)) {
     Ui.PrepareQuality(g);
     brush.TranslateTransform(rect.X - source.X, rect.Y - source.Y);
     g.FillPath(brush, path);
    }
    using (var g = Graphics.FromImage(result)) {
     Ui.PrepareQuality(g);
     Material.FillAligned(g, rect, CardRadius, texture, source);
    }
    for (int y = 0; y < result.Height; y++) for (int x = 0; x < result.Width; x++)
     if (result.GetPixel(x, y) != reference.GetPixel(x, y)) throw new Exception("Glass seam at " + x + "," + y);
   }
  }
 }
}
