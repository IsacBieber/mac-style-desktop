using System;
using System.Drawing;
using System.Windows.Forms;

namespace MacDeskNative {
 public partial class FolderLayer {
  private bool draggingItem;
  private int dragSourceTileIndex = -1, dragHoverInsertIndex = -1;

  // --- Live reorder: the icon is picked up and follows the pointer; neighbours slide aside ---

  private TileView liveDrag;
  private float liveX, liveY;
  private PointF liveGrab;
  private Point livePointer;
  private Point? dropPointer;

  private void BeginLiveDrag(TileView tile, Point down, Point now) {
   liveDrag = tile;
   draggingItem = true;
   dragSourceTileIndex = tile.SlotIndex;
   dragHoverInsertIndex = tile.SlotIndex;
   liveGrab = new PointF(down.X - tile.X.F, down.Y - (tile.Y.F - (float)scroll.Value));
   hoveredTile = null;
   Capture = true;
   Cursor = Cursors.SizeAll;
   UpdateLiveDrag(now);
  }

  private void UpdateLiveDrag(Point p) {
   TileView tile = liveDrag;
   if (tile == null) return;
   // Carried out of the folder: hand over to a system drag so it can land on another folder.
   Rectangle inside = new Rectangle(-24, TitleBand - 24, PanelSize.Width + 48, PanelSize.Height - TitleBand + 48);
   if (!inside.Contains(p)) {
    EndLiveDrag(null);
    StartItemDrag(tile);
    return;
   }
   livePointer = p;
   PositionLiveDrag();
   WakeAnimation();
  }

  // Advance on animation ticks, even if the pointer stays still near the edge.
  private void AutoScrollDrag(Point pointer, double dt) {
   Rectangle view = GridViewport();
   if (liveDrag == null && !view.Contains(pointer)) return;
   double edge = pointer.Y < view.Top + 30 ? pointer.Y - view.Top - 30 :
    Math.Max(0, pointer.Y - view.Bottom + 30);
   if (edge == 0) return;
   double delta = Math.Max(-30, Math.Min(30, edge)) * 20 * Math.Min(dt, 0.05);
   scroll.Target = Math.Max(0, Math.Min(Math.Max(0, contentHeight - view.Height), scroll.Target + delta));
  }

  private void PositionLiveDrag() {
   liveX = livePointer.X - liveGrab.X;
   liveY = livePointer.Y - liveGrab.Y + scroll.F;
   var center = new PointF(liveX + CellW / 2f, liveY - scroll.F + Metrics.IconTop + IconPx / 2f);
   int slot = LiveSlotAt(center, dragHoverInsertIndex);
   if (slot >= 0 && slot != dragHoverInsertIndex) {
    dragHoverInsertIndex = slot;
    LayoutContent(false); // neighbours get new spring targets and glide into place
   }
  }

  // drop == null cancels (no change); otherwise commits the order shown on screen.
  private void EndLiveDrag(Point? drop) {
   TileView tile = liveDrag;
   if (tile == null) return;
   // Commit exactly the arrangement on screen (the gap the user sees), not a re-hit-test.
   int slot = dragHoverInsertIndex;
   int modelInsert = ModelInsertForSlot(slot);
   bool commit = drop.HasValue && slot >= 0 && slot != dragSourceTileIndex && modelInsert >= 0 && tile.Entry != null;
   string itemId = tile.Entry != null ? tile.Entry.Item.id : null;
   liveDrag = null;
   draggingItem = false;
   dragSourceTileIndex = -1;
   dragHoverInsertIndex = -1;
   Capture = false;
   Cursor = Cursors.Default;
   if (commit && app.TryMoveItem(groupId, itemId, groupId, modelInsert)) RefreshData(); // tiles keep their springs and fly to the new order
   else LayoutContent(false); // springs carry the icon back to its slot
   WakeAnimation();
  }

  protected override void OnMouseCaptureChanged(EventArgs e) {
   base.OnMouseCaptureChanged(e);
   if (!Capture && liveDrag != null) EndLiveDrag(null);
  }

  // --- Drag & drop ----------------------------------------------------------------------

  private void StartItemDrag(TileView tile) {
   if (tile == null || tile.Entry == null) return;
   Exception failure = null;
   draggingItem = true;
   dragSourceTileIndex = tile.SlotIndex;
   dragHoverInsertIndex = tile.SlotIndex;
   WakeAnimation();
   try {
    DataObject data = DropPayload.ForItem(tile.Entry.GroupId, tile.Entry.Item.id);
    app.WithDesktopDropTargets(this, delegate { PerformItemDrag(this, data); });
   } catch (Exception ex) { failure = ex; } finally {
    draggingItem = false;
    dragSourceTileIndex = -1;
    dragHoverInsertIndex = -1;
    ClearDropFeedback();
    LayoutContent(false);
   }
   if (failure != null) app.ReportError(failure);
  }

  protected virtual DragDropEffects PerformItemDrag(Control source, IDataObject data) {
   return source.DoDragDrop(data, DragDropEffects.Move);
  }

  private void AttachDrop(Control control) {
   control.AllowDrop = true;
   control.DragEnter += DragOverContent;
   control.DragOver += DragOverContent;
   control.DragLeave += delegate { ClearDropFeedback(); };
   control.DragDrop += DropContent;
  }

  private DropPayload ReadDropPayload(IDataObject data, DragDropEffects allowed) {
   return group == null ? null : DropPayload.Read(app.Service, data, allowed);
  }

  private int ComputeDropSlot(Point client, out int modelInsertIndex) {
   modelInsertIndex = -1;
   if (pickerMode) return -1; // Catalog slots are unrelated to positions in the folder.
   Rectangle view = GridViewport();
   if (!view.Contains(client)) return -1;
   // Snap gaps to their nearest logical cell. The plus cell and trailing space append.
   int col = (int)Math.Floor((client.X - FolderLayout.GridLeft(view, gridColumns) + GapX / 2f) / (CellW + GapX));
   int row = (int)Math.Floor((client.Y - view.Y + scroll.F + GapY / 2f) / (CellH + GapY));
   int slot = row * gridColumns + Math.Max(0, Math.Min(gridColumns - 1, col));
   if (slot >= localAppCount) {
    if (!ReorderingLocalItem) return -1;
    slot = localAppCount - 1;
   }
   modelInsertIndex = ModelInsertForSlot(slot);
   return slot;
  }

  private bool ReorderingLocalItem {
   get { return dragSourceTileIndex >= 0 && dragSourceTileIndex < localAppCount; }
  }

  // Visible local results precede all cross-folder matches. Only their model indices
  // can name insertion gaps in this folder, measured before the source is removed.
  private int ModelInsertForSlot(int slot) {
   if (slot < 0 || slot >= localAppCount) return -1;
   int target = filtered[slot].Index;
   return ReorderingLocalItem && dragSourceTileIndex < slot ? target + 1 : target;
  }

  private int LiveSlotAt(PointF center, int current) {
   if (localAppCount == 0) return current;
   Rectangle view = GridViewport();
   float x = center.X - FolderLayout.GridLeft(view, gridColumns), y = center.Y - view.Y + scroll.F;
   int last = localAppCount - 1;
   float lastTop = last / gridColumns * (CellH + GapY);
   if (y > lastTop + CellH || (y > lastTop && x > last % gridColumns * (CellW + GapX) + CellW)) return last;
   if (x < 0 || y < 0) return current;
   int col = (int)x / (CellW + GapX), row = (int)y / (CellH + GapY);
   int slot = row * gridColumns + col;
   if (col >= gridColumns || slot >= localAppCount) return current;
   // Keep the gap stable until the centre is clearly inside the unshifted cell.
   x -= col * (CellW + GapX);
   y -= row * (CellH + GapY);
   return x >= 16 && x < CellW - 16 && y >= 18 && y < CellH - 18 ? slot : current;
  }

  private void PositionDropPreview(Point client) {
   int modelInsert;
   int slot = ComputeDropSlot(client, out modelInsert);
   if (slot == dragHoverInsertIndex) return;
   dragHoverInsertIndex = slot;
   LayoutContent(false);
  }

  private void DragOverContent(object sender, DragEventArgs e) {
   e.Effect = DragDropEffects.None;
   try {
    DropPayload payload = ReadDropPayload(e.Data, e.AllowedEffect);
    if (payload == null) { ClearDropFeedback(); return; }
    Point client = ToPanel(PointToClient(new Point(e.X, e.Y)));
    bool glow = payload.ItemId == null || payload.SourceGroup != groupId;
    e.Effect = payload.Effect;
    if (dropPointer == client && glow == backgroundDrop) return;
    dropPointer = client;
    if (ReorderingLocalItem) PositionDropPreview(client);
    backgroundDrop = glow;
    WakeAnimation();
   } catch (Exception) {
    e.Effect = DragDropEffects.None;
    ClearDropFeedback();
   }
  }

  private void DropContent(object sender, DragEventArgs e) {
   e.Effect = DragDropEffects.None;
   try {
    DropPayload payload = ReadDropPayload(e.Data, e.AllowedEffect);
    if (payload == null) return;
    int index;
    ComputeDropSlot(ToPanel(PointToClient(new Point(e.X, e.Y))), out index);
    if (payload.Commit(app, groupId, index)) e.Effect = payload.Effect;
   } catch (Exception ex) {
    e.Effect = DragDropEffects.None;
    app.ReportError(ex);
   } finally {
    ClearDropFeedback();
   }
  }

  private void ClearDropFeedback() {
   dropPointer = null;
   backgroundDrop = false;
   if (dragHoverInsertIndex != -1 && liveDrag == null) {
    dragHoverInsertIndex = -1;
    LayoutContent(false);
   }
   WakeAnimation();
  }
 }
}
