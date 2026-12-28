using System;
using System.IO;
using EPDM.Interop.epdm;
using LAFConfigurator.Services.Reuse;

internal static class VaultProbe
{
    [STAThread]
    static int Main(string[] args)
    {
        string stage = "Input";
        try
        {
            Console.WriteLine("Read-only PDM check for INNUMAEOURS");
            if (args.Length == 0) Console.Write("Paste the full local vault path to a .SLDPRT and press Enter: ");
            string path = (args.Length == 0 ? Console.ReadLine() : args[0]) ?? "";
            path = path.Trim().Trim('"');
            string config = args.Length > 1 ? args[1].Trim() : "@";
            if (!Path.IsPathFullyQualified(path) || config.Length == 0 ||
                !String.Equals(Path.GetExtension(path), ".sldprt", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected a full .SLDPRT path and a nonempty card configuration.");

            stage = "LoginAuto";
            IEdmVault5 vault = new EdmVault5();
            vault.LoginAuto("INNUMAEOURS", 0);
            if (!vault.IsLoggedIn) throw new InvalidOperationException("Login failed");
            Console.WriteLine("Vault: " + vault.Name);
            stage = "GetFileFromPath";
            IEdmFolder5 parent;
            IEdmFile5 file = vault.GetFileFromPath(path, out parent);
            if (file == null || parent == null)
                throw new InvalidOperationException("File not resolved. Verify the vault view, path and access.");
            int version = file.CurrentVersion;
            Console.WriteLine("File: {0}  ID: {1}  Version: {2}", file.Name, file.ID, version);
            stage = "Workflow state";
            Console.WriteLine("State: {0}  Checked out: {1}", file.CurrentState?.Name, file.IsLocked);
            stage = "Part number (" + config + ")";
            string number = VaultListing.ReadNumber(file, path, config);
            Console.WriteLine("{0}: {1}", stage, number.Length == 0 ? "[missing]" : number);
            stage = "Version check";
            file.Refresh();
            int local = VaultListing.LocalVersion(file, parent);
            Console.WriteLine("Local version: " + local);
            stage = "Card identity";
            if (number.Length == 0 || !String.Equals(number, Path.GetFileNameWithoutExtension(file.Name),
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Check the card configuration and filename against Part number.");
            stage = "Version check";
            if (file.IsLocked || version < 1 || version != file.CurrentVersion || local != version)
                throw new InvalidOperationException("Check checkout status and cached version.");
            Console.WriteLine("PASS File identity and version only. Reuse has not been approved.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("REVIEW {0} (0x{1:X8}): {2}", stage, ex.HResult, ex.Message);
            return 1;
        }
    }
}
