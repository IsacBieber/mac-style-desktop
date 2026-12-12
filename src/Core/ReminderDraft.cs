using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace MacDesk.Core {
 internal enum ReminderEdit { Add, Rename, Note }

 internal sealed class DraftFailure {
  internal readonly string Message;
  internal readonly bool MemoryOnly;
  internal DraftFailure(string message, bool memoryOnly) { Message = message; MemoryOnly = memoryOnly; }
 }

 // Keep the identity of a new reminder across retries, even after restarting the app.
 [DataContract]
 internal sealed class ReminderDraft {
  [DataMember] internal readonly string Id;
  [DataMember] internal readonly ReminderEdit Kind;
  [DataMember] internal readonly string TodoId, Day, Before, Text;

  internal ReminderDraft(ReminderEdit kind, string todoId, string day, string before, string text) {
   Id = Guid.NewGuid().ToString("N");
   Kind = kind;
   TodoId = kind == ReminderEdit.Add ? "G" + Id : todoId;
   Day = day;
   Before = before;
   Text = text;
  }
  internal bool Valid {
   get {
    Guid parsed;
    if (!Guid.TryParseExact(Id, "N", out parsed) || !DesktopStore.IsDateKey(Day) || Before == null ||
        Text == null || Text.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) return false;
    if (Kind == ReminderEdit.Note) return TodoId == null;
    if (String.IsNullOrWhiteSpace(Text) || Text.Length > DesktopStore.MaxTodoTitle) return false;
    return Kind == ReminderEdit.Add ? TodoId == "G" + Id : Kind == ReminderEdit.Rename && !String.IsNullOrEmpty(TodoId);
   }
  }
 }

 public sealed partial class DeskService {
  string DraftDirectory { get { return Path.Combine(Root, "UnsavedReminders"); } }
  string DraftPath(ReminderDraft draft) {
   if (!draft.Valid) throw new InvalidDataException("提醒草稿格式无效。");
   return Path.Combine(DraftDirectory, draft.Id + ".json");
  }

  // Recovery never applies text automatically, nor does it remove unreadable files.
  internal List<ReminderDraft> ReadReminderDrafts() {
   var drafts = new List<ReminderDraft>();
   if (!Directory.Exists(DraftDirectory)) return drafts;
   try {
    var reader = new DataContractJsonSerializer(typeof(ReminderDraft));
    var files = new DirectoryInfo(DraftDirectory).GetFiles("*.json");
    Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
    foreach (var entry in files) {
     string path = entry.FullName;
     Guid id;
     if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out id)) continue;
     try {
      using (var file = File.OpenRead(path)) {
       var draft = reader.ReadObject(file) as ReminderDraft;
       if (draft != null && draft.Valid && draft.Id == Path.GetFileNameWithoutExtension(path)) drafts.Add(draft);
      }
     } catch (SerializationException) { }
       catch (System.Xml.XmlException) { }
       catch (IOException) { }
       catch (UnauthorizedAccessException) { }
    }
   } catch (IOException) { }
     catch (UnauthorizedAccessException) { }
   return drafts;
  }

  // Never discard a different file placed under the same name since the sheet opened.
  static bool DraftExists(string path, ReminderDraft expected) {
   if (!File.Exists(path)) return false;
   using (var file = File.OpenRead(path)) {
    var saved = new DataContractJsonSerializer(typeof(ReminderDraft)).ReadObject(file) as ReminderDraft;
    if (saved == null || saved.Id != expected.Id || saved.Text != expected.Text || saved.Before != expected.Before ||
        saved.Day != expected.Day || saved.Kind != expected.Kind || saved.TodoId != expected.TodoId)
     throw new IOException("草稿文件已被修改，请核对后再处理。");
   }
   return true;
  }

  void KeepDraft(ReminderDraft draft) {
   string path = DraftPath(draft);
   if (DraftExists(path, draft)) return;
   Directory.CreateDirectory(DraftDirectory);
   string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
   try {
    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
     new DataContractJsonSerializer(typeof(ReminderDraft)).WriteObject(file, draft);
     file.Flush(true);
    }
    File.Move(temp, path);
   } finally { if (File.Exists(temp)) File.Delete(temp); }
  }

  internal void DiscardReminderDraft(ReminderDraft draft) {
   string path = DraftPath(draft);
   if (DraftExists(path, draft)) File.Delete(path);
  }

  // Keep recovery on the writer thread so exit can wait for it without a UI callback.
  internal DraftFailure SaveReminderDraft(ReminderDraft draft, bool retry) {
   try {
    if (!draft.Valid) throw new InvalidDataException("提醒草稿格式无效。");
    // A manual retry can rebase onto a valid newer file. The normal edit still
    // checks the original field under the gate and the file hash before replacement.
    if (retry && store.RefreshForRetry()) OnChanged(DeskChange.All);
    switch (draft.Kind) {
     case ReminderEdit.Add: AddTodo(draft.TodoId, draft.Text, draft.Day); break;
     case ReminderEdit.Rename: RenameTodo(draft.TodoId, draft.Text, draft.Before); break;
     case ReminderEdit.Note: SetNote(draft.Day, draft.Text, draft.Before); break;
    }
   } catch (Exception error) {
    try { KeepDraft(draft); }
    catch (Exception) { return new DraftFailure("保存失败，草稿仅在本次运行中保留。请复制文字后再退出。", true); }
    return new DraftFailure("已保留草稿。" + error.Message, false);
   }
   if (retry) DiscardReminderDraft(draft);
   return null;
  }
 }
}
