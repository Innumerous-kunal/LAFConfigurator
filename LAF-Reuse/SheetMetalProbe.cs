using System;
using System.IO;
using System.Runtime.InteropServices;
using EPDM.Interop.epdm;
using SolidWorks.Interop.sldworks;
using LAFConfigurator.Services.Reuse;

internal static class SheetMetalProbe
{
    // Attach only to the running instance. Never launch, open, close, rebuild or save.
    [DllImport("oleaut32.dll", PreserveSig = false)]
    private static extern void GetActiveObject(ref Guid clsid, IntPtr reserved,
        [MarshalAs(UnmanagedType.IUnknown)] out object instance);

    private static void RequireCurrent(IEdmFile5 file, IEdmFolder5 parent, int version,
        ModelDoc2 model, string config, string path)
    {
        file.Refresh();
        if (file.IsLocked || version < 1 || file.CurrentVersion != version ||
            VaultListing.LocalVersion(file, parent) != version)
            throw new InvalidOperationException("Use a checked-in part with the current local version.");
        if (model.GetSaveFlag() || model.Extension.NeedsRebuild2 != 0 ||
            model.ConfigurationManager.ActiveConfiguration.Name != config ||
            !String.Equals(model.GetPathName(), path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Model is modified, needs a rebuild or changed during inspection.");
    }

    private static double Thickness(ModelDoc2 model)
    {
        var features = model.FeatureManager.GetFeatures(false) as object[];
        if (features == null) throw new InvalidOperationException("Cannot read features.");
        double? value = null;
        foreach (Feature feature in features)
        {
            string type = feature.GetTypeName2();
            if (type != "SheetMetal" && type != "FlatPattern") continue;
            if (feature.IsSuppressed()) continue;
            if (type == "FlatPattern") throw new InvalidOperationException("Select a folded configuration.");
            var data = feature.GetDefinition() as SheetMetalFeatureData;
            if (data == null) throw new InvalidOperationException("Unreadable sheet metal definition.");
            double t = data.Thickness;
            if (!double.IsFinite(t) || t <= 0 || (value.HasValue && Math.Abs(value.Value - t) > 1e-9))
                throw new InvalidOperationException("Invalid or conflicting sheet thickness.");
            value = t;
        }
        return value ?? throw new InvalidOperationException("No active SheetMetal thickness found.");
    }

    private static double Extreme(Body2 body, int axis, int sign)
    {
        if (!body.GetExtremePoint(axis == 0 ? sign : 0, axis == 1 ? sign : 0,
            axis == 2 ? sign : 0, out double x, out double y, out double z))
            throw new InvalidOperationException("Cannot determine body extent.");
        return axis == 0 ? x : axis == 1 ? y : z;
    }

    private static double SpanMm(Body2 body, int axis)
    {
        double span = (Extreme(body, axis, 1) - Extreme(body, axis, -1)) * 1000;
        if (!double.IsFinite(span) || span <= 0) throw new InvalidOperationException("Invalid body extent.");
        return span;
    }

    private static void PrintTags(ModelDoc2 model, string config)
    {
        foreach (string scope in new[] { config, "" })
        {
            var manager = model.Extension.get_CustomPropertyManager(scope);
            foreach (string name in new[] { "INN_GENERATED", "INN_MACHINE", "INN_COMPONENT",
                "INN_TYPE", "INN_MATERIAL", "INN_FINISH", "INN_SPEC", "INN_REUSE_KEY", "Finish" })
            {
                manager.Get6(name, true, out string raw, out string resolved, out bool valid, out bool linked);
                if (!String.IsNullOrWhiteSpace(raw) || !String.IsNullOrWhiteSpace(resolved))
                    Console.WriteLine("{0} {1}: {2}", scope == "" ? "Document" : scope, name,
                        valid ? resolved : raw + " [unresolved]");
            }
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        string stage = "Attach to SOLIDWORKS";
        try
        {
            Guid id = Type.GetTypeFromProgID("SldWorks.Application", true).GUID;
            GetActiveObject(ref id, IntPtr.Zero, out object instance);
            var model = ((ISldWorks)instance).ActiveDoc as ModelDoc2;
            if (model == null || !(model is PartDoc part))
                throw new InvalidOperationException("Activate a saved folded sheet metal part in SOLIDWORKS.");
            string path = model.GetPathName();
            if (!Path.IsPathFullyQualified(path) ||
                !String.Equals(Path.GetExtension(path), ".SLDPRT", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Expected a saved .SLDPRT in the vault.");
            string config = model.ConfigurationManager.ActiveConfiguration.Name;
            Console.WriteLine("Part: {0} | Configuration: {1}", Path.GetFileName(path), config);
            stage = "Vault lookup";
            IEdmVault5 vault = new EdmVault5();
            vault.LoginAuto("INNUMAEOURS", 0);
            if (!vault.IsLoggedIn) throw new InvalidOperationException("Vault login failed.");
            var file = vault.GetFileFromPath(path, out IEdmFolder5 folder);
            if (file == null || folder == null) throw new InvalidOperationException("Part not resolved in vault.");
            int version = file.CurrentVersion;
            RequireCurrent(file, folder, version, model, config, path);
            string scope = args.Length == 0 ? "@" : args[0];
            string number = VaultListing.ReadNumber(file, path, scope);
            bool identity = !String.IsNullOrWhiteSpace(number) &&
                String.Equals(number, Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase);
            Console.WriteLine("Vault ID: {0} | Version: {1} | Part number ({2}): {3} | Match: {4}",
                file.ID, version, scope, number, identity);
            stage = "Body check";
            var bodies = part.GetBodies2(0, false) as object[];
            Console.WriteLine("Solid bodies including hidden: " + (bodies?.Length ?? 0));
            if (bodies == null || bodies.Length != 1 || !(bodies[0] is Body2 body) || !body.IsSheetMetal())
                throw new InvalidOperationException("Expected a single native sheet metal solid.");
            stage = "Sheet metal definition";
            Console.WriteLine("Thickness (mm): {0:G10}", Thickness(model) * 1000);
            stage = "Folded dimensions";
            Console.WriteLine("Model X/Y/Z (mm): {0:G10} x {1:G10} x {2:G10}",
                SpanMm(body, 0), SpanMm(body, 1), SpanMm(body, 2));
            var mass = body.GetMassProperties(1.0) as double[];
            if (mass == null || mass.Length < 5 || !double.IsFinite(mass[3]) || !double.IsFinite(mass[4]) ||
                mass[3] <= 0 || mass[4] <= 0) throw new InvalidOperationException("Invalid body properties.");
            Console.WriteLine("Volume (mm^3): {0:G12} | Surface area (mm^2): {1:G12}", mass[3]*1e9, mass[4]*1e6);
            stage = "Material and cached properties";
            string material = body.GetMaterialPropertyName(config, out string database);
            if (String.IsNullOrWhiteSpace(material))
                material = part.GetMaterialPropertyName2(config, out database);
            Console.WriteLine("Material: {0} | Database: {1}", material, database);
            PrintTags(model, config);
            stage = "Final checks";
            RequireCurrent(file, folder, version, model, config, path);
            if (!identity || String.IsNullOrWhiteSpace(material))
                throw new InvalidOperationException("Check Part number against filename and confirm assigned material.");
            Console.WriteLine("PASS Sheet metal extraction only. No approval or reuse decision.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("REVIEW {0} (0x{1:X8}): {2}", stage, ex.HResult, ex.Message);
            return 1;
        }
    }
}
