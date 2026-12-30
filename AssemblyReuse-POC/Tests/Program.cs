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
    if(args.Length>0)
    {
        var extracted=Path.Combine(root,"Master");
        Master.Extract(args[0],extracted);
        Check(Directory.GetFiles(extracted).Length==27,"Original ZIP verified and extracted");
    }
    Console.WriteLine($"{checks} checks passed.");
}
finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
