using System;
using System.IO;
using System.Reflection;

namespace LAFConfigurator.Services.Infrastructure
{
    /// <summary>
    /// Loads EPDM.Interop.epdm from the SOLIDWORKS PDM INSTALLATION on this machine instead of a
    /// copy shipped beside the exe. The csproj references it with Copy Local = false, so it is NOT
    /// in the output folder; when the CLR cannot bind it (it is not in the GAC, or the machine's
    /// PDM is a different version than the app was built against), this resolver finds it under the
    /// standard install folders and loads it. That way the app always uses the interop that matches
    /// the installed PDM / the vault it talks to.
    ///
    /// It targets ONLY EPDM.Interop.epdm (returns null for anything else), and uses
    /// Assembly.LoadFrom on a real file - which preserves the COM marshaling that fixed check-in
    /// (unlike loading from an in-memory byte[]). Safe/no-op on a machine without PDM: the assembly
    /// is never requested there, so the resolver never fires.
    /// </summary>
    public static class PdmAssemblyResolver
    {
        private const string AssemblyShortName = "EPDM.Interop.epdm";

        // The two standard SOLIDWORKS PDM install locations (same paths the csproj probes at
        // build time). Override order: first existing wins.
        private static readonly string[] Candidates =
        {
            @"C:\Program Files\SOLIDWORKS PDM\EPDM.Interop.epdm.dll",
            @"C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS PDM\EPDM.Interop.epdm.dll",
        };

        private static readonly object _gate = new object();
        private static bool _installed;

        public static void Install()
        {
            if (_installed) return;
            lock (_gate)
            {
                if (_installed) return;
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                _installed = true;
            }
        }

        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string name;
            try { name = new AssemblyName(args.Name).Name; }
            catch { return null; }

            if (!string.Equals(name, AssemblyShortName, StringComparison.OrdinalIgnoreCase))
                return null;   // not ours - let the CLR keep looking

            foreach (string path in Candidates)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        LoggerService.Log("PdmAssemblyResolver",
                            "Loading EPDM.Interop.epdm from the SOLIDWORKS PDM installation: " + path);
                        return Assembly.LoadFrom(path);
                    }
                }
                catch (Exception ex)
                {
                    LoggerService.Warning("PdmAssemblyResolver",
                        "Could not load EPDM.Interop.epdm from '" + path + "' (" + ex.Message + "); trying the next location.");
                }
            }

            LoggerService.Error("PdmAssemblyResolver",
                "EPDM.Interop.epdm was requested but not found in any SOLIDWORKS PDM install folder " +
                "(" + string.Join(" ; ", Candidates) + "). Is SOLIDWORKS PDM installed on this machine?");
            return null;
        }
    }
}
