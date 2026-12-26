using System;
using SolidWorks.Interop.sldworks;
namespace LAFConfigurator.Services.Reuse
{
    public static class SolidBodyCheck
    {
        // Read-only. Caller must load the verified versions and select the correct configurations.
        public static Geometry Compare(ModelDoc2 a, string configA, ModelDoc2 b, string configB)
        {
            try
            {
                if (a==null || b==null || String.IsNullOrWhiteSpace(configA) || String.IsNullOrWhiteSpace(configB)
                    || a.ConfigurationManager.ActiveConfiguration.Name!=configA
                    || b.ConfigurationManager.ActiveConfiguration.Name!=configB) return Geometry.Unknown;
                // swSolidBody = 0. Include hidden solids. Multi-body needs a shared-transform check.
                var aa=((PartDoc)a).GetBodies2(0,false) as object[];
                var bb=((PartDoc)b).GetBodies2(0,false) as object[];
                if (aa==null || bb==null || aa.Length!=1 || bb.Length!=1) return Geometry.Unknown;
                MathTransform t;
                if(!((Body2)aa[0]).GetCoincidenceTransform2(bb[0],out t)) return Geometry.Different;
                var m=t?.ArrayData as double[];
                if(m==null || m.Length<13) return Geometry.Unknown;
                for(int i=0;i<13;i++) if(double.IsNaN(m[i])||double.IsInfinity(m[i]))return Geometry.Unknown;
                double det=m[0]*(m[4]*m[8]-m[5]*m[7])-m[1]*(m[3]*m[8]-m[5]*m[6])+m[2]*(m[3]*m[7]-m[4]*m[6]);
                if(!(Math.Abs(det-1)<1e-8 && Math.Abs(m[12]-1)<1e-8))return Geometry.Unknown;
                // Do not replace a component blindly when the mating coordinate frame differs.
                for(int i=0;i<12;i++) if(Math.Abs(m[i]-(i==0||i==4||i==8?1:0))>1e-9)return Geometry.Unknown;
                return Geometry.Same;
            }
            catch(Exception) { return Geometry.Unknown; }
        }
    }
}
