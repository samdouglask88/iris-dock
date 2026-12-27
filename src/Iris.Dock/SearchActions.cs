using System.IO;
using System.Runtime.InteropServices;
namespace Iris.Dock;
internal sealed record FileSearchResult(string Name, string Path);
internal static class SearchActions
{
    internal static string WindowsSearchUri(string query) => "search-ms:query=" + Uri.EscapeDataString(query.Trim());
    internal static string? ResolveLocation(string query)
    {
        var value=Environment.ExpandEnvironmentVariables(query.Trim().Trim('"'));
        if (value.Contains('%')) return null;
        if (value.StartsWith("shell:",StringComparison.OrdinalIgnoreCase) || value.StartsWith("ms-settings:",StringComparison.OrdinalIgnoreCase)) return value;
        if (!Path.IsPathFullyQualified(value)) return null;
        try { return Directory.Exists(value) || File.Exists(value) ? value : null; }
        catch (Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
    internal static Task<FileSearchResult[]> FilesAsync(string query) => InstalledApps.RunInStaAsync(() =>
    {
        object? connection=null, rows=null;
        var results=new List<FileSearchResult>();
        try
        {
            connection=Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Connection",true)!);
            ((dynamic)connection!).ConnectionTimeout=2;
            ((dynamic)connection!).CommandTimeout=2;
            ((dynamic)connection!).Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            var term=query.Trim().Replace("'","''");
            rows=((dynamic)connection!).Execute("SELECT TOP 15 System.ItemNameDisplay, System.ItemPathDisplay FROM SYSTEMINDEX WHERE System.FileName LIKE '%"+term+"%' ORDER BY System.DateModified DESC");
            while (!((dynamic)rows).EOF)
            {
                var name=ReadField(rows,"System.ItemNameDisplay"); var path=ReadField(rows,"System.ItemPathDisplay");
                if(!string.IsNullOrWhiteSpace(path)) results.Add(new FileSearchResult(name ?? Path.GetFileName(path),path));
                ((dynamic)rows).MoveNext();
            }
        }
        catch(Exception ex) when(ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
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
