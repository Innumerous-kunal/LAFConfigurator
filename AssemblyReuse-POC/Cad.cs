using System.IO;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

// All COM operations run on the same STA. Never operate on an existing user's documents.
class Cad(Action<string> log)
{
    SldWorks sw;
    static readonly string[] Names = ["workingwidth","workingdepth","workingheight","workingsurfaceheight",
                                      "airflowvelocity","airflowvolume","aircleanlinessclass"];
    static void Require(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    static bool Same(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    ModelDoc2 Open(string path, bool readOnly=false)
    {
        log("Opening "+path);
        int errors=0,warnings=0;
        int flags=(int)swOpenDocOptions_e.swOpenDocOptions_Silent;
        if (readOnly) flags |= (int)swOpenDocOptions_e.swOpenDocOptions_ReadOnly;
        var type=Same(Path.GetExtension(path),".SLDASM") ? swDocumentTypes_e.swDocASSEMBLY : swDocumentTypes_e.swDocDRAWING;
        sw.SetCurrentWorkingDirectory(Path.GetDirectoryName(path));
        var doc=sw.OpenDoc6(path,(int)type,flags,"",ref errors,ref warnings);
        log($"Open errors {errors}, warnings {warnings}");
        Require(doc!=null && errors==0 && Same(doc.GetPathName(),path),"Cannot open "+path+" (error "+errors+")");
        return doc;
    }

    void CheckReferences(ModelDoc2 doc,string folder,string required=null)
    {
        // SOLIDWORKS returns alternating display names and full paths, without read-only flags.
        var pairs=(Array)doc.Extension.GetDependencies(true,true,false,false,false);
        Require(pairs!=null && pairs.Length>=2 && pairs.Length%2==0,"No verifiable dependencies for "+doc.GetTitle());
        var files=pairs.Cast<string>().Where((_,i)=>i%2==1).ToArray();
        foreach (var path in files)
            Require(File.Exists(path) && Same(Path.GetDirectoryName(Path.GetFullPath(path)),folder),
                    "Missing or external reference in "+doc.GetTitle()+": "+path);
        if(required!=null) Require(files.Any(p=>Same(p,required)),"Drawing does not reference "+required);
        log($"Verified {files.Length} dependencies for {doc.GetTitle()}");
    }

    void Pack(string source,string folder,string code)
    {
        var master=Path.Combine(source,Master.Name);
        var drawing=Open(master+".SLDDRW",true);
        CheckReferences(drawing,source,master+".SLDASM");
        var pg=drawing.Extension.GetPackAndGo();
        pg.IncludeSuppressed=true;
        pg.IncludeToolboxComponents=true;
        pg.FlattenToSingleFolder=true;
        Require(pg.SetSaveToName(true,folder+Path.DirectorySeparatorChar),"Pack and Go destination refused.");
        Require(pg.GetDocumentNames(out object raw),"No Pack and Go source list.");
        var paths=((Array)raw).Cast<string>().ToArray();
        foreach(var path in paths)
            Require(Same(Path.GetDirectoryName(path),source) && File.Exists(path),"Unexpected Pack and Go source "+path);
        // Keep component basenames for assembly-level equation references.
        var dest=paths.Select(p=>Path.Combine(folder,Same(Path.GetFileNameWithoutExtension(p),Master.Name)
            ? code+Path.GetExtension(p) : Path.GetFileName(p))).ToArray();
        Require(dest.Distinct(StringComparer.OrdinalIgnoreCase).Count()==dest.Length,"Conflicting file names.");
        Require(pg.SetDocumentSaveToNames(dest),"Pack and Go rejected destination names.");
        var status=(Array)drawing.Extension.SavePackAndGo(pg);
        Require(status!=null && status.Length==dest.Length,"Incomplete Pack and Go status.");
        for(int i=0;i<dest.Length;i++)
            Require(Convert.ToInt32(status.GetValue(i))==0 && File.Exists(dest[i]),"Pack and Go failed for "+dest[i]);
        sw.CloseDoc(drawing.GetTitle());
        Require(sw.GetDocumentCount()==0,"Close remaining master documents before retrying.");
    }

    void Equations(ModelDoc2 doc, Inputs input, bool write)
    {
        var eq=doc.GetEquationMgr();
        var values=input.Values();
        var globals=Enumerable.Range(0,eq.GetCount()).Where(i=>eq.get_GlobalVariable(i))
            .ToDictionary(i=>eq.get_Equation(i).Split('=')[0].Trim().Trim('"'),i=>i,StringComparer.OrdinalIgnoreCase);
        log("Globals: "+string.Join(", ",globals.Keys));
        var missing=Names.Where(n=>!globals.ContainsKey(n)).ToArray();
        Require(missing.Length==0,"Missing globals: "+string.Join(", ",missing)+". See Generation.log for detected names.");
        for(int i=0;i<Names.Length;i++)
        {
            int index=globals[Names[i]];
            var lhs=eq.get_Equation(index).Split('=')[0].Trim();
            string rhs=values[i]+(i<4?"mm":"");
            if(write)
            {
                log(lhs+" = "+rhs);
                eq.set_Equation(index,lhs+" = "+rhs);
            }
            else
            {
                var actual=Regex.Replace(eq.get_Equation(index).Split('=')[1],@"\s","");
                Require(Same(actual,rhs) || (i<4 && actual==values[i].ToString() && doc.GetUnits() is int[] u && u[0]==(int)swLengthUnit_e.swMM),
                    "Equation readback failed for "+lhs+" expected "+rhs+" found "+actual);
            }
        }
        eq.EvaluateAll();
        for(int i=0;i<eq.GetCount();i++)
        {
            var evaluated=eq.get_Value(i);
            Require(eq.Status!=-1 && double.IsFinite(evaluated),"Unevaluated equation: "+eq.get_Equation(i));
        }
    }

    void Save(ModelDoc2 doc)
    {
        int errors=0,warnings=0;
        Require(doc.ForceRebuild3(false),"Rebuild failed for "+doc.GetTitle());
        var ok=doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent | (int)swSaveAsOptions_e.swSaveAsOptions_SaveReferenced,ref errors,ref warnings);
        log($"Save {doc.GetTitle()} errors {errors}, warnings {warnings}");
        Require(ok && errors==0,"Save failed for "+doc.GetTitle());
    }

    public void Build(string archive,string folder,string code,Inputs input)
    {
        string source=Path.Combine(Path.GetTempPath(),"VLAF-"+Guid.NewGuid().ToString("N"));
        Master.Extract(archive,source);
        log("Working master "+source);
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
            Equations(doc,input,true);
            Save(doc);
            sw.CloseDoc(doc.GetTitle());
            Require(sw.GetDocumentCount()==0,"Close remaining output documents and retry.");
            doc=Open(assembly);
            CheckReferences(doc,folder);
            Equations(doc,input,false);
            var drawing=Open(Path.Combine(folder,code+".SLDDRW"));
            CheckReferences(drawing,folder,assembly);
            Save(drawing);
            CheckReferences(drawing,folder,assembly);
            sw.CloseDoc(drawing.GetTitle());
            sw.CloseDoc(doc.GetTitle());
        }
        finally
        {
            sw.SetCurrentWorkingDirectory(previous);
            if(sw.GetDocumentCount()==0) Directory.Delete(source,true);
        }
    }
}
