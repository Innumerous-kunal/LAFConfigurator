using System;
using System.Collections.Generic;
using LAFConfigurator.Services.Reuse;
class Tests
{
    static Part Make(string machine="LAF") {return new Part{
        Machine=machine,Component="Panel",Material="SS304",Finish="2B",Specification="RevA|1.5|LH",
        Configuration="Default",Generated=true,Manufactured=true,FileName="001.SLDPRT",PartNumber="001",
        Drawing="001.SLDDRW",VaultIdentity="Test/12",Version="2",DrawingVersion="3",CurrentVerified=true,
        DrawingCurrentVerified=true,Approved=true,DrawingApproved=true,DrawingReferencesPart=true};}
    static void Test(Outcome expected,Part[] candidates,bool complete=true,Geometry geometry=Geometry.Same){
        var d=ManufacturedReuse.Decide(Make(),candidates,complete,(a,b)=>geometry);
        if(d.Action!=expected)throw new Exception(d.Reason);
        Console.WriteLine("PASS "+d.Action+" "+d.Reason);
    }
    static void Main(){
        Test(Outcome.Reuse,new[]{Make("FFU")});
        Test(Outcome.Review,new[]{Make(),Make()});
        Test(Outcome.Review,new Part[0],false);
        Test(Outcome.RequestCode,new Part[0]);
        Test(Outcome.Review,new[]{Make()},true,Geometry.Unknown);
        Test(Outcome.RequestCode,new[]{Make()},true,Geometry.Different);
        var a=Make();a.DrawingApproved=false;Test(Outcome.Review,new[]{a});
        a=Make();a.PartNumber="999";Test(Outcome.Review,new[]{a});
        a=Make();a.Finish="BA";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.Material="SS316";Test(Outcome.RequestCode,new[]{a});
        a=Make();a.Generated=false;Test(Outcome.RequestCode,new[]{a});
        a=Make();a.CheckedOut=true;Test(Outcome.Review,new[]{a});
        a=Make();a.CurrentVerified=false;Test(Outcome.Review,new[]{a});
        var failure=ManufacturedReuse.Decide(Make(),new[]{Make()},true,(x,y)=>{throw new Exception("Unavailable");});
        if(failure.Action!=Outcome.Review)throw new Exception("Search failure");
        Console.WriteLine("PASS Search failure held for review");
        Console.WriteLine("All 14 reuse decision tests passed.");
    }
}
