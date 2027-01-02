using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
namespace Iris.Dock;
internal sealed record FileSearchResult(string Name, string Path, bool IsFolder);
internal static class SearchActions
{
    internal static string WindowsSearchUri(string query) => "search-ms:query=" + Uri.EscapeDataString(query.Trim());

    internal static string? IndexedFilePath(string? itemUrl) =>
        Uri.TryCreate(itemUrl, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;

    internal static int MatchRank(string name, string query)
    {
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        if (compare.Compare(name, query, options) == 0)
            return 0;
        if (compare.IsPrefix(name, query, options))
            return 1;
        if (compare.IndexOf(name, query, options) >= 0)
            return 2;
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 && words.All(word => compare.IndexOf(name, word, options) >= 0)
            ? 3 : int.MaxValue;
    }

    internal static string? ResolveLocation(string query)
    {
        var value=Environment.ExpandEnvironmentVariables(query.Trim().Trim('"'));
        if (value.Contains('%')) return null;
        if (value.StartsWith("shell:",StringComparison.OrdinalIgnoreCase) || value.StartsWith("ms-settings:",StringComparison.OrdinalIgnoreCase)) return value;
        if (!Path.IsPathFullyQualified(value)) return null;
        try { return Directory.Exists(value) || File.Exists(value) ? value : null; }
        catch (Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
    internal static Task<FileSearchResult[]> FilesAsync(string query, SearchFilter filter = SearchFilter.All) => InstalledApps.RunInStaAsync(() =>
    {
        object? connection=null, rows=null;
        var results=new List<FileSearchResult>();
        try
        {
            connection=Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Connection",true)!);
            ((dynamic)connection!).ConnectionTimeout=2;
            ((dynamic)connection!).CommandTimeout=2;
            ((dynamic)connection!).Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            var term = query.Trim().Replace("'", "''");
            var typeCondition = filter switch
            {
                SearchFilter.Files => " AND System.ItemType <> 'Directory'",
                SearchFilter.Folders => " AND System.ItemType = 'Directory'",
                _ => "",
            };
            rows = ((dynamic)connection!).Execute(
                "SELECT TOP 15 System.ItemNameDisplay, System.ItemUrl, System.ItemType FROM SYSTEMINDEX " +
                $"WHERE System.FileName LIKE '%{term}%'{typeCondition} ORDER BY System.DateModified DESC");
            while (!((dynamic)rows).EOF)
            {
                var name = ReadField(rows, "System.ItemNameDisplay");
                var path = IndexedFilePath(ReadField(rows, "System.ItemUrl"));
                if (!string.IsNullOrWhiteSpace(path))
                {
                    var isFolder = string.Equals(ReadField(rows, "System.ItemType"), "Directory", StringComparison.OrdinalIgnoreCase);
                    results.Add(new FileSearchResult(name ?? Path.GetFileName(path), path, isFolder));
                }
                ((dynamic)rows).MoveNext();
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException or
            Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        finally
        {
            if(rows is not null) { try { ((dynamic)rows).Close(); } catch(COMException) {} Marshal.ReleaseComObject(rows); }
            if(connection is not null) { try { ((dynamic)connection).Close(); } catch(COMException) {} Marshal.ReleaseComObject(connection); }
        }
        return results.ToArray();
    });
    private static string? ReadField(object rows,string name)
    {
        object? fields=null,field=null;
        try { fields=((dynamic)rows).Fields; field=((dynamic)fields).Item(name); return ((dynamic)field).Value as string; }
        finally {if(field is not null) Marshal.ReleaseComObject(field); if(fields is not null) Marshal.ReleaseComObject(fields);}
    }
}
