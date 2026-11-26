using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class WindowLayout
{
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
    public int[] ColumnWidths { get; set; }

    internal static WindowLayout Load(string path, int columnCount)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var layout = new JavaScriptSerializer().Deserialize<WindowLayout>(File.ReadAllText(path));
            if (layout == null || layout.Width <= 0 || layout.Height <= 0) return null;
            if (layout.ColumnWidths == null || layout.ColumnWidths.Length != columnCount
                || layout.ColumnWidths.Any(width => width <= 0 || width > 20000))
                layout.ColumnWidths = null;
            return layout;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    internal void Save(string path)
    {
        string temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }
}
