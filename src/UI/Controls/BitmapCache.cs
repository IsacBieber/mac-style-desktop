using System;
using System.Collections.Generic;
using System.Drawing;

namespace MacDeskNative {
 // Owned by the UI thread. Lookups borrow pixels until the next cache mutation.
 // A null icon is a valid cached result (the source has no usable image).
 internal sealed class BitmapCache<TKey> {
  readonly int capacity;
  readonly Dictionary<TKey, LinkedListNode<KeyValuePair<TKey, Bitmap>>> entries =
   new Dictionary<TKey, LinkedListNode<KeyValuePair<TKey, Bitmap>>>();
  readonly LinkedList<KeyValuePair<TKey, Bitmap>> recent = new LinkedList<KeyValuePair<TKey, Bitmap>>();

  internal BitmapCache(int capacity) {
   if (capacity < 1) throw new ArgumentOutOfRangeException("capacity");
   this.capacity = capacity;
  }

  internal Bitmap Get(TKey key) {
   Bitmap value;
   TryGet(key, out value);
   return value;
  }

  internal bool TryGet(TKey key, out Bitmap value) {
   LinkedListNode<KeyValuePair<TKey, Bitmap>> entry;
   if (!entries.TryGetValue(key, out entry)) { value = null; return false; }
   if (entry != recent.First) { recent.Remove(entry); recent.AddFirst(entry); }
   value = entry.Value.Value;
   return true;
  }

  internal void Add(TKey key, Bitmap bitmap) {
   LinkedListNode<KeyValuePair<TKey, Bitmap>> entry;
   if (entries.TryGetValue(key, out entry)) {
    recent.Remove(entry);
   } else if (entries.Count == capacity) {
    entry = recent.Last;
    entries.Remove(entry.Value.Key);
    recent.RemoveLast();
   }
   var pair = new KeyValuePair<TKey, Bitmap>(key, bitmap);
   if (entry == null) entry = new LinkedListNode<KeyValuePair<TKey, Bitmap>>(pair);
   else {
    var old = entry.Value.Value;
    if (old != null && old != bitmap) old.Dispose();
    entry.Value = pair;
   }
   recent.AddFirst(entry);
   entries[key] = entry;
  }

  internal void Clear() {
   foreach (var pair in recent) if (pair.Value != null) pair.Value.Dispose();
   recent.Clear();
   entries.Clear();
  }
 }
}
