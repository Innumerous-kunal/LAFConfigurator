using System;
using System.IO;
using EPDM.Interop.epdm;
using LAFConfigurator.Services.Reuse;

internal static class VaultProbe
{
    private static int Scan(IEdmVault5 vault, string expectedPath, string config)
    {
        string root = Path.GetDirectoryName(expectedPath);
        var folder = vault.GetFolderFromPath(root);
        var search = VaultListing.CreatePartSearch(vault, folder);
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Console.WriteLine("Recursive search: " + root);
        Console.WriteLine("Relative path | Part number (" + config + ") | Version | State | Checked out | Filename match");
        int total = 0, missing = 0, mismatch = 0, errors = 0, locked = 0;
        bool found = false;
        for (var row = search.GetFirstResult(); row != null; row = search.GetNextResult())
        {
            string path = Path.GetFullPath(row.Path);
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetExtension(path), ".sldprt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected result outside the part search: " + path);
            total++;
            string relative = path.Substring(prefix.Length);
            try
            {
                IEdmFolder5 parent;
                var file = vault.GetFileFromPath(path, out parent);
                if (file == null || parent == null)
                    throw new InvalidOperationException("Cannot resolve PDM record");
                if (String.Equals(path, expectedPath, StringComparison.OrdinalIgnoreCase))
                    found = true;
                int version = file.CurrentVersion;
                string state = file.CurrentState?.Name ?? "[unknown]";
                bool checkout = file.IsLocked;
                if (checkout) locked++;
                string number = VaultListing.ReadNumber(file, path, config);
                string match = "YES";
                if (String.IsNullOrWhiteSpace(number))
                {
                    missing++;
                    number = "[missing]";
                    match = "UNKNOWN";
                }
                else if (!String.Equals(number, Path.GetFileNameWithoutExtension(file.Name),
                    StringComparison.OrdinalIgnoreCase))
                {
                    mismatch++;
                    match = "NO";
                }
                Console.WriteLine("{0} | {1} | {2} | {3} | {4} | {5}",
                    relative, number, version, state, checkout, match);
            }
            catch (Exception ex)
            {
                errors++;
                Console.WriteLine("ERROR {0} (0x{1:X8}): {2}", relative, ex.HResult, ex.Message);
            }
        }
        Console.WriteLine("Parts: {0} | Missing numbers: {1} | Mismatches: {2} | Checked out: {3} | Errors: {4}",
            total, missing, mismatch, locked, errors);
        Console.WriteLine("Expected part: {0} | {1}", Path.GetFileName(expectedPath), found ? "FOUND" : "NOT FOUND");
        Console.WriteLine("Visibility test only. No reuse or numbering decision.");
        return found && errors == 0 && missing == 0 && mismatch == 0 ? 0 : 1;
    }

    [STAThread]
    static int Main(string[] args)
    {
        string stage = "Input";
        try
        {
            Console.WriteLine("Read-only PDM check for INNUMAEOURS");
            bool scan = args.Length > 0 && args[0] == "--scan";
            if (scan) args = args[1..];
            if (scan) Console.WriteLine("The search covers the part's parent folder and its subfolders.");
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
            if (scan)
            {
                stage = "Recursive folder search";
                return Scan(vault, Path.GetFullPath(path), config);
            }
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
