using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using Heft.Core;

namespace Heft;

public static class Fmt
{
    static readonly string[] Units = ["bytes", "KB", "MB", "GB", "TB"];
    public static string Size(long b)
    {
        double v = b; int u = 0;
        while (v >= 1024 && u < 4) { v /= 1024; u++; }
        return u == 0 ? $"{b} bytes" : v.ToString(v >= 100 ? "N0" : v >= 10 ? "N1" : "N2", CultureInfo.CurrentCulture) + " " + Units[u];
    }
    public static string Files(int n) => n == 1 ? "1 file" : $"{n:N0} files";
    public static DateTime Date(long t) => t is > 0 and < 2650467743990000000 ? DateTime.FromFileTimeUtc(t).ToLocalTime() : DateTime.MinValue;
    public static string Ago(DateTime d)
    {
        double days = (DateTime.Now - d).TotalDays;
        static string P(double v, string u) => (int)v == 1 ? $"1 {u} ago" : $"{(int)v} {u}s ago";
        return days < 0 ? "in the future" : days < 1 ? "less than a day ago" : days < 31 ? P(days, "day") : days < 365 ? P(days / 30.44, "month") : P(days / 365.25, "year");
    }
}

/// <summary>One visible line. Created only for rows on screen.</summary>
public sealed class Row(FileIndex ix, int id, int pos, long largest) : INotifyPropertyChanged
{
    public int Id => id;
    public int Pos => pos;
    public FileIndex Index => ix;
    public string Name => ix.Name(id).ToString();
    public string Path => ix.FullPath(id);
    public string Folder => ix.DirPath(ix.FileDir[id]);
    public string Size => Fmt.Size(ix.Size[id]);
    public double Bar => largest == 0 ? 0 : Math.Max(2, 116.0 * ix.Size[id] / largest);
    public string Modified => Fmt.Date(ix.Modified[id]) is var d && d == DateTime.MinValue ? "" : d.ToString("d MMM yyyy");
    public string Badge => ix.Ext(id) is { Length: > 0 } e ? (e.Length > 5 ? e[..5] : e).ToString().ToUpperInvariant() : "FILE";
    public Brush Brush => App.Cats[ix.Cat[id]];
    public string Spoken => $"{Name}, {Size}{(Ticked ? ", ticked" : "")}";
    public bool Ticked => ix.Ticked[id];
    public void Refresh() => PropertyChanged?.Invoke(this, new(null));
    public event PropertyChangedEventHandler? PropertyChanged;
    public override bool Equals(object? o) => o is Row r && r.Id == id && ReferenceEquals(r.Index, ix);
    public override int GetHashCode() => id;
}

/// <summary>Gives the list control hundreds of thousands of rows without creating them.</summary>
public sealed class RowList(FileIndex ix, QueryResult res) : IList
{
    public object? this[int i] { get => new Row(ix, res.Items[i], i, res.Largest); set => throw new NotSupportedException(); }
    public int Count => res.Items.Length;
    public int IndexOf(object? o) => o is not Row r || !ReferenceEquals(r.Index, ix) ? -1
        : r.Pos < Count && res.Items[r.Pos] == r.Id ? r.Pos : Array.IndexOf(res.Items, r.Id);
    public bool Contains(object? o) => IndexOf(o) >= 0;
    public IEnumerator GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
    public void CopyTo(Array a, int at) { foreach (var x in this) a.SetValue(x, at++); }
    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? v) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int i, object? v) => throw new NotSupportedException();
    public void Remove(object? v) => throw new NotSupportedException();
    public void RemoveAt(int i) => throw new NotSupportedException();
}

/// <summary>A tick box that reports every toggle, including ones from screen readers, which don't raise Click.</summary>
public sealed class TickBox : System.Windows.Controls.CheckBox
{
    public event System.Windows.RoutedEventHandler? Toggled;
    protected override void OnToggle() { base.OnToggle(); Toggled?.Invoke(this, new()); }
}
