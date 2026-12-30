using System.IO;
using System.Text.Json;
#if PDM
using EPDM.Interop.epdm;
#endif

record VaultSettings(string Name, string JsonFolder, string Assemblies, string Skeleton)
{
    public static VaultSettings Default => new("INNUMAEOURS", Master.Json, Master.Output, Master.Assembly);
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || !Path.IsPathFullyQualified(JsonFolder) ||
            !Path.IsPathFullyQualified(Assemblies) || !Path.IsPathFullyQualified(Skeleton) || !Skeleton.EndsWith(".SLDASM",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Enter the vault name and full local paths on the PDM tab.");
    }
    public string Stage(string home)
    {
        // Isolate local drafts by vault view and folder pair. This is never a configuration key.
        string scope = string.Join("\n", Name, Path.TrimEndingDirectorySeparator(Path.GetFullPath(JsonFolder)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Assemblies))).ToUpperInvariant();
        var id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(scope)));
        return Path.Combine(home,"Trials",id[..16]);
    }
    public static VaultSettings Load(string home)
    {
        string path=Path.Combine(home,"PackOnlySettings.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<VaultSettings>(File.ReadAllBytes(path))
            : Default;
    }
    public void Save(string home)
    {
        Directory.CreateDirectory(home);
        File.WriteAllBytes(Path.Combine(home,"PackOnlySettings.json"),JsonSerializer.SerializeToUtf8Bytes(this));
    }
}

record VaultFile(string Path, int Id, int Version, bool Locked);

interface IVaultReader
{
    IEnumerable<VaultFile> Find(string directory,string pattern);
    byte[] ReadJson(VaultFile file);
}

class VaultSearch(IVaultReader reader)
{
    static void Check(VaultFile file)
    {
        if(file.Locked || file.Version<1 || file.Id<1)
            throw new InvalidDataException("Checked out or unverified file: "+file.Path);
    }

    public Inventory Scan(VaultSettings settings,Inventory local,Catalog drafts=null)
    {
        settings.Validate();
        var vault=new Inventory([],[]);
        var assemblies=reader.Find(settings.Assemblies,Catalog.Prefix+"*.sldasm")
            .Where(x=>Catalog.IsTrial(x.Path) && !StringComparer.OrdinalIgnoreCase.Equals(x.Path,settings.Skeleton))
            .GroupBy(x=>Path.GetFileNameWithoutExtension(x.Path),StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x=>x.Key,x=>x.ToArray(),StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in reader.Find(settings.JsonFolder,Catalog.Prefix+"*.json").Where(x=>Catalog.IsTrial(x.Path)))
        {
            try
            {
                Check(file);
                var record=Catalog.ReadRecord(file.Path,reader.ReadJson(file));
                if(!seen.Add(record.Code)) throw new InvalidDataException("Duplicate JSON code "+record.Code);
                if(!assemblies.TryGetValue(record.Code,out var found) || found.Length!=1)
                    throw new InvalidDataException("Expected one visible assembly for "+record.Code);
                Check(found[0]);
                vault.Rows.Add(new(record,found[0].Path,$"PDM v{found[0].Version}"));
            }
            catch(Exception e) { vault.Issues.Add(file.Path+" — "+e.Message); }
        }
        foreach(var code in assemblies.Keys.Where(code=>!seen.Contains(code)))
            if(assemblies[code].Any(x=>StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(Path.GetDirectoryName(x.Path)),code) ||
                StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(x.Path),Path.TrimEndingDirectorySeparator(settings.Assemblies))))
                vault.Issues.Add("Missing JSON for assembly "+code);
        if(drafts!=null) local=drafts.Scan(seen);
        vault.Issues.AddRange(local.Issues);
        foreach(var item in local.Rows)
        {
            var published=vault.Rows.SingleOrDefault(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Code,item.Code));
            if(published==null) vault.Rows.Add(item);
            else if(published.Inputs!=item.Inputs) vault.Issues.Add("Local and vault inputs differ for "+item.Code);
        }
        return vault;
    }
}

class PdmReader : IVaultReader
{
#if PDM
    readonly IEdmVault5 vault=new EdmVault5();
    public PdmReader(string name)
    {
        vault.LoginAuto(name,0);
        if(!vault.IsLoggedIn || !StringComparer.OrdinalIgnoreCase.Equals(vault.Name,name))
            throw new InvalidOperationException("PDM login failed for "+name);
    }
    public IEnumerable<VaultFile> Find(string directory,string pattern)
    {
        var root=vault.GetFolderFromPath(directory);
        if(root==null || root.ID==vault.RootFolder.ID)
            throw new InvalidOperationException("Choose a valid PDM subfolder: "+directory);
        IEdmSearch5 search=vault.CreateSearch();
        search.StartFolderID=root.ID;
        search.FindFiles=true;
        search.FindFolders=false;
        search.Recursive=true;
        search.FileName=pattern;
        var result=new List<VaultFile>();
        for(var row=search.GetFirstResult(); row!=null; row=search.GetNextResult())
        {
            var path=row.Path;
            var relative=Path.GetRelativePath(directory,path);
            if(Path.IsPathRooted(relative) || relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected PDM path "+path);
            IEdmFolder5 parent;
            var file=vault.GetFileFromPath(path,out parent);
            if(file==null || parent==null) throw new IOException("Unable to resolve "+path);
            result.Add(new(path,file.ID,file.CurrentVersion,file.IsLocked));
        }
        return result;
    }
    public byte[] ReadJson(VaultFile record)
    {
        IEdmFile5 Resolve()
        {
            IEdmFolder5 parent;
            var file=vault.GetFileFromPath(record.Path,out parent);
            if(file==null || file.ID!=record.Id || file.CurrentVersion!=record.Version || file.IsLocked)
                throw new IOException("JSON changed during search. Refresh and retry.");
            return file;
        }
        var temp=Directory.CreateTempSubdirectory("VLAF-read-");
        string target=Path.Combine(temp.FullName,Path.GetFileName(record.Path));
        try
        {
            object version=record.Version, destination=temp.FullName+Path.DirectorySeparatorChar;
            Resolve().GetFileCopy(0,ref version,ref destination,0,"");
            var bytes=File.ReadAllBytes(target);
            Resolve();
            return bytes;
        }
        finally
        {
            if(File.Exists(target)) File.SetAttributes(target,FileAttributes.Normal);
            temp.Delete(true);
        }
    }
#else
    public PdmReader(string name) => throw new InvalidOperationException("Build with EPDM.Interop.epdm.dll to connect to PDM.");
    public IEnumerable<VaultFile> Find(string directory,string pattern) => throw new NotSupportedException();
    public byte[] ReadJson(VaultFile file) => throw new NotSupportedException();
#endif
}
