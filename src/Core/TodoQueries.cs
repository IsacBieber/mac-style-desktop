using System;
using System.Collections.Generic;
using System.Globalization;

namespace MacDesk.Core {
 // Read-only views over DesktopData.todos for the reminders widget, the day sheet and the
 // calendar dots. Pure functions: "today" is passed in by the caller (the UI uses Beijing time).
 public static class TodoQueries {
  public enum AgendaSection { Overdue, Today, Undated }

  public sealed class AgendaEntry {
   public readonly DeskTodo Todo;
   public readonly AgendaSection Section;
   public AgendaEntry(DeskTodo todo, AgendaSection section) { Todo = todo; Section = section; }
  }

  /// Bit flags per calendar day.
  [Flags]
  public enum DayMark { None = 0, OpenTodos = 1, Note = 2 }

  /// Open reminders that need attention: overdue (oldest day first), due today, then undated.
  /// List order is kept within a day and within each section.
  public static List<AgendaEntry> Agenda(DesktopData d, string todayKey) {
   var rows = new List<AgendaRow>();
   FillAgenda(rows, d == null ? null : d.todos, todayKey, t => !t.done);
   return rows.ConvertAll(r => new AgendaEntry(r.Todo, r.Section));
  }

  // The caller owns the sorted order. Completion is deliberately absent from the sort key.
  internal struct AgendaRow : IComparable<AgendaRow> {
   internal readonly DeskTodo Todo;
   internal readonly AgendaSection Section;
   readonly int index;
   internal AgendaRow(DeskTodo todo, AgendaSection section, int index) {
    Todo = todo;
    Section = section;
    this.index = index;
   }
   public int CompareTo(AgendaRow other) {
    if (Section != other.Section) return (int)Section - (int)other.Section;
    if (Section == AgendaSection.Overdue) {
     int order = String.CompareOrdinal(Todo.due, other.Todo.due);
     if (order != 0) return order;
    }
    return index - other.index;
   }
  }

  // Use the published list length as the offset for an independent list of
  // pending additions. Saved entries then win ties within the same day.
  internal static void FillAgenda(List<AgendaRow> rows, List<DeskTodo> todos, string todayKey,
                                  Predicate<DeskTodo> include = null, int indexOffset = 0) {
   rows.Clear();
   if (todos == null) return;
   bool sorted = true;
   for (int i = 0; i < todos.Count; i++) {
    var t = todos[i];
    AgendaSection section;
    if (!TryAgendaSection(t, todayKey, out section) || (include != null && !include(t))) continue;
    var row = new AgendaRow(t, section, indexOffset + i);
    if (sorted && rows.Count != 0 && row.CompareTo(rows[rows.Count - 1]) < 0) sorted = false;
    rows.Add(row);
   }
   if (!sorted) rows.Sort();
  }

  // The widget only shows a few rows. Count all matches and keep just the leading entries.
  internal static List<AgendaEntry> AgendaPreview(DesktopData d, string todayKey, Predicate<DeskTodo> include, int limit, out int count) {
   var first = new List<AgendaEntry>(limit);
   count = 0;
   if (d == null || d.todos == null) return first;
   foreach (var todo in d.todos) {
    AgendaSection section;
    if (!TryAgendaSection(todo, todayKey, out section) || !include(todo)) continue;
    count++;
    int at = first.Count;
    while (at > 0 && Before(todo, section, first[at - 1])) at--;
    if (at == limit) continue;
    if (first.Count == limit) first.RemoveAt(limit - 1);
    first.Insert(at, new AgendaEntry(todo, section));
   }
   return first;
  }

  static bool Before(DeskTodo todo, AgendaSection section, AgendaEntry other) {
   if (section != other.Section) return section < other.Section;
   return section == AgendaSection.Overdue && String.CompareOrdinal(todo.due, other.Todo.due) < 0;
  }

  static bool TryAgendaSection(DeskTodo todo, string todayKey, out AgendaSection section) {
   if (String.IsNullOrEmpty(todo.due)) { section = AgendaSection.Undated; return true; }
   int dateOrder = String.CompareOrdinal(todo.due, todayKey);
   section = dateOrder < 0 ? AgendaSection.Overdue : AgendaSection.Today;
   return dateOrder <= 0;
  }

  /// Reminders due on dateKey: open ones first, then completed ones, list order within each.
  public static List<DeskTodo> ForDay(DesktopData d, string dateKey) {
   var result = new List<DeskTodo>();
   if (d == null || d.todos == null) return result;
   foreach (var t in d.todos) if (!t.done && t.due == dateKey) result.Add(t);
   foreach (var t in d.todos) if (t.done && t.due == dateKey) result.Add(t);
   return result;
  }

  // Only formatted date keys are shared. A slot collision cannot reuse a different
  // month's keys, and no DesktopData, completion state or user text is retained.
  sealed class MonthKeys {
   static readonly MonthKeys[] slots = new MonthKeys[128];
   static readonly string[] numbers = MakeDayNumbers();
   readonly int index;
   internal readonly string Prefix;
   internal readonly string[] Dates;

   MonthKeys(int year, int month, int index, int days, bool dense) {
    this.index = index;
    Prefix = year.ToString("0000", CultureInfo.InvariantCulture) + "-" + numbers[month] + "-";
    if (!dense) return;
    Dates = new string[days + 1];
    for (int day = 1; day <= days; day++) Dates[day] = Prefix + numbers[day];
   }

   internal static MonthKeys Get(int year, int month, int days, bool dense) {
    int index = year * 12 + month - 1, slot = index % slots.Length;
    lock (slots) {
     var keys = slots[slot];
     if (keys == null || keys.index != index || (dense && keys.Dates == null)) {
      keys = new MonthKeys(year, month, index, days, dense);
      slots[slot] = keys;
     }
     return keys;
    }
   }

   static string[] MakeDayNumbers() {
    var values = new string[32];
    for (int day = 1; day <= 31; day++) values[day] = day.ToString("00", CultureInfo.InvariantCulture);
    return values;
   }
  }

  // One calendar query supplies the footer, card height and the dot layer.
  // Bit i in MarkedDays corresponds to day i, including bit 31.
  internal sealed class MonthData {
   internal readonly int[] Open = new int[32];
   internal readonly string[] Notes = new string[32];
   internal readonly uint MarkedDays;
   internal MonthData(DesktopData data, int year, int month, Predicate<DeskTodo> isDone) {
    var flags = ReadMonth(data, year, month, isDone, this);
    MarkedDays = flags.Open | flags.Notes;
   }
  }

  /// Marks for each day of the month: index = day of month (1..31), index 0 unused.
  public static DayMark[] DayMarkers(DesktopData d, int year, int month) {
   var marks = new DayMark[32];
   var flags = ReadMonth(d, year, month, null, null);
   for (int day = 1; day <= 31; day++) {
    uint bit = 1u << day;
    if ((flags.Open & bit) != 0) marks[day] |= DayMark.OpenTodos;
    if ((flags.Notes & bit) != 0) marks[day] |= DayMark.Note;
   }
   return marks;
  }

  // A marker-only caller needs neither exact counts nor a copy of each note.
  struct MonthFlags { internal uint Open, Notes; }

  static MonthFlags ReadMonth(DesktopData data, int year, int month, Predicate<DeskTodo> isDone, MonthData details) {
   var flags = new MonthFlags();
   if (data == null || year < 1 || year > 9999 || month < 1 || month > 12) return flags;
   int days = DateTime.DaysInMonth(year, month);
   var notes = data.notes;
   bool dense = notes != null && notes.Count > days;
   var keys = MonthKeys.Get(year, month, days, dense);
   if (data.todos != null) {
    string lastDue = null;
    int day = 0;
    foreach (var t in data.todos) {
     if (t.due == null || (isDone == null && t.done)) continue;
     // Reuse the parsed day for repeated dates, never the pending state of another item.
     if (t.due != lastDue) {
      if (!t.due.StartsWith(keys.Prefix, StringComparison.Ordinal)) continue;
      int parsed = DayOf(t.due);
      if (parsed == 0 || parsed > days) continue;
      lastDue = t.due;
      day = parsed;
     }
     if (isDone != null && isDone(t)) continue;
     if (details != null) details.Open[day]++;
     flags.Open |= 1u << day;
    }
   }
   if (notes == null || notes.Count == 0) return flags;
   if (dense) {
    for (int day = 1; day <= days; day++) {
     string note;
     if (!notes.TryGetValue(keys.Dates[day], out note) || String.IsNullOrEmpty(note)) continue;
     if (details != null) details.Notes[day] = note;
     flags.Notes |= 1u << day;
    }
   } else {
    foreach (var entry in notes) {
     if (!entry.Key.StartsWith(keys.Prefix, StringComparison.Ordinal) || String.IsNullOrEmpty(entry.Value)) continue;
     int day = DayOf(entry.Key);
     if (day == 0 || day > days) continue;
     if (details != null) details.Notes[day] = entry.Value;
     flags.Notes |= 1u << day;
    }
   }
   return flags;
  }

  static int DayOf(string key) {
   if (key.Length != 10) return 0;
   int tens = key[8] - '0', units = key[9] - '0';
   if ((uint)tens > 3 || (uint)units > 9) return 0;
   int day = tens * 10 + units;
   return day <= 31 ? day : 0;
  }
 }
}
