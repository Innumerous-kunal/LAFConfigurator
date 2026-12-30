using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

// All COM operations run on the same STA. Never operate on an existing user's documents.
class Cad(Action<string> log)
{
    SldWorks sw;
    static void Require(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    static bool Same(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    ModelDoc2 Open(string path)
    {
        log("Opening "+path);
        int errors=0,warnings=0;
        int flags=(int)swOpenDocOptions_e.swOpenDocOptions_Silent;
        var type=Same(Path.GetExtension(path),".SLDASM") ? swDocumentTypes_e.swDocASSEMBLY : swDocumentTypes_e.swDocDRAWING;
        sw.SetCurrentWorkingDirectory(Path.GetDirectoryName(path));
        var doc=sw.OpenDoc6(path,(int)type,flags,"",ref errors,ref warnings);
        log($"Open errors {errors} ({(swFileLoadError_e)errors}), warnings {warnings} ({(swFileLoadWarning_e)warnings})");
        Require(doc!=null && errors==0 && Same(doc.GetPathName(),path),"Cannot open "+path+" (error "+errors+")");
        return doc;
    }

    void CheckReferences(ModelDoc2 doc,string folder)
    {
        // SOLIDWORKS returns alternating display names and full paths, without read-only flags.
        var pairs=(Array)doc.Extension.GetDependencies(true,true,false,false,false);
        Require(pairs!=null && pairs.Length>=2 && pairs.Length%2==0,"No verifiable dependencies for "+doc.GetTitle());
        var files=pairs.Cast<string>().Where((_,i)=>i%2==1).ToArray();
        foreach (var path in files)
            Require(Master.ContainsFile(folder,path),
                    "Missing or external reference in "+doc.GetTitle()+": "+path);
        log($"Verified {files.Length} dependencies for {doc.GetTitle()}");
    }

    void Pack(string source,string folder,string code)
    {
        var assembly=Open(source);
        // Validate the resolved pack list here. Only generated documents require local references.
        var pg=assembly.Extension.GetPackAndGo();
        pg.IncludeDrawings=false;
        pg.IncludeSuppressed=true;
        pg.IncludeToolboxComponents=true;
        pg.FlattenToSingleFolder=true;
        Require(pg.SetSaveToName(true,folder+Path.DirectorySeparatorChar),"Pack and Go destination refused.");
        Require(pg.GetDocumentNames(out object raw),"No Pack and Go source list.");
        var paths=((Array)raw).Cast<string>().ToArray();
        var dest=Master.PlanPack(source,paths,folder,code);
        for(int i=0;i<paths.Length;i++)
            log($"Pack and Go: {paths[i]} -> {dest[i]}");
        Require(pg.SetDocumentSaveToNames(dest),"Pack and Go rejected destination names.");
        var status=(Array)assembly.Extension.SavePackAndGo(pg);
        Require(status!=null && status.Length==dest.Length,"Incomplete Pack and Go status.");
        for(int i=0;i<dest.Length;i++)
            Require(Convert.ToInt32(status.GetValue(i))==0 && File.Exists(dest[i]),"Pack and Go failed for "+dest[i]);
        log($"Pack and Go completed: {dest.Length} files in {folder}");
        sw.CloseDoc(assembly.GetTitle());
        Require(sw.GetDocumentCount()==0,"Close remaining master documents before retrying.");
    }

    public void Build(string source,string folder,string code)
    {
        log("Pack-only master "+source);
        sw=(SldWorks)Activator.CreateInstance(Type.GetTypeFromProgID("SldWorks.Application",true));
        sw.Visible=true;
        Require(sw.GetDocumentCount()==0,"Use a SOLIDWORKS session with no documents open.");
        var previous=sw.GetCurrentWorkingDirectory();
        try
        {
            Pack(source,folder,code);
            var assembly=Path.Combine(folder,code+".SLDASM");
            var doc=Open(assembly);
            CheckReferences(doc,folder);
            sw.CloseDoc(doc.GetTitle());
            log("Verified copy. No model edits or drawing updates.");
        }
        finally
        {
            sw.SetCurrentWorkingDirectory(previous);
        }
    }
}
