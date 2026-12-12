using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace MacDeskNative {
 // Shared bits of the reminders UI (widget and day sheet): date keys and wording in Beijing
 // time, and the round check that fills when a reminder is done.
 internal static class Reminders {
  static readonly string[] WeekNames = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };

  public static string Key(DateTime day) { return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
  public static DateTime Parse(string key) { return DateTime.ParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture); }
  public static DateTime Today() { return HomeForm.BeijingFromUtc(DateTime.UtcNow).Date; }
  public static string TodayKey() { return Key(Today()); }
  public static string AddDays(string key, int days) { return Key(Parse(key).AddDays(days)); }
  public static string Weekday(DateTime day) { return WeekNames[(int)day.DayOfWeek]; }
  public static string MonthDay(DateTime day) { return day.Month + "月" + day.Day + "日"; }

  /// "今天", "昨天", "前天", "明天", "11月20日" (or "2025年11月20日" in another year).
  public static string RelativeDay(string key, string todayKey) {
   if (String.IsNullOrEmpty(key)) return "";
   DateTime day = Parse(key), today = Parse(todayKey);
   int delta = (int)(day - today).TotalDays;
   if (delta == 0) return "今天";
   if (delta == -1) return "昨天";
   if (delta == -2) return "前天";
   if (delta == 1) return "明天";
   return day.Year == today.Year ? MonthDay(day) : day.Year + "年" + MonthDay(day);
  }

  // One set of drawing resources per view. Use the same pixels for animated,
  // hovered and settled rows without creating pens for each visible reminder.
  internal sealed class CheckPainter : IDisposable {
   readonly Pen outline = new Pen(Theme.TertiaryLabel, 1.6f);
   readonly SolidBrush disc = new SolidBrush(Theme.Blue);
   readonly Pen stroke = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
   readonly PointF[] points = new PointF[3];

   internal void Draw(Graphics g, PointF center, float diameter, float progress, Color ring, float alpha) {
    if (alpha <= 0.01f) return;
    float r = diameter / 2f;
    float fill = Math.Max(0f, Math.Min(1.12f, progress));
    if (fill < 0.98f) {
     var color = Ui.WithAlpha(ring, alpha * (1 - fill));
     if (outline.Color != color) outline.Color = color;
     g.DrawEllipse(outline, center.X - r + 0.8f, center.Y - r + 0.8f, diameter - 1.6f, diameter - 1.6f);
    }
    if (fill <= 0.01f) return;
    float d = diameter * fill;
    Color blue = Ui.WithAlpha(Theme.Blue, alpha);
    if (disc.Color != blue) disc.Color = blue;
    g.FillEllipse(disc, center.X - d / 2f, center.Y - d / 2f, d, d);
    float tick = Math.Max(0f, Math.Min(1f, (progress - 0.35f) / 0.5f));
    if (tick <= 0.01f) return;
    points[0] = new PointF(center.X - r * 0.42f, center.Y + r * 0.02f);
    points[1] = new PointF(center.X - r * 0.1f, center.Y + r * 0.34f);
    points[2] = new PointF(center.X + r * 0.45f, center.Y - r * 0.3f);
    Color white = Ui.WithAlpha(Color.White, alpha * tick);
    if (stroke.Color != white) stroke.Color = white;
    g.DrawLines(stroke, points);
   }

   public void Dispose() { outline.Dispose(); stroke.Dispose(); disc.Dispose(); }
  }

  /// The "add" glyph: a filled blue disc with a white plus.
  public static void DrawPlusDisc(Graphics g, PointF center, float diameter, float alpha) {
   using (var b = new SolidBrush(Ui.WithAlpha(Theme.Blue, alpha))) g.FillEllipse(b, center.X - diameter / 2f, center.Y - diameter / 2f, diameter, diameter);
   float arm = diameter * 0.26f;
   using (var pen = new Pen(Ui.WithAlpha(Color.White, alpha), 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) {
    g.DrawLine(pen, center.X - arm, center.Y, center.X + arm, center.Y);
    g.DrawLine(pen, center.X, center.Y - arm, center.X, center.Y + arm);
   }
  }
 }
}
