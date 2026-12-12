using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace MacDesk.Core {
 // desktop.json persistence: validate, atomic replace, hashed backups, cross-process lock.
 public class DesktopStore {
  public string Root { get; private set; }
  volatile DesktopData data;
  public DesktopData Data { get { return data; } }
  string original;
  int originalLength;
  readonly object gate = new object();
  // Space for 5000 titles, even if all 200 UTF-16 units need six-byte JSON escapes.
  // Only used under gate. This limits retained capacity, never the allowed document size.
  const int RetainedByteLimit = 8 * 1024 * 1024;
  MemoryStream scratch;
  HashSet<string> validationIds;
  static JavaScriptSerializer Reader() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 }; }
  // Write UTF-8 directly, keeping notes as a JSON object for the existing v1/v2 reader.
  static int Serialize(DesktopData next, MemoryStream stream) {
   var writer = new DataContractJsonSerializer(typeof(DesktopData), new DataContractJsonSerializerSettings {
    UseSimpleDictionaryFormat = true, MaxItemsInObjectGraph = int.MaxValue
   });
   writer.WriteObject(stream, next);
   // This writer escapes every slash. The legacy reader treats "\/Date(0)\/" as
   // a timestamp even in a title. Emit plain slashes, preserving any preceding '\\'.
   byte[] buffer = stream.GetBuffer();
   int length = (int)stream.Length;
   int slash = Array.IndexOf(buffer, (byte)'/', 0, length);
   if (slash > 0) {
    int end = slash - 1;
    for (int i = end; i < length; i++) {
     if (buffer[i] == '\\' && i + 1 < length && buffer[i + 1] == '/') continue;
     buffer[end++] = buffer[i];
    }
    length = end;
   }
   return length;
  }
  static string Hash(byte[] b, int count = -1) { using (var h = SHA256.Create()) return Convert.ToBase64String(h.ComputeHash(b, 0, count < 0 ? b.Length : count)); }
  public DesktopStore(string root) { Root = NormalizeRoot(root); Reload(); }
  static string NormalizeRoot(string root) { string full = Path.GetFullPath(root).Replace('/', '\\'); string volume = Path.GetPathRoot(full); return full.Length == volume.Length ? full : full.TrimEnd('\\'); }
  // Cooperating DesktopStore writers share this mutex. Hash checking is NOT an
  // atomic CAS against arbitrary external editors which ignore this protocol.
  IDisposable AcquireWriteLock() { string identity = Root.TrimEnd('\\').ToUpperInvariant(); string name = "Local\\MacDeskNative.Store." + Hash(Encoding.UTF8.GetBytes(identity)).Replace('/', '_').Replace('+', '-').TrimEnd('='); return new WriterLock(name); }
  sealed class WriterLock : IDisposable {
   Mutex mutex; bool held;
   public WriterLock(string name) {
    mutex = new Mutex(false, name);
    try {
     try { held = mutex.WaitOne(30000); } catch (AbandonedMutexException) { held = true; }
     if (!held) throw new IOException("其他MacDesk进程正在保存，请稍后重试。");
    } catch { mutex.Dispose(); throw; }
   }
   public void Dispose() { try { if (held) mutex.ReleaseMutex(); } finally { mutex.Dispose(); } }
  }
  public static string NewId() { return "G" + Guid.NewGuid().ToString("N"); }
  public void Reload() { Load(false); }
  internal bool RefreshForRetry() { return Load(true); }
  bool Load(bool retry) {
   lock (gate) {
    string path = Path.Combine(Root, "desktop.json");
    byte[] b = File.Exists(path) ? File.ReadAllBytes(path) : null;
    string hash = b == null ? null : Hash(b);
    if (retry) {
     if (original != null && b == null) throw new IOException("原配置已被删除，请先恢复配置。");
     if (original == hash) return false;
    }
    DesktopData next = b == null ? new DesktopData() : Reader().Deserialize<DesktopData>(Encoding.UTF8.GetString(b).TrimStart('\uFEFF'));
    Migrate(next);
    ValidateSnapshot(next);
    foreach (var group in next.groups)
     foreach (var item in group.items) EntryServices.NormalizeAppShortcut(item);
    data = next;
    original = hash;
    originalLength = b == null ? 0 : b.Length;
    return true;
   }
  }
  // Older files are upgraded in memory; the next successful Edit writes the new version.
  // v1 -> v2: adds an empty reminder list. Notes and folders are unchanged.
  static void Migrate(DesktopData d) {
   if (d == null || d.version != 1) return;
   if (d.todos == null) d.todos = new List<DeskTodo>();
   d.version = 2;
  }

  public const int MaxTodos = 5000, MaxTodoTitle = 200;
  static readonly char[] ForbiddenLineChars = { '\0', '\r', '\n' };
  /// "yyyy-MM-dd" naming a real calendar date.
  public static bool IsDateKey(string key) {
   if (key == null || key.Length != 10 || key[4] != '-' || key[7] != '-') return false;
   for (int i = 0; i < key.Length; i++)
    if (i != 4 && i != 7 && (uint)(key[i] - '0') > 9) return false;
   int year = Pair(key, 0) * 100 + Pair(key, 2);
   int month = Pair(key, 5), day = Pair(key, 8);
   return year > 0 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);
  }

  static int Pair(string key, int i) { return (key[i] - '0') * 10 + (key[i + 1] - '0'); }

  public static void Validate(DesktopData d) {
   Validate(d, new HashSet<string>(StringComparer.Ordinal));
  }

  void ValidateSnapshot(DesktopData d) {
   if (validationIds == null) validationIds = new HashSet<string>(StringComparer.Ordinal);
   try { Validate(d, validationIds); }
   finally {
    if (validationIds.Count > 8192) validationIds = null;
    else validationIds.Clear();
   }
  }

  static void Validate(DesktopData d, HashSet<string> ids) {
   if (d == null || d.version != DesktopData.CurrentVersion || d.groups == null) throw new InvalidDataException("不支持的桌面数据版本或格式。");
   if (d.notes == null) d.notes = new Dictionary<string, string>();
   if (d.todos == null) d.todos = new List<DeskTodo>();
   foreach (var pair in d.notes) {
    if (!IsDateKey(pair.Key))
     throw new InvalidDataException("日历备忘日期格式无效。");
    if (pair.Value != null && pair.Value.IndexOfAny(ForbiddenLineChars) >= 0)
     throw new InvalidDataException("日历备忘不能包含控制字符。");
   }
   foreach (var g in d.groups) {
    if (g == null) throw new InvalidDataException("分类为空。");
    CheckId(g.id, ids);
    if (g.desktopX < -1 || g.desktopY < -1 || g.desktopX > 32767 || g.desktopY > 32767 || ((g.desktopX == -1) != (g.desktopY == -1)))
     throw new InvalidDataException("文件夹位置无效。");
    if (String.IsNullOrWhiteSpace(g.title) || g.items == null) throw new InvalidDataException("分类名称或条目列表无效。");
    foreach (var i in g.items) {
     if (i == null) throw new InvalidDataException("条目为空。");
     CheckId(i.id, ids);
     if (String.IsNullOrWhiteSpace(i.title)) throw new InvalidDataException("条目名称不能为空。");
     EntryServices.ValidateTarget(i.type, i.target, false);
     if (!String.IsNullOrEmpty(i.icon) && !Path.IsPathRooted(i.icon)) throw new InvalidDataException("图标必须是完整路径。");
     if (i.arguments != null && i.arguments.IndexOf('\0') >= 0) throw new InvalidDataException("启动参数包含无效字符。");
    }
   }
   if (d.todos.Count > MaxTodos) throw new InvalidDataException("待办数量过多。");
   foreach (var t in d.todos) {
    if (t == null) throw new InvalidDataException("待办为空。");
    CheckId(t.id, ids);
    if (String.IsNullOrWhiteSpace(t.title)) throw new InvalidDataException("待办内容不能为空。");
    if (t.title.Length > MaxTodoTitle) throw new InvalidDataException("待办内容不能超过 " + MaxTodoTitle + " 个字。");
    if (t.title.IndexOfAny(ForbiddenLineChars) >= 0) throw new InvalidDataException("待办内容不能包含换行或控制字符。");
    if (t.due == null) t.due = "";
    if (t.created == null) t.created = "";
    if (t.completed == null) t.completed = "";
    if (t.due.Length > 0 && !IsDateKey(t.due)) throw new InvalidDataException("待办日期格式无效。");
   }
  }
  static void CheckId(string id, HashSet<string> ids) {
   const string error = "ID无效或重复。";
   if (String.IsNullOrEmpty(id)) throw new InvalidDataException(error);
   foreach (char c in id)
    if ((uint)(c - 'a') > 25 && (uint)(c - 'A') > 25 && (uint)(c - '0') > 9 && c != '_' && c != '-')
     throw new InvalidDataException(error);
   if (!ids.Add(id)) throw new InvalidDataException(error);
  }
  public void Edit(Action<DesktopData> mutation) {
   EditWhen(null, mutation);
  }

  // Inspect the same snapshot that will be copied. A no-op needs neither a clone nor disk I/O.
  internal bool EditWhen(Predicate<DesktopData> needed, Action<DesktopData> mutation) {
   if (mutation == null) throw new ArgumentNullException("mutation");
   lock (gate) {
    if (needed != null && !needed(data)) return false;
    using (var writeLock = AcquireWriteLock()) {
     var next = Data.CopyForEdit();
     mutation(next);
     ValidateSnapshot(next);
     Persist(next);
     data = next;
     return true;
    }
   }
  }

  void Persist(DesktopData next) {
   if (scratch == null) {
    int hint = Math.Min(originalLength, RetainedByteLimit);
    scratch = new MemoryStream(Math.Min(RetainedByteLimit, hint + Math.Max(1024, hint / 8)));
   }
   try {
    int length = Serialize(next, scratch);
    byte[] bytes = scratch.GetBuffer();
    string nextHash = Hash(bytes, length);
    Directory.CreateDirectory(Root);
    string path = Path.Combine(Root, "desktop.json");
    string temp = Path.Combine(Root, ".desktop-" + Guid.NewGuid().ToString("N") + ".tmp");
    try {
     using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
      f.Write(bytes, 0, length);
      f.Flush(true);
     }
     if (File.Exists(path)) BackupAndReplace(temp, path);
     else {
      if (original != null) throw new IOException("原配置已被删除，请重新加载。");
      File.Move(temp, path);
     }
     original = nextHash;
     originalLength = length;
    } finally { if (File.Exists(temp)) File.Delete(temp); }
   } finally {
    if (scratch.Capacity > RetainedByteLimit || (scratch.Capacity > 65536 && originalLength < scratch.Capacity / 4)) {
     scratch.Dispose();
     scratch = null;
    }
    else {
     Array.Clear(scratch.GetBuffer(), 0, scratch.Capacity);
     scratch.SetLength(0);
    }
   }
  }

  // The new bytes are durable in temp. Reuse their buffer to verify and back up
  // the exact old file, which may be longer or have different JSON formatting.
  void BackupAndReplace(string temp, string path) {
   const string conflict = "配置已被其他程序更新，请重新加载后重试。";
   using (var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) {
    if (original == null || current.Length != originalLength) throw new IOException(conflict);
    if (scratch.Capacity < originalLength) scratch.Capacity = originalLength;
    byte[] old = scratch.GetBuffer();
    int read = 0;
    while (read < originalLength) {
     int n = current.Read(old, read, originalLength - read);
     if (n == 0) throw new IOException(conflict);
     read += n;
    }
    if (Hash(old, read) != original) throw new IOException(conflict);
    string backups = Path.Combine(Root, "Backups");
    Directory.CreateDirectory(backups);
    string backup = Path.Combine(backups, "data-" + DateTime.Now.ToString(BackupStamp, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".json");
    using (var file = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
     file.Write(old, 0, read);
    File.Replace(temp, path, null);
    try { PruneBackups(backups, DateTime.Now); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
   }
  }

  public const int KeepRecentBackups = 50, KeepDailyBackupDays = 30;
  const string BackupStamp = "yyyyMMdd-HHmmss-fffffff";
  static readonly Regex BackupName = new Regex(@"\Adata-([0-9]{8}-[0-9]{6}-[0-9]{7})-[0-9a-f]{32}\.json\z");

  /// Keeps the newest KeepRecentBackups backups, plus the newest backup of each of the last
  /// KeepDailyBackupDays days; deletes the rest. Names are "data-yyyyMMdd-HHmmss-fffffff-<guid>.json",
  /// so ordinal order is time order. Files that do not follow the pattern are never touched.
  internal static void PruneBackups(string directory, DateTime now) {
   if (!Directory.Exists(directory)) return;
   var files = new List<KeyValuePair<string, DateTime>>();
   foreach (string file in Directory.EnumerateFiles(directory, "data-*.json")) {
    Match match = BackupName.Match(Path.GetFileName(file));
    DateTime stamp;
    if (match.Success && DateTime.TryParseExact(match.Groups[1].Value, BackupStamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp))
     files.Add(new KeyValuePair<string, DateTime>(file, stamp.Date));
   }
   files.Sort((a, b) => String.CompareOrdinal(b.Key, a.Key));
   var days = new HashSet<DateTime>();
   for (int i = 0; i < files.Count; i++) {
    DateTime day = files[i].Value;
    bool newestOfDay = days.Add(day);
    if (i < KeepRecentBackups || (newestOfDay && (now.Date - day).TotalDays < KeepDailyBackupDays)) continue;
    try { File.Delete(files[i].Key); } catch (IOException) { } catch (UnauthorizedAccessException) { }
   }
  }
 }
}
