using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using MacDesk.Core;

namespace MacDeskNative {
 internal sealed partial class DaySheet {
  readonly List<ReminderDraft> drafts = new List<ReminderDraft>();
  readonly HashSet<ReminderDraft> memoryOnly = new HashSet<ReminderDraft>();
  readonly Dictionary<string, ReminderDraft> pendingTitles = new Dictionary<string, ReminderDraft>();
  readonly Dictionary<string, ReminderDraft> pendingNotes = new Dictionary<string, ReminderDraft>();
  readonly List<DeskTodo> pendingAdds = new List<DeskTodo>();
  readonly List<DeskTodo> previewRows = new List<DeskTodo>();
  readonly HashSet<string> previewIds = new HashSet<string>(StringComparer.Ordinal);
  bool previewQueued;
  string originalText;
  bool draftBusy;
  ReminderDraft pressedRetry;

  void LoadDrafts() {
   // Read first on the same serial queue as edits so a new failure cannot be loaded twice.
   List<ReminderDraft> recovered = null;
   app.QueueReminderWork(service => recovered = service.ReadReminderDrafts(), delegate(Exception error) {
    if (IsDisposed || error != null || recovered.Count == 0) return;
    drafts.AddRange(recovered);
    RefreshData();
   });
  }

  string DisplayTitle(DeskTodo todo) {
   ReminderDraft edit;
   return pendingTitles.TryGetValue(todo.id, out edit) ? edit.Text : todo.title;
  }

  string DisplayNote() {
   ReminderDraft edit;
   return pendingNotes.TryGetValue(dateKey, out edit) ? edit.Text : app.Service.GetNote(dateKey) ?? "";
  }

  void CollectPreviews(List<DeskTodo> saved) {
   previewRows.Clear();
   if (pendingAdds.Count == 0) return;
   // A save can publish its row before its UI callback. Keep only unpublished
   // additions, without copying the entire saved list for each submission.
   foreach (var item in pendingAdds) previewIds.Add(item.id);
   foreach (var item in saved) {
    previewIds.Remove(item.id);
    if (previewIds.Count == 0) break;
   }
   foreach (var item in pendingAdds)
    if (previewIds.Contains(item.id)) previewRows.Add(item);
   previewIds.Clear();
  }

  void QueuePreview() {
   if (previewQueued || !IsOpen) return;
   // Wait for CommitEdit to reset the input and finish any date switch.
   previewQueued = true;
   BeginInvoke((Action)delegate {
    previewQueued = false;
    if (pendingAdds.Count != 0 && IsOpen) RefreshData();
   });
  }

  void Submit(ReminderDraft draft, bool retry = false) {
   bool note = draft.Kind == ReminderEdit.Note;
   string key = note ? draft.Day : draft.TodoId;
   var pending = note ? pendingNotes : pendingTitles;
   // A retry may conflict with newer text. Don't show its contents as the current value.
   DeskTodo preview = null;
   if (!retry) {
    if (draft.Kind == ReminderEdit.Add) {
     preview = new DeskTodo { id = draft.TodoId, title = draft.Text, due = draft.Day };
     pendingAdds.Add(preview);
    } else pending[key] = draft;
   }
   DraftFailure failure = null;
   app.QueueReminderWork(service => failure = service.SaveReminderDraft(draft, retry), delegate(Exception error) {
    if (preview != null) pendingAdds.Remove(preview);
    ReminderDraft latest;
    if (pending.TryGetValue(key, out latest) && latest == draft) pending.Remove(key);
    if (retry) draftBusy = false;
    if (failure != null) {
     if (!retry) drafts.Add(draft);
     if (failure.MemoryOnly) memoryOnly.Add(draft);
     else memoryOnly.Remove(draft);
     app.ShowToast(failure.Message);
    } else if (retry && error == null) RemoveDraft(draft);
    if (IsOpen && (failure != null || retry)) RefreshData();
    else RedrawCard();
   });
  }

  void RemoveDraft(ReminderDraft draft) {
   memoryOnly.Remove(draft);
   drafts.Remove(draft);
  }

  Rectangle DraftBounds { get { return drafts.Count == 0 ? Rectangle.Empty : new Rectangle(12, 58, CardWidth - 24, 54); } }
  Rectangle DraftRetryBounds { get { return new Rectangle(DraftBounds.Right - 64, 58, 64, 54); } }

  void RetryDraft() {
   if (draftBusy || drafts.Count == 0) return;
   draftBusy = true;
   RedrawCard();
   Submit(drafts[0], true);
  }

  void DiscardDraft(ReminderDraft draft) {
   if (draftBusy || !drafts.Contains(draft)) return;
   draftBusy = true;
   app.QueueReminderWork(service => service.DiscardReminderDraft(draft), delegate(Exception error) {
    draftBusy = false;
    if (error == null) RemoveDraft(draft);
    if (IsOpen) RefreshData();
   });
  }

  void ShowDraftMenu(Point p) {
   if (menu != null && !menu.IsDisposed) menu.Dispose();
   menu = new ContextMenuStrip();
   PanelDrawing.StyleMenu(menu);
   var draft = drafts[0];
   if (drafts.Count > 1) AddMenuItem("下一条草稿", delegate {
    if (drafts.Remove(draft)) drafts.Add(draft);
    RedrawCard();
   });
   if (draft.Text.Length > 0)
    AddMenuItem("复制草稿文字", () => app.RunEntryAction(() => Clipboard.SetText(draft.Text), false));
   AddMenuItem("放弃草稿…", () => app.Confirm("放弃这条草稿？", "已保存的日程内容会保留。", "放弃", Cursor.Position,
    () => DiscardDraft(draft))).Tag = PanelDrawing.Destructive;
   ShowMenuAt(p);
  }

  void DrawDraft(Graphics g) {
   var draft = drafts[0];
   Rectangle box = DraftBounds;
   using (var path = Ui.Squircle(box, 12))
   using (var brush = new SolidBrush(Ui.WithAlpha(Theme.Orange, 0.12))) g.FillPath(brush, path);
   string kind = draft.Kind == ReminderEdit.Note ? "备注" : draft.Kind == ReminderEdit.Add ? "新提醒" : "改名";
   string count = drafts.Count > 1 ? " " + drafts.Count + " 条" : "";
   string warning = draft.Text.Length == 0 ? "仅本次保留" : "退出前请复制";
   string label = (memoryOnly.Contains(draft) ? warning : "未保存") + count + "  ·  " + draft.Day + "  ·  " + kind;
   int width = box.Width - 84;
   sprites.Draw(g, label, Ui.Cjk, FontStyle.Bold, Theme.Caption, Theme.Orange, 0.15f, box.X + 11, box.Y + 16, width);
   sprites.Draw(g, draft.Text.Length == 0 ? "清空备注" : draft.Text, Ui.Cjk, FontStyle.Regular, Theme.Callout,
    Theme.Label, 0.15f, box.X + 11, box.Y + 37, width);
   DrawChip(g, draftBusy ? "处理中" : "重试", Theme.Blue, box.Right - 10, box.Y + 27);
  }
 }
}
