using Iris.Dock;
using Xunit;
using System.IO;
public class SearchAndBrowserTests
{
    [Theory]
    [InlineData("Calculadora", "calculadora", 0)]
    [InlineData("Bloco de Notas", "bloco", 1)]
    [InlineData("Plano de negócios", "negocios", 2)]
    [InlineData("Bloco de Notas", "notas bloco", 3)]
    [InlineData("Explorador", "calculadora", int.MaxValue)]
    [Trait("Category", "Unit")]
    public void SearchRanksNamesByRelevance(string name, string query, int rank) =>
        Assert.Equal(rank, SearchActions.MatchRank(name, query));

    [Theory]
    [InlineData("file:///C:/Start%20Menu/Programs", @"C:\Start Menu\Programs")]
    [InlineData("file:C:/Start Menu/Programs", @"C:\Start Menu\Programs")]
    [InlineData("mapi://index/message", null)]
    [Trait("Category", "Unit")]
    public void IndexedFilesOpenThroughTheirCanonicalPath(string itemUrl, string? expected) =>
        Assert.Equal(expected, SearchActions.IndexedFilePath(itemUrl));

    [Fact][Trait("Category","Unit")]
    public void EnvironmentPathOpensExistingRoamingDirectory() => Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),SearchActions.ResolveLocation("%appdata%"));
    [Fact][Trait("Category","Unit")]
    public void UnknownVariableAndMissingPathsDoNotBecomeLaunchCommands()
    {
        Assert.Null(SearchActions.ResolveLocation("%IRIS_MISSING_34535%"));
        Assert.Null(SearchActions.ResolveLocation("nonexistent search term"));
        Assert.Null(SearchActions.ResolveLocation(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString())));
    }
    [Theory][InlineData("shell:startup")][InlineData("ms-settings:sound")]
    [Trait("Category","Unit")]
    public void ShellAndSettingsAddressesRemainIntact(string path)=>Assert.Equal(path,SearchActions.ResolveLocation(path));
    [Fact][Trait("Category","Unit")]
    public void NativeFileSearchEscapesQueryParameters()
    {
        Assert.Equal("search-ms:query=invoice%20%26%20notes",SearchActions.WindowsSearchUri("invoice & notes"));
    }
    [Theory][InlineData("chrome.exe","--incognito")][InlineData("msedge.exe","--inprivate")][InlineData("firefox.exe","-private-window")][InlineData("opera.exe","--private")]
    [Trait("Category","Unit")]
    public void BrowserCreatesExplicitWindowCommands(string exe,string privateFlag)
    {
        var normal=BrowserActions.Arguments(exe,false)!;
        var privateArgs=BrowserActions.Arguments(exe,true)!;
        Assert.Contains("about:blank",normal); Assert.Contains(privateFlag,privateArgs);
        Assert.DoesNotContain(privateFlag,normal);
        Assert.Contains(exe=="firefox.exe" ? "-new-window" : "--new-window",normal);
    }
    [Fact][Trait("Category","Unit")]
    public void UnsupportedApplicationsNeverReceiveBrowserFlags()=>Assert.Null(BrowserActions.Arguments("notepad.exe",true));
    [Fact][Trait("Category","Unit")]
    public void AudioIsGroupedByExecutableAndSortedWithSystemLast()
    {
        var groups=AudioMixer.Groups([
            new AudioApp("s","Sons do sistema",50,false,"Speaker"),
            new AudioApp("a","Zebra",50,false,"Speaker",1,"z.exe"),
            new AudioApp("b","Alpha",70,true,"Speaker",2,"a.exe"),
            new AudioApp("c","Alpha",30,false,"Headphones",3,"A.EXE")]);
        Assert.Equal(3,groups.Length); Assert.Equal("Alpha",groups[0].Name);
        Assert.Equal(2,groups[0].Sessions.Length); Assert.Equal("system",groups[^1].Key);
        Assert.Equal(70,groups[0].Sessions.Single(s=>s.Id=="b").Volume);
        Assert.Equal(30,groups[0].Sessions.Single(s=>s.Id=="c").Volume);
    }
    [Fact][Trait("Category","Integration")]
    public async Task IndexedSearchReturnsBoundedFileResults()
    {
        var files=await SearchActions.FilesAsync(".lnk");
        Assert.NotEmpty(files); // Integration host requires Windows Search with indexed shortcuts.
        Assert.InRange(files.Length,1,15);
        Assert.All(files,f=>Assert.False(string.IsNullOrWhiteSpace(f.Path)));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task IndexSeparatesFilesAndFolders()
    {
        var folders = await SearchActions.FilesAsync("Programs", SearchFilter.Folders);
        var files = await SearchActions.FilesAsync(".lnk", SearchFilter.Files);
        Assert.Contains(folders, folder => folder.IsFolder && Directory.Exists(folder.Path));
        Assert.NotEmpty(files);
        Assert.All(files, file => Assert.False(file.IsFolder));
    }
}
