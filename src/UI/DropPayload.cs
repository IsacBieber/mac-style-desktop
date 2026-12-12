using System;
using System.Windows.Forms;
using MacDesk.Core;

namespace MacDeskNative {
 // Revalidate on drop. FileDrop only creates links, even when the source also offers Move.
 internal sealed class DropPayload {
  const string ItemFormat = "MacDeskNative.Item";
  internal string SourceGroup, ItemId, Url;
  internal string[] Paths;
  internal DragDropEffects Effect;

  internal static DataObject ForItem(string sourceGroup, string itemId) {
   var data = new DataObject();
   data.SetData(ItemFormat, sourceGroup + "\n" + itemId);
   return data;
  }

  internal bool Commit(AppController app, string target, int index) {
   if (ItemId != null) return app.TryMoveItem(SourceGroup, ItemId, target, index);
   if (Paths != null) return app.TryAddPaths(target, Paths, index);
   return app.TryAddUrl(target, Url, index);
  }

  internal static DropPayload Read(DeskService service, IDataObject data, DragDropEffects allowed) {
   if (data == null || allowed == DragDropEffects.None) return null;
   if (data.GetDataPresent(ItemFormat)) {
    if ((allowed & DragDropEffects.Move) == 0) return null;
    string value = data.GetData(ItemFormat) as string;
    if (value == null) return null;
    string[] parts = value.Split(new char[] { '\n' });
    if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0) return null;
    if (service.FindItem(parts[0], parts[1]) == null) return null;
    return new DropPayload { SourceGroup = parts[0], ItemId = parts[1], Effect = DragDropEffects.Move };
   }
   if (data.GetDataPresent(DataFormats.FileDrop)) {
    if ((allowed & DragDropEffects.Link) == 0) return null;
    string[] paths = data.GetData(DataFormats.FileDrop) as string[];
    if (paths == null || paths.Length == 0) return null;
    foreach (string path in paths) if (String.IsNullOrWhiteSpace(path)) return null;
    return new DropPayload { Paths = (string[])paths.Clone(), Effect = DragDropEffects.Link };
   }
   if (!data.GetDataPresent(DataFormats.UnicodeText)) return null;
   DragDropEffects effect = (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link :
    ((allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None);
   if (effect == DragDropEffects.None) return null;
   string url = data.GetData(DataFormats.UnicodeText) as string;
   Uri uri;
   if (url == null || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri) ||
       (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;
   return new DropPayload { Url = uri.AbsoluteUri, Effect = effect };
  }
 }
}
