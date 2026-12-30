using System.Text.Json;
using System.Text.Json.Nodes;

string root=Path.Combine(Path.GetTempPath(),"VLAF-test-"+Guid.NewGuid().ToString("N"));
var db=new Catalog(root);
int checks=0;
void Check(bool ok,string test)
{
    if(!ok) throw new Exception(test);
    Console.WriteLine("PASS "+test);
    checks++;
}
void Fake(string dir,string code)
{
    foreach(var ext in new[]{".SLDASM",".SLDDRW"}) File.WriteAllText(Path.Combine(dir,code+ext),"test");
}
void Forbidden(string dir,string code) => throw new Exception("Unexpected CAD call");
Inputs a=new(1200,600,600,750,100,800,5);
try
{
    Check(db.Scan().Rows.Count==0,"Empty history");
    Check(db.Generate(a,"WO-101",Fake).Created.EndsWith("VLAF-001"),"New assembly");
    Check(db.Generate(a with{Width=1500},"WO-102",Fake).Created.EndsWith("VLAF-002"),"Second assembly");
    Check(db.Generate(a,"WO-103",Forbidden).Matches.Single().Code=="VLAF-001","Work order ignored, no CAD");
    foreach(var changed in new[]{a with{Width=1201},a with{Depth=601},a with{Height=601},a with{SurfaceHeight=751},
        a with{Velocity=101},a with{Volume=801},a with{Cleanliness=6}})
        Check(db.Scan().Matches(changed).Length==0,"One input changed "+changed);
    var settings=new VaultSettings("Trial",db.Records,db.Generated,root);
    Check(settings.Stage(root)!=(settings with { Name="Other" }).Stage(root),"Separate staging per vault");
    var reader=new TrialReader();
    var pdm=new VaultSearch(reader);
    Inventory Trial() => pdm.Scan(settings,new([],[]));
    var trace=new List<string>();
    var scanned=Trial();
    Check(scanned.Issues.Count==0 && scanned.Rows.Count==2,"Vault JSON linked to assemblies");
    Check(scanned.Matches(a,trace.Add).Single().Code=="VLAF-001" && trace.Count==7 && trace[0]=="Width 1","Continue through all fields for one candidate");
    trace.Clear();
    Check(scanned.Matches(a with{Depth=601},trace.Add).Length==0 && trace.Count==2,"Stop when last candidate eliminated");
    Check(scanned.Rows.Count==2 && scanned.Matches(a).Length==1,"Candidates reset on each search");
    var local=new Catalog(Path.Combine(root,"Empty"));
    Check(local.Generate(a,"WO-300",Forbidden,Trial).Matches.Length==1,"Vault match stops CAD on final recheck");
    reader.Locked=true;
    try { local.Generate(a with{Width=1550},"WO-301",Forbidden,Trial); throw new Exception("Locked record accepted"); }
    catch(InvalidDataException) { Check(true,"Locked JSON blocks generation"); }
    reader.Locked=false;
    reader.HideAssembly=true;
    Check(Trial().Issues.Count>0,"Missing assembly blocks search completeness");
    reader.HideAssembly=false;
    reader.Fail=true;
    try { local.Generate(a,"WO-302",Forbidden,Trial); throw new Exception("Offline vault accepted"); }
    catch(IOException) { Check(true,"No local fallback when vault unavailable"); }
    reader.Fail=false;
    Check(pdm.Scan(settings,db.Scan()).Rows.Count==2,"Reconcile identical staged copies");
    Check(local.Generate(a with{Width=1300},"WO-303",Fake,Trial).Created.EndsWith("VLAF-003"),"Skip existing vault codes during local generation");
    var path=Path.Combine(db.Records,"VLAF-001.json");
    var json=JsonNode.Parse(File.ReadAllText(path)).AsObject();
    var original=json["Inputs"];
    json.Remove("Inputs");
    json.Insert(0,"Inputs",original);
    File.WriteAllText(path,json.ToJsonString());
    Check(db.Scan().Matches(a).Length==1,"JSON ordering and whitespace ignored");
    // Simulate an additional record that already exists in the local catalog.
    var folder=Directory.CreateDirectory(Path.Combine(db.Generated,"VLAF-003")).FullName;
    Fake(folder,"VLAF-003");
    json["Code"]="VLAF-003";
    json["WorkOrder"]="WO-104";
    File.WriteAllText(Path.Combine(db.Records,"VLAF-003.json"),json.ToJsonString());
    Check(db.Generate(a,"WO-105",Forbidden).Matches.Length==2,"Every match returned, no generation");
    var valid=File.ReadAllText(path);
    foreach(var bad in new[]{"{",valid.Replace("\"Schema\":1","\"Schema\":2"),valid.Replace("\"Depth\":600,",""),
        valid.Replace("\"Depth\":600","\"Depth\":600,\"Depth\":600"),valid.Replace("\"Depth\":600","\"Depth\":600,\"Other\":1")})
    {
        File.WriteAllText(path,bad);
        try { db.Generate(a with{Width=1600},"WO-106",Forbidden); throw new Exception("Expected block"); }
        catch(InvalidDataException) { Check(db.Scan().Issues.Count==1,"Rejected invalid record"); }
    }
    File.WriteAllText(path,valid);
    try { db.Generate(a with{Width=1600},"WO-106",(_,_)=>throw new IOException("Simulated failure")); }
    catch(IOException) {}
    Check(db.Scan().Rows.Count==3 && !File.Exists(Path.Combine(db.Records,"VLAF-004.json")),"Failed build cannot publish JSON");
    File.Delete(Path.Combine(folder,"VLAF-003.SLDASM"));
    Check(db.Scan().Issues.Count==1 && db.Scan().Matches(a).Length==1,"Missing assembly flagged");
    File.Delete(path);
    Check(db.Scan().Issues.Count==2,"Orphan directory flagged");
    var source=Path.Combine(root,"Skeleton files");
    try { Master.Validate(source); throw new Exception("Expected missing folder error"); }
    catch(DirectoryNotFoundException) { Check(!Directory.Exists(source),"Missing source is never created"); }
    Directory.CreateDirectory(source);
    var stem=Path.Combine(source,Master.Name);
    File.WriteAllText(stem+".SLDASM","assembly");
    try { Master.Validate(source); throw new Exception("Expected missing drawing error"); }
    catch(FileNotFoundException e) { Check(e.FileName==stem+".SLDDRW","Missing drawing identified"); }
    File.WriteAllText(stem+".SLDDRW","");
    try { Master.Validate(source); throw new Exception("Expected empty drawing error"); }
    catch(InvalidDataException) { Check(true,"Empty drawing rejected"); }
    File.WriteAllText(stem+".SLDDRW","drawing");
    Check(Master.Validate(source)==source && File.ReadAllText(stem+".SLDASM")=="assembly","Read source in place");
    var part=Path.Combine(Directory.CreateDirectory(Path.Combine(source,"Parts")).FullName,"part.SLDPRT");
    File.WriteAllText(part,"part");
    Check(Master.ContainsFile(source,part),"Nested component accepted");
    var outside=Path.Combine(source+" old","part.SLDPRT");
    Directory.CreateDirectory(source+" old");
    File.WriteAllText(outside,"another part");
    Check(!Master.ContainsFile(source,outside),"External sibling rejected");
    Check(Master.AssemblyPath(source)==stem+".SLDASM","Assembly is the source document");
    Master.CheckPackList(source,[part,stem+".sldasm",stem+".slddrw"]);
    Check(true,"Pack list contains master assembly and drawing");
    try { Master.CheckPackList(source,[stem+".SLDASM", Path.Combine(source,"VLAF500.SLDDRW")]); throw new Exception("Wrong drawing accepted"); }
    catch(InvalidDataException) { Check(true,"Unrelated drawing cannot replace the skeleton drawing"); }
    var gauge=Path.Combine(root,"3D models","Magnehelic","Magnehelic 2001-LT.SLDPRT");
    Directory.CreateDirectory(Path.GetDirectoryName(gauge));
    File.WriteAllText(gauge,"gauge");
    string[] sources=[stem+".SLDASM",stem+".SLDDRW",part,gauge];
    var planned=Master.PlanPack(source,sources,folder,"VLAF-006");
    Check(planned[3]==Path.Combine(folder,Path.GetFileName(gauge)),"Pack external gauge into generated folder");
    Check(planned[0]==Path.Combine(folder,"VLAF-006.SLDASM") && planned[1]==Path.Combine(folder,"VLAF-006.SLDDRW"),"Rename master pair");
    Check(!Master.ContainsFile(folder,gauge),"Generated assembly cannot retain external gauge link");
    try { Master.PlanPack(source,[..sources,outside],folder,"VLAF-006"); throw new Exception("Duplicate basename accepted"); }
    catch(InvalidDataException) { Check(true,"Prevent flattened filename collision"); }
    File.Delete(gauge);
    try { Master.PlanPack(source,sources,folder,"VLAF-006"); throw new Exception("Missing gauge accepted"); }
    catch(FileNotFoundException e) { Check(e.FileName==gauge,"Report missing source by exact path"); }
    if(args.Length>0)
    {
        var actual=Master.Validate(args[0]);
        Check(Master.ContainsFile(actual,Path.Combine(actual,Master.Name+".SLDASM")),"Supplied folder passes preflight");
    }
    Console.WriteLine($"{checks} checks passed.");
}
finally { if(Directory.Exists(root)) Directory.Delete(root,true); }

class TrialReader : IVaultReader
{
    public bool Locked,HideAssembly,Fail;
    public IEnumerable<VaultFile> Find(string directory,string pattern)
    {
        if(Fail) throw new IOException("Simulated vault outage");
        var json=pattern=="*.json";
        if(!json && HideAssembly) return [];
        return Directory.EnumerateFiles(directory, json ? "*.json" : "*.SLDASM", SearchOption.AllDirectories)
            .Select((path,index)=>new VaultFile(path,index+1,1,json && Locked));
    }
    public byte[] ReadJson(VaultFile file)=>File.ReadAllBytes(file.Path);
}
