using System;
using System.Collections.Generic;
using LAFConfigurator.Services.Reuse;
class Tests
{
    static Part Make(string machine="LAF") {var part = new Part{
        Machine=machine,Component="Panel",Material="SS304",Finish="2B",Specification="RevA|1.5|LH",
        Configuration="Default",Generated=true,Manufactured=true,FileName="001.SLDPRT",PartNumber="001",
        Drawing="001.SLDDRW",VaultIdentity="Test/12",Version="2",DrawingVersion="3",CurrentVerified=true,
        DrawingCurrentVerified=true,Approved=true,DrawingApproved=true,DrawingReferencesPart=true};
        part.RequiredInputs=new[]{"LENGTH_MM","WIDTH_MM","THICKNESS_MM","HAND","HOLES"};
        part.SetNumber("LENGTH_MM",1200m);
        part.SetNumber("WIDTH_MM",600m);
        part.SetNumber("THICKNESS_MM",1.50m);
        part.Inputs.Add("HAND","LH");
        part.SetNumber("HOLES",6);
        return part;
    }
    static IEnumerable<Part> BrokenSearch(){
        yield return Make();
        throw new Exception("Unavailable");
    }
    static void Test(Outcome expected,Part[] candidates,bool complete=true){
        var d=ManufacturedReuse.Decide(Make(),candidates,complete);
        if(d.Action!=expected)throw new Exception(d.Reason);
        Console.WriteLine("PASS "+d.Action+" "+d.Reason);
    }
    static void Main(){
        Test(Outcome.Reuse,new[]{Make("FFU")});
        Test(Outcome.Review,new[]{Make(),Make()});
        Test(Outcome.Review,new Part[0],false);
        Test(Outcome.RequestCode,new Part[0]);
        var a=Make();a.Inputs.Remove("WIDTH_MM");Test(Outcome.Review,new[]{a});
        a=Make();a.Inputs["LENGTH_MM"]="1200.01";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.DrawingApproved=false;Test(Outcome.Review,new[]{a});
        a=Make();a.PartNumber="999";Test(Outcome.Review,new[]{a});
        a=Make();a.Finish="BA";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.Material="SS316";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.Generated=false;Test(Outcome.RequestCode,new[]{a});
        a=Make();a.CheckedOut=true;Test(Outcome.Review,new[]{a});
        a=Make();a.CurrentVerified=false;Test(Outcome.Review,new[]{a});
        a=Make();a.Inputs["HAND"]="RH";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.Inputs["HOLES"]="8";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.Inputs["THICKNESS_MM"]="2";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.Inputs.Add("EXTRA","1");Test(Outcome.Review,new[]{a});
        a=Make();a.Inputs.Remove("THICKNESS_MM");a.SetNumber("THICKNESS_MM",1.5m);Test(Outcome.Reuse,new[]{a});
        a=Make();a.Configuration="Other";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.Inputs.Remove("HAND");
        if(ManufacturedReuse.Decide(a,new Part[0],true).Action!=Outcome.Review)throw new Exception("Incomplete request");
        var tags=Make().Tags();
        if(tags["INN_INPUT_THICKNESS_MM"]!="1.5" || tags["INN_REUSE_KEY"]!=Make("FFU").Key)throw new Exception("Tags");
        var failure=ManufacturedReuse.Decide(Make(),BrokenSearch(),true);
        if(failure.Action!=Outcome.Review)throw new Exception("Search failure");
        Console.WriteLine("PASS Search failure held for review");
        Console.WriteLine("All 22 reuse decision tests passed.");
    }
}
