using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MacDesk.Core;

namespace MacDeskNative {
 // Offscreen checks use the real layout, drawing, hit testing and keyboard paths.
 public partial class FolderLayer {
  internal static DeskGroup DragFixture(string root, int count) {
   var group = new DeskGroup { id = "dragGroup", title = "排序" };
   for (int i = 0; i < count; i++) {
    var item = new DeskItem { id = "drag" + i, title = "排序测试 " + i, type = "app",
     target = System.IO.Path.Combine(root, "fixture-" + i + ".exe") };
    group.items.Add(item);
   }
   return group;
  }

  private sealed class DragProbe : FolderLayer {
   internal IDataObject Carried;
   internal DragProbe(AppController app, string id) : base(app, id) { }
   protected override DragDropEffects PerformItemDrag(Control source, IDataObject data) {
    Carried = data;
    return DragDropEffects.None;
   }
  }

  internal static void CheckDragBehavior(string root) {
   using (var app = new AppController(root, false)) {
    var group = DragFixture(root, 4);
    group.items[1].title = "隐藏应用";
    group.items.Insert(1, new DeskItem { id = "url", title = "网址", type = "url", target = "https://example.org/" });
    var other = new DeskGroup { id = "outside", title = "其他文件夹" };
    other.items.Add(new DeskItem { id = "foreign", title = "排序测试 外部", type = "app", target = System.IO.Path.Combine(root, "outside.exe") });
    app.Service.AddGroup(group);
    app.Service.AddGroup(other);
    var problems = new List<string>();
    using (var layer = new DragProbe(app, group.id)) {
     layer.Prepare(new Rectangle(0, 0, 1280, 800));
     int insert;
     layer.ComputeDropSlot(layer.CellIconCenter(4), out insert);
     if (insert != -1) problems.Add("dropping on + must append");
     layer.searchActive = true;
     layer.searchReveal.Snap(1);
     layer.ChangeQuery("排序测试");
     layer.LayoutContent(true);
     if (layer.filtered.Count != 4 || !layer.filtered[3].IsCrossGroup) throw new Exception("Invalid drag fixture");
     var foreignRect = layer.tiles[3].Target;
     Point from = layer.CellIconCenter(0), to = layer.CellIconCenter(3);
     layer.BeginLiveDrag(layer.tiles[0], from, to);
     if (layer.dragHoverInsertIndex != 2 || layer.tiles[3].Target != foreignRect)
      problems.Add("local reorder moves a result from another folder");
     layer.EndLiveDrag(to);
     var saved = new DeskService(root);
     var items = saved.GetGroup(group.id).items;
     if (String.Join(",", items.ConvertAll(item => item.id)) != "url,drag1,drag2,drag3,drag0" ||
      saved.GetGroup(other.id).items[0].id != "foreign") problems.Add("filtered drop did not save the last local slot");
     layer.LayoutContent(true);
     from = layer.CellIconCenter(0);
     layer.BeginLiveDrag(layer.tiles[0], from, layer.CellIconCenter(1));
     var before = app.Data;
     layer.HandleChar('x');
     if (layer.liveDrag == null || layer.searchQuery != "排序测试") problems.Add("typing interrupted drag");
     layer.HandleKey(Keys.Escape);
     if (layer.liveDrag != null || layer.searchQuery != "排序测试" || app.Data != before)
      problems.Add("Escape must cancel only the drag");
     layer.EndLiveDrag(null);
     layer.StartItemDrag(layer.tiles[3]);
     var data = layer.Carried;
     var target = layer.PointToScreen(layer.ToWindow(layer.CellIconCenter(1)));
     var drop = new DragEventArgs(data, 0, target.X, target.Y, DragDropEffects.Move, DragDropEffects.None);
     layer.DragOverContent(layer, drop);
     if (drop.Effect != DragDropEffects.Move || !layer.backgroundDrop || app.Data != before)
      problems.Add("cross-folder drag preview");
     layer.DropContent(layer, drop);
     saved = new DeskService(root);
     if (drop.Effect != DragDropEffects.Move || layer.backgroundDrop || saved.GetGroup(other.id).items.Count != 0 ||
         String.Join(",", saved.GetGroup(group.id).items.ConvertAll(item => item.id)) != "url,drag1,drag2,foreign,drag3,drag0")
      problems.Add("cross-folder search result was not inserted at the visible target");
     if (DropPayload.Read(app.Service, data, DragDropEffects.Move) != null) problems.Add("stale payload accepted");
     var files = new DataObject(DataFormats.FileDrop, new[] { root, System.IO.Path.Combine(root, "desktop.json") });
     var links = DropPayload.Read(app.Service, files, DragDropEffects.Move | DragDropEffects.Link);
     if (links == null || links.Paths.Length != 2 || links.Effect != DragDropEffects.Link ||
         DropPayload.Read(app.Service, files, DragDropEffects.Move | DragDropEffects.Copy) != null)
      problems.Add("file drop must only offer links");
     var url = new DataObject(DataFormats.UnicodeText, "https://example.org/");
     if (DropPayload.Read(app.Service, url, DragDropEffects.Copy) == null ||
         DropPayload.Read(app.Service, url, DragDropEffects.Move) != null ||
         DropPayload.Read(app.Service, new DataObject(DataFormats.UnicodeText, "file:///C:/test"), DragDropEffects.Link) != null)
      problems.Add("URL drop validation");
    }
    if (problems.Count > 0) throw new Exception("Drag checks: " + String.Join(", ", problems));
   }
   using (var app = new AppController(System.IO.Path.Combine(root, "scroll"), false)) {
    var group = DragFixture(root, 60);
    app.Service.AddGroup(group);
    using (var layer = new DragProbe(app, group.id)) {
     layer.Prepare(new Rectangle(0, 0, 1280, 800));
     layer.progress.Snap(1);
     var before = app.Data;
     Point from = layer.CellIconCenter(0);
     Point edge = new Point(from.X, layer.GridViewport().Bottom - 5);
     layer.BeginLiveDrag(layer.tiles[0], from, edge);
     int firstSlot = layer.dragHoverInsertIndex;
     for (int i = 0; i < 24; i++) {
      layer.Tick(1.0 / 60);
      if (Math.Abs(layer.liveDrag.Y.F - layer.scroll.F + Metrics.IconTop + IconPx / 2f - edge.Y) > 0.01)
       throw new Exception("Icon left the pointer while scrolling");
     }
     if (layer.scroll.F < CellH || layer.dragHoverInsertIndex <= firstSlot)
      throw new Exception("Stationary pointer must continue edge scrolling");
     layer.Capture = false;
     if (layer.liveDrag != null || app.Data != before) throw new Exception("Lost capture must cancel");
     layer.scroll.Snap(0);
     layer.LayoutContent(true);
     var url = new DataObject(DataFormats.UnicodeText, "https://example.org/");
     Point screen = layer.PointToScreen(layer.ToWindow(edge));
     var over = new DragEventArgs(url, 0, screen.X, screen.Y, DragDropEffects.Link, DragDropEffects.None);
     for (int i = 0; i < 50; i++) layer.DragOverContent(layer, over);
     if (layer.scroll.Target != 0) throw new Exception("Event count controls scroll speed");
     for (int i = 0; i < 24; i++) layer.Tick(1 / 60.0);
     if (layer.scroll.F < CellH) throw new Exception("OLE edge did not scroll");
     layer.ClearDropFeedback();
     double stop = layer.scroll.Target;
     layer.Tick(1 / 60.0);
     if (layer.scroll.Target != stop || app.Data != before) throw new Exception("Drag leave did not cancel");
     layer.scroll.Snap(0);
     layer.LayoutContent(true);
     layer.BeginLiveDrag(layer.tiles[0], from, from);
     bool active = true;
     for (int i = 0; i < 60 && active; i++) active = layer.Tick(1 / 60.0);
     if (active || layer.liveDrag == null) throw new Exception("Idle drag must let the frame pump sleep");
     Point within = new Point(from.X + 7, from.Y);
     layer.UpdateLiveDrag(within);
     if (!layer.renderRequested) throw new Exception("Pointer motion within the same slot must repaint");
     layer.Tick(1 / 60.0);
     if (layer.liveDrag.X.F + CellW / 2f != within.X) throw new Exception("Icon failed to follow within its cell");
     layer.UpdateLiveDrag(layer.CellIconCenter(1));
     if (layer.dragHoverInsertIndex != 1) throw new Exception("Idle drag did not resume");
     layer.EndLiveDrag(null);
    }
   }
  }

  internal Bench.Stat[] BenchDragTargets() {
   Prepare(new Rectangle(0, 0, 1280, 800));
   int step = 0, hits = 0;
   var hit = MacDeskNative.Bench.Time("2000 apps 100 drag hits", 100, delegate {
    for (int i = 0; i < 100; i++) {
     int index = (step++ * 37) % filtered.Count;
     scroll.Snap(index / gridColumns * (CellH + GapY));
     Point p = CellIconCenter(index);
     int model;
     if (LiveSlotAt(p, -1) == index && ComputeDropSlot(p, out model) == index && model == index) hits++;
    }
   });
   if (hits != 10000) throw new InvalidOperationException("Drag hit mismatch: " + hits);
   var same = MacDeskNative.Bench.Time("2000 apps unchanged drop", 10, delegate {
    app.Service.MoveItem(groupId, filtered[0].Item.id, groupId, 1);
   });
   scroll.Snap(0);
   progress.Snap(1);
   Render(); // measure steady-state motion separately from creating the panel and its glass
   var start = CellIconCenter(0);
   BeginLiveDrag(tiles[0], start, start);
   int frame = 0;
   var drag = MacDeskNative.Bench.Time("2000 apps drag frame", 120, delegate {
    UpdateLiveDrag(Lerp(start, CellIconCenter(14), (frame++ % 60) / 59f));
    if (!renderRequested) throw new InvalidOperationException("Missing drag frame");
    Tick(1 / 120.0);
   });
   EndLiveDrag(null);
   return new[] { hit, same, drag };
  }

  // ---- Self-test: the transition is structurally in step ---------------------------------
  // Returns null when all invariants hold, otherwise a description of the first violation.
  internal string CheckTransitionInvariants() {
   // 1) icons never leave the glass; 2) everything moves monotonically with p.
   TransitionFrame prev = null;
   for (int k = 0; k <= 200; k++) {
    TransitionFrame f = Geometry(k / 200.0);
    foreach (var it in f.Items) {
     RectangleF fr = RectangleF.Inflate(f.Frame, 0.51f, 0.51f);
     RectangleF visible = RectangleF.Intersect(it.Icon, f.GridClip);
     if (it.IconAlpha > 0.005f && visible.Width > 0 && visible.Height > 0 && !fr.Contains(visible)) return "visible icon outside the frame at p=" + (k / 200.0);
    }
    if (prev != null) {
     for (int i = 0; i < f.Items.Count; i++) {
      RectangleF a = prev.Items[i].Icon, b = f.Items[i].Icon, end = f.Items[i].FinalIcon;
      if (f.Items[i].FinalIcon.IsEmpty) continue;
      if (Math.Sign(Math.Round(b.X - a.X, 4)) * Math.Sign(Math.Round(end.X - a.X, 4)) < 0 || Math.Sign(Math.Round(b.Y - a.Y, 4)) * Math.Sign(Math.Round(end.Y - a.Y, 4)) < 0)
       return "icon moved away from its target at p=" + (k / 200.0);
     }
    }
    prev = f;
   }
   // 3) at p = 1 every icon is exactly where the open panel draws it (whole pixels).
   TransitionFrame done = Geometry(1);
   if (done.Frame != (RectangleF)SheetInWindow()) return "frame does not land on the sheet";
   foreach (var it in done.Items) if (!it.FinalIcon.IsEmpty && it.Icon != (RectangleF)it.FinalIcon) return "icon does not land on its cell: " + it.Icon + " vs " + it.FinalIcon;
   // 4) reversing half-way is continuous: the frame never jumps between frames at 240 Hz.
   var spring = new Spring(0, 0.34, 1.0) { Target = 1 };
   float maxStep = 0, lastX = Geometry(0).Frame.X;
   for (int n = 0; n < 240; n++) {
    if (n == 30) spring.Target = 0;
    spring.Step(1 / 240.0);
    float x = Geometry(spring.Value).Frame.X;
    maxStep = Math.Max(maxStep, Math.Abs(x - lastX));
    lastX = x;
   }
   float span = Math.Abs(SheetInWindow().X - (tileRect.IsEmpty ? SheetInWindow().X : tileRect.X));
   if (maxStep > Math.Max(2f, span * 0.12f)) return "frame jumps " + maxStep + " px in one frame when reversed";
   return null;
  }

  // Compare the last animated pixels to the real grid painters, including clipped rows.
  internal string CheckTransitionHandoffs(int expectedAppCount, string nonAppQuery) {
   if (filtered.Count != expectedAppCount || filtered.Exists(entry => entry.Item.type != "app"))
    return "folder grid includes non-app entries or drops apps";
   string problem = CompareTransitionHandoffs();
   if (problem != null) return problem;
   int scrollLimit = Math.Max(0, (int)(contentHeight - GridViewport().Height));
   if (scrollLimit == 0) return null;
   scroll.Snap(scrollLimit - 0.5);
   CaptureTransitionGrid();
   problem = CompareTransitionHandoffs();
   if (problem != null) return "after scrolling: " + problem;
   searchReveal.Snap(1);
   scroll.Snap(0);
   searchQuery = nonAppQuery;
   RefreshData();
   if (filtered.Count != 0) return "search shows non-app entries";
   searchQuery = group.items.Find(item => item.type == "app").target;
   RefreshData();
   if (filtered.Count != 1 || filtered[0].Item.type != "app") return "search does not show the matching app";
   LayoutContent(true);
   CaptureTransitionGrid();
   return CompareTransitionHandoffs();
  }

  private string CompareTransitionHandoffs() {
   double nearEnd = 0.24 / TransitionSpan();
   byte[] desktop = GridPixels(tileRect, g => DesktopFolderForm.DrawMiniGrid(g, group, tileRect, blitAttributes, blitMatrix));
   if (!SamePixels(desktop, GridPixels(tileRect, g => DrawTransitionItems(g, Geometry(nearEnd))))) return "transition does not match the desktop preview";
   byte[] panel = GridPixels(transitionGridClip, g => {
    g.TranslateTransform(origin.X, origin.Y);
    g.IntersectClip(GridClip());
    DrawGrid(g, false);
   });
   if (!SamePixels(panel, GridPixels(transitionGridClip, g => DrawTransitionItems(g, Geometry(1 - nearEnd))))) return "transition does not match the panel grid";
   return null;
  }

  private static byte[] GridPixels(Rectangle area, Action<Graphics> draw) {
   var format = System.Drawing.Imaging.PixelFormat.Format32bppPArgb;
   using (var bitmap = new Bitmap(area.Width, area.Height, format)) {
    using (var g = Graphics.FromImage(bitmap)) {
     Ui.PrepareQuality(g);
     g.TranslateTransform(-area.X, -area.Y);
     draw(g);
    }
    var data = bitmap.LockBits(new Rectangle(Point.Empty, area.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, format);
    try {
     var pixels = new byte[data.Stride * data.Height];
     Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
     return pixels;
    } finally { bitmap.UnlockBits(data); }
   }
  }

  private static bool SamePixels(byte[] a, byte[] b) {
   for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
   return true;
  }

  // Offscreen: open as if from a desktop folder at `tileScreen` (tests / bench).
  internal void PrepareTransitionForTest(Rectangle workArea, Rectangle tileScreen) {
   ResetTransientState();
   Prepare(workArea);
   tileRect = new Rectangle(tileScreen.X - work.X, tileScreen.Y - work.Y, tileScreen.Width, tileScreen.Height);
   EnsureSheetCache(); // as Open() does
   CaptureTransitionGrid();
   progress.Snap(0);
   progress.Target = 1;
  }
  internal double TransitionFrameMs(double p) {
   progress.Snap(p);
   if (p >= 1) titleReveal.Snap(1); // match StepTransition when the panel lands
   long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
   Render();
   double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
   string dir = Environment.GetEnvironmentVariable("MACDESK_BENCH_FRAMES");
   if (dir != null && Math.Abs(p * 120 - Math.Round(p * 120)) < 1e-6 && (int)Math.Round(p * 120) % 12 == 0 && !System.IO.File.Exists(System.IO.Path.Combine(dir, "open_" + ((int)Math.Round(p * 120)).ToString("000") + ".png")))
    surface.SaveSnapshot(System.IO.Path.Combine(dir, "open_" + ((int)Math.Round(p * 120)).ToString("000") + ".png"));
   return ms;
  }

  // Offscreen benchmark (MacDesk.exe --bench): wheel-scrolling the app picker, then a hover
  // sweep across the folder, using the real Tick/Render path.
  internal Bench.Stat[] Bench() {
   IntPtr h = Handle;
   const double dt = 1 / 240.0;
   string shots = Environment.GetEnvironmentVariable("MACDESK_BENCH_FRAMES");
   LayoutContent(true);
   Render();
   if (shots != null) surface.SaveSnapshot(System.IO.Path.Combine(shots, "panel.png"));
   EnterPickerMode();
   LayoutContent(true);
   Render();
   if (shots != null) {
    surface.SaveSnapshot(System.IO.Path.Combine(shots, "picker.png"));
    ChangeQuery("未安装的应用");
    Render();
    surface.SaveSnapshot(System.IO.Path.Combine(shots, "picker-empty.png"));
    ChangeQuery(@"C:\Applications\Long folder name\Project workspace\Tools\Custom utilities\Utilities for desktop\Editor.exe");
    Render();
    surface.SaveSnapshot(System.IO.Path.Combine(shots, "picker-path.png"));
    ChangeQuery("");
    LayoutContent(true);
   }
   Rectangle view = GridViewport();
   float max = Math.Max(0f, contentHeight - view.Height);
   int frame = 0;
   var scrollStat = MacDeskNative.Bench.Time("picker wheel scroll", 240, delegate {
    if (frame++ % 12 == 0) scroll.Target = Math.Min(max, scroll.Target + 96);
    Tick(dt);
   });
   ExitPickerMode();
   var list = tiles.ToArray();
   int k = 0;
   var hoverStat = MacDeskNative.Bench.Time("panel hover sweep", list.Length * 16, delegate {
    hoveredTile = list[(k++ / 16) % list.Length];
    Tick(dt);
   });
   hoveredTile = null;
   // Live reorder: pick up icon #1, carry it onto cell #3, hold, then onto cell #6, hold, drop.
   // With MACDESK_BENCH_FRAMES=<dir> every 8th frame is saved as a PNG for visual review.
   var stats = new List<Bench.Stat> { scrollStat, hoverStat };
   string frameDir = Environment.GetEnvironmentVariable("MACDESK_BENCH_FRAMES");
   for (int i = 0; i < 40; i++) Tick(dt);
   TileView first = tiles.Find(t => t.Entry != null);
   int movableCount = tiles.FindAll(t => !t.IsPlus).Count;
   if (first != null && movableCount >= 6) {
    string firstId = first.Entry.Item.id;
    Point start = CellIconCenter(0);
    BeginLiveDrag(first, start, start);
    var path = new List<Point>();
    Point a = CellIconCenter(2), b = CellIconCenter(5);
    for (int i = 1; i <= 40; i++) path.Add(Lerp(start, a, i / 40f));
    for (int i = 0; i < 50; i++) path.Add(a);
    for (int i = 1; i <= 40; i++) path.Add(Lerp(a, b, i / 40f));
    for (int i = 0; i < 50; i++) path.Add(b);
    int n = 0;
    stats.Add(MacDeskNative.Bench.Time("panel live reorder drag", path.Count, delegate {
     UpdateLiveDrag(path[n]);
     Tick(dt);
     if (frameDir != null && n % 8 == 0) surface.SaveSnapshot(System.IO.Path.Combine(frameDir, "drag_" + n.ToString("000") + ".png"));
     n++;
    }));
    EndLiveDrag(b);
    for (int i = 0; i < 90; i++) { Tick(dt); if (frameDir != null && i % 15 == 0) surface.SaveSnapshot(System.IO.Path.Combine(frameDir, "drop_" + i.ToString("000") + ".png")); }
    int now = filtered.FindIndex(entry => entry.Item.id == firstId);
    if (now != 5) throw new InvalidOperationException("Panel reorder #1 -> slot 6 failed. Index: " + now);
    var result = new Bench.Stat("panel reorder: #1 -> slot 6 OK");
    result.Add(0);
    stats.Add(result);
   }
   int key = 0;
   stats.Add(MacDeskNative.Bench.Time("folder type-to-search", 64, delegate {
    int index = key++ % 4;
    if (index == 3) HandleKey(Keys.Escape);
    else HandleChar("app"[index]);
    Tick(dt);
   }));
   return stats.ToArray();
  }

  internal string CheckPickerWindow() {
   Prepare(new Rectangle(0, 0, 1280, 800));
   CoreTests.SeedPicker(app.Catalog, app.Service.Root, 3001);
   EnterPickerMode();
   Rectangle view = GridViewport();
   int limit = ((view.Height + CellH + GapY - 1) / (CellH + GapY) + 3) * gridColumns;
   if (filtered.Count != 3001 || tiles.Count > limit) return "picker created offscreen rows";
   foreach (float offset in new[] { 0f, 121.5f, 122f, 18937.75f, contentHeight - view.Height }) {
    scroll.Snap(offset);
    LayoutPicker(view, false, false);
    if (tiles.Count > limit) return "picker grew while scrolling";
    for (int i = 0; i < filtered.Count; i++) {
     Point p = CellIconCenter(i);
     if (!view.Contains(p)) continue;
     var hit = HitTile(p);
     if (hit == null || hit.SlotIndex != i || hit.Entry != filtered[i]) return "wrong app at slot " + i;
    }
   }
   if (tiles[tiles.Count - 1].SlotIndex != 3000) return "last partial row is missing";
   int modelIndex;
   if (ComputeDropSlot(view.Location, out modelIndex) != -1 || modelIndex != -1) return "picker drop used catalog order";
   foreach (char c in "工具 2999") HandleChar(c);
   if (filtered.Count != 1 || filtered[0].Index != 2999 || scroll.Value != 0 || selectedId != filtered[0].Item.id)
    return "search from bottom did not show the matching app";
   foreach (char c in "\U0001F680") HandleChar(c);
   if (filtered.Count != 0 || tiles.Count != 0) return "unexpected emoji match";
   HandleKey(Keys.Back);
   if (searchQuery != "工具 2999" || filtered.Count != 1) return "backspace split a character";
   HandleKey(Keys.Escape);
   if (filtered.Count != 3001 || selectedId != null || scroll.Target != 0) return "clear did not restore catalog";
   ChangeQuery("工具 123");
   Render();
   if (toolbarQuery != searchQuery) return "toolbar did not redraw after typing";
   var clear = ClearSearchRect();
   var point = ToWindow(new Point(clear.Left + clear.Width / 2, clear.Top + clear.Height / 2));
   var click = new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0);
   OnMouseDown(click);
   OnMouseUp(click);
   Render();
   if (searchQuery != "" || toolbarQuery != "" || filtered.Count != 3001 || !pickerMode) return "clear button did not reset the picker";
   for (int i = 0; i < 16; i++) HandleKey(Keys.Down);
   int slot = 15 * gridColumns;
   for (int i = 0; i < 60; i++) Tick(1 / 60.0);
   TileView selected = HitTile(CellIconCenter(slot));
   if (selected == null || selected.Entry.Item.id != selectedId || selected.SlotIndex != slot)
    return "keyboard selection outside initial viewport did not scroll into view";
   CoreTests.SeedPicker(app.Catalog, app.Service.Root, 2);
   UpdateAppCatalog();
   if (tiles.Count != 2 || scroll.Value != 0 || filtered.Count != 2) return "catalog shrink left stale rows";
   ExitPickerMode();
   if (!tiles.Exists(t => t.IsPlus)) return "missing add button after leaving picker";
   return null;
  }

  // Deterministic catalog and cached icons isolate scrolling from Shell extraction.
  internal Bench.Stat[] BenchLargePicker() {
   Prepare(new Rectangle(0, 0, 1280, 800));
   // A shared path keeps "2" and "29" broad on every machine, independent of temp GUIDs.
   CoreTests.SeedPicker(app.Catalog, System.IO.Path.Combine(app.Service.Root, "Picker29"), 3000);
   for (int i = 0; i < 128; i++) {
    var image = new Bitmap(IconPx, IconPx, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
    using (var g = Graphics.FromImage(image)) g.Clear(Color.SteelBlue);
    StoreIcon(new IconKey(app.Catalog.Items[i]), image);
   }
   EnterPickerMode();
   int frame = 0;
   var wheel = MacDeskNative.Bench.Time("3000 apps scroll + render", 240, delegate {
    if (frame++ % 20 == 0) scroll.Target += 96;
    Tick(1 / 240.0);
   });
   int key = 0;
   var search = MacDeskNative.Bench.Time("3000 apps filter + layout", 120, delegate {
    int index = key++ % 4;
    if (index == 3) HandleKey(Keys.Escape);
    else HandleChar("29X"[index]);
   });
   return new[] { wheel, search };
  }

  private Point CellIconCenter(int slot) {
   Rectangle view = GridViewport();
   float left = FolderLayout.GridLeft(view, gridColumns);
   return new Point((int)(left + (slot % gridColumns) * (CellW + GapX) + CellW / 2f), (int)(view.Y + (slot / gridColumns) * (CellH + GapY) - (float)scroll.Value + 8 + IconPx / 2f));
  }
  private static Point Lerp(Point a, Point b, float t) { return new Point((int)Math.Round(a.X + (b.X - a.X) * t), (int)Math.Round(a.Y + (b.Y - a.Y) * t)); }

  // Renders every icon/label this folder (and optionally the app picker) will need, so the
  // first scroll or open never pays for icon extraction or text layout mid-animation.
  internal void WarmCaches(bool includePicker) {
   if (group != null) foreach (DeskItem item in group.items) {
    if (item.type != "app") continue;
    CachedIcon(item);
    CachedLabel(item.title, null, 1f);
   }
   CachedLabel("添加", null, 0.85f);
   if (includePicker) {
    app.Catalog.LoadForBenchmark();
    foreach (DeskItem item in app.Catalog.Items) { CachedIcon(item); CachedLabel(item.title, null, 1f); }
   }
  }
 }
}
