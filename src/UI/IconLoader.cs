using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using MacDesk.Core;

namespace MacDeskNative {
 // Use the three fields directly. A frame may look up every visible icon, and
 // an entry target can itself contain the separator used by the old string key.
 internal struct IconKey : IEquatable<IconKey> {
  readonly string type, target, icon;
  internal IconKey(DeskItem item) {
   type = item.type ?? "";
   target = item.target ?? "";
   icon = item.icon ?? "";
  }
  public bool Equals(IconKey other) { return type == other.type && target == other.target && icon == other.icon; }
  public override bool Equals(object obj) { return obj is IconKey && Equals((IconKey)obj); }
  public override int GetHashCode() {
   return unchecked(((type ?? "").GetHashCode() * 397 ^ (target ?? "").GetHashCode()) * 397 ^ (icon ?? "").GetHashCode());
  }
 }

 // The UI owns the cache. One worker at a time extracts a small batch of independent bitmaps.
 internal sealed class IconLoader : IDisposable {
  private const int BatchSize = 4;
  private readonly Requests pending = new Requests();
  private readonly HashSet<IconKey> inFlight = new HashSet<IconKey>();
  private readonly Timer timer = new Timer { Interval = 12 };
  private readonly Func<bool> canPublish;
  private readonly Action<HashSet<IconKey>> onReady;
  private Task<List<Result>> running;

  // The panel redraws its whole viewport every frame. Replace just that queue, keeping
  // desktop preview requests alive even when they were also visible in the panel.
  internal sealed class Requests {
   readonly Queue<DeskItem> panel = new Queue<DeskItem>();
   readonly HashSet<IconKey> visible = new HashSet<IconKey>();
   readonly LinkedList<DeskItem> previews = new LinkedList<DeskItem>();
   readonly Dictionary<IconKey, LinkedListNode<DeskItem>> desktop = new Dictionary<IconKey, LinkedListNode<DeskItem>>();
   internal void ResetPanel() { visible.Clear(); panel.Clear(); }
   internal bool PanelNeeds(HashSet<IconKey> ready) { return visible.Overlaps(ready); }
   internal void Request(DeskItem item, IconKey key, bool priority, bool loading) {
    if (priority) {
     if (visible.Add(key) && !loading) panel.Enqueue(item);
    } else if (!loading && !desktop.ContainsKey(key)) desktop.Add(key, previews.AddLast(item));
   }
   internal DeskItem Take() {
    if (panel.Count == 0 && previews.Count == 0) return null;
    var item = panel.Count > 0 ? panel.Dequeue() : previews.First.Value;
    IconKey key = new IconKey(item);
    LinkedListNode<DeskItem> node;
    if (desktop.TryGetValue(key, out node)) { previews.Remove(node); desktop.Remove(key); }
    return item;
   }
  }

  private sealed class Result {
   internal IconKey Key;
   internal Bitmap Icon;
  }

  internal IconLoader(Func<bool> canPublish, Action<HashSet<IconKey>> onReady) {
   this.canPublish = canPublish;
   this.onReady = onReady;
   timer.Tick += Poll;
  }

  internal void ResetPanel() { pending.ResetPanel(); }
  internal bool PanelNeeds(HashSet<IconKey> ready) { return pending.PanelNeeds(ready); }

  internal Bitmap Get(DeskItem item, bool priority) {
   IconKey key = new IconKey(item);
   Bitmap icon;
   if (FolderLayer.TryGetIcon(key, out icon)) return icon;
   pending.Request(item, key, priority, inFlight.Contains(key));
   if (!priority) StartBatch();
   return null;
  }

  internal void StartBatch() {
   if (running != null) return;
   var first = pending.Take();
   if (first == null) return;
   var batch = new List<DeskItem>(BatchSize);
   for (DeskItem item = first; item != null; item = pending.Take()) {
    inFlight.Add(new IconKey(item));
    batch.Add(item);
    if (batch.Count == BatchSize) break;
   }
   running = Task.Factory.StartNew(() => {
    var results = new List<Result>(batch.Count);
    foreach (DeskItem item in batch)
     results.Add(new Result { Key = new IconKey(item), Icon = FolderLayer.LoadIcon(item) });
    return results;
   }, System.Threading.CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
   timer.Start();
  }

  private void Poll(object sender, EventArgs args) {
   if (running != null && running.IsCompleted && canPublish()) {
    foreach (var result in running.GetAwaiter().GetResult()) FolderLayer.StoreIcon(result.Key, result.Icon);
    var changed = new HashSet<IconKey>(inFlight);
    inFlight.Clear();
    running = null;
    onReady(changed);
   }
   if (running == null) StartBatch();
   if (running == null) timer.Stop();
  }

  public void Dispose() {
   timer.Dispose();
   if (running != null)
    running.ContinueWith(task => {
     if (task.Status == TaskStatus.RanToCompletion) {
      foreach (var result in task.Result) if (result.Icon != null) result.Icon.Dispose();
     } else if (task.IsFaulted) GC.KeepAlive(task.Exception);
    }, TaskScheduler.Default);
   running = null;
   inFlight.Clear();
  }
 }
}
