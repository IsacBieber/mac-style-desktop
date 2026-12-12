using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace MacDeskNative {
 // Pre-rendered single-line labels for the day card and the reminders widget: each (text, font,
 // color, width) is rendered once and then only blitted. Drawn as hinted (grid-fitted) text,
 // not as filled outlines: at 12-17 px unhinted CJK outlines land between pixels and look
 // smeared, the hinted glyphs snap their strokes to whole pixels.
 internal sealed class TextSprites : IDisposable {
  struct Key : IEquatable<Key> {
   internal string Text, Family;
   internal FontStyle Style;
   internal float Pixels, Weight;
   internal int Argb, Width;

   public bool Equals(Key other) {
    return Style == other.Style && Pixels == other.Pixels && Weight == other.Weight &&
     Argb == other.Argb && Width == other.Width && Text == other.Text && Family == other.Family;
   }
   public override bool Equals(object obj) { return obj is Key && Equals((Key)obj); }
   public override int GetHashCode() {
    unchecked {
     int hash = Text.GetHashCode() * 397 ^ Family.GetHashCode();
     hash = (hash * 397 ^ (int)Style) * 397 ^ Pixels.GetHashCode();
     hash = (hash * 397 ^ Argb) * 397 ^ Weight.GetHashCode();
     return hash * 397 ^ Width;
    }
   }
  }

  readonly BitmapCache<Key> cache = new BitmapCache<Key>(Capacity);
  readonly ImageAttributes attributes = new ImageAttributes();
  readonly ColorMatrix matrix = new ColorMatrix();
  const int Capacity = 256;

  /// A bitmap of `text` (ellipsis beyond maxWidth), `Height` = line box; draw with Ui.Blit at
  /// (x, centerY - Height / 2).
  public Bitmap Get(string text, string family, FontStyle style, float px, Color color, float weight, int maxWidth) {
   if (String.IsNullOrEmpty(text) || maxWidth < 4) return null;
   var key = new Key { Text = text, Family = family, Style = style, Pixels = px, Argb = color.ToArgb(), Weight = weight, Width = maxWidth };
   Bitmap bmp;
   if (cache.TryGet(key, out bmp)) return bmp;
   int h = (int)Math.Ceiling(px * 1.55f) + 2;
   using (var font = new Font(TextStyle.Family(family), px, style, GraphicsUnit.Pixel))
   using (var f = Typographic()) {
    if (measure == null) {
     sample = new Bitmap(1, 1);
     measure = Graphics.FromImage(sample);
     measure.TextRenderingHint = Hint;
    }
    // Hinted advances are rounded to whole pixels: measure with the same hint that draws.
    int w = Math.Min(maxWidth, (int)Math.Ceiling(measure.MeasureString(text, font, PointF.Empty, f).Width) + 2);
    bmp = new Bitmap(Math.Max(1, w + 2), h, PixelFormat.Format32bppPArgb);
    using (var g = Graphics.FromImage(bmp))
    using (var ink = new SolidBrush(color)) {
     g.Clear(Color.Transparent);
     g.TextRenderingHint = Hint;
     g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.None;
     g.DrawString(text, font, ink, new RectangleF(1, 0, w + 1, h), f);
    }
   }
   cache.Add(key, bmp);
   return bmp;
  }

  const System.Drawing.Text.TextRenderingHint Hint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
  Bitmap sample;
  Graphics measure;

  // Measured and laid out the same way (no GDI+ side padding), so a label is never cut short.
  static StringFormat Typographic() {
   var f = (StringFormat)StringFormat.GenericTypographic.Clone();
   f.FormatFlags |= StringFormatFlags.NoWrap;
   f.Trimming = StringTrimming.EllipsisCharacter;
   f.LineAlignment = StringAlignment.Center;
   return f;
  }

  /// Draws `text` left-aligned at x, vertically centred on centerY; returns the drawn width.
  public int Draw(Graphics g, string text, string family, FontStyle style, float px, Color color, float weight, float x, float centerY, int maxWidth) {
   return Draw(g, text, family, style, px, color, weight, x, centerY, maxWidth, 1f);
  }

  /// Same, faded by `alpha` (the sprite itself is shared across alphas).
  public int Draw(Graphics g, string text, string family, FontStyle style, float px, Color color, float weight, float x, float centerY, int maxWidth, float alpha) {
   Bitmap bmp = Get(text, family, style, px, color, weight, maxWidth);
   if (bmp == null) return 0;
   Ui.Blit(g, bmp, (int)Math.Round(x) - 1, (int)Math.Round(centerY - bmp.Height / 2f), alpha, attributes, matrix);
   return bmp.Width - 2;
  }

  // Right-aligned reminder status, including the gap reserved beside the title.
  public int DrawTrailing(Graphics g, string text, float px, Color color, int right, float centerY, int maxWidth, float alpha) {
   Bitmap bmp = Get(text, Ui.Cjk, FontStyle.Regular, px, color, 0.15f, maxWidth);
   if (bmp == null) return 0;
   Ui.Blit(g, bmp, right - bmp.Width + 2, (int)Math.Round(centerY - bmp.Height / 2f), alpha, attributes, matrix);
   return bmp.Width + 8;
  }

  public void Clear() { cache.Clear(); }

  public void Dispose() {
   Clear();
   if (measure != null) { measure.Dispose(); measure = null; }
   if (sample != null) { sample.Dispose(); sample = null; }
   attributes.Dispose();
  }
 }
}
