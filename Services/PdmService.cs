using ClosedXML;
using EPDM.Interop.epdm;
using LAFConfigurator.Models;
using LAFConfigurator.Services;
using LAFConfigurator.Services.Infrastructure;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

public class PdmService : LAFConfigurator.Services.IPdmService
{
    //private IEdmVault7 _vault;

    //public IEdmVault7 Vault
    //{
    //    get
    //    {
    //        return _vault;
    //    }
    //}

    public string VaultName
    {
        get
        {
            return _vault?.Name;
        }
    }

    private IEdmVault21 _vault;

    public IEdmVault21 Vault
    {
        get
        {
            return _vault;
        }
    }

    /// <summary>Local path of the vault view root (e.g. "C:\NKP"); null if unavailable.</summary>
    public string VaultRootPath
    {
        get
        {
            try { return _vault?.RootFolder?.LocalPath; }
            catch { return null; }
        }
    }

    /// <summary>
    /// The PDM user this API session is running as. The add-in inside SOLIDWORKS
    /// checks files out as the vault view user; if that differs from this one,
    /// UnlockFile fails with 0x80040203 ("you don't have permission").
    /// </summary>
    public string LoggedInUserName
    {
        get;
        private set;
    }

   

    public bool Login(AppSettings settings)
    {
        try
        {

            LoggerService.Log("PdmService", "Starting PDM login");

            if (settings == null)
            {
                LoggerService.Warning("PdmService", "Settings are null.");
                return false;
            }

            if (settings.PDM == null)
            {
                LoggerService.Warning("PdmService", "PDM settings are null.");
                return false;
            }

            string vaultName = settings.PDM.VaultName;
            string userName = settings.PDM.UserName;
            string password = settings.PDM.Password;

            EdmVault5 vault = new EdmVault5();

            if (settings.PDM.UseAutoLogin)
            {
                // Reuses the credentials of the local vault view, which is the same
                // user the SOLIDWORKS PDM add-in checks files out as.
                vault.LoginAuto(vaultName, 0);

                LoggedInUserName = null;   // whoever owns the vault view
            }
            else
            {
                vault.Login(
                    userName,
                    password,
                    vaultName);

                LoggedInUserName = userName;
            }

            _vault = (IEdmVault21)vault;

            // Process64Bit MUST be True: PDM's file-format plugin loads in-process
            // during check-in and only exists as 64-bit ("component missing" if not).
            LoggerService.Log(
                "PdmService",
                $"Logged In = {_vault.IsLoggedIn} AutoLogin = {settings.PDM.UseAutoLogin} " +
                $"User = {LoggedInUserName ?? "(vault view user)"} " +
                $"Process64Bit = {System.Environment.Is64BitProcess}");

            ShowFileIds(settings.SourceAssemblyPath);

            return true;
        }
        catch (Exception ex)
        {
            LoggerService.Error("PdmService", ex);
            MessageBox.Show(ex.ToString());

            return false;
        }
    }

    public void ShowRootFolder()
    {
        if (_vault == null)
        {
            LoggerService.Warning("PdmService", "ShowRootFolder called when not logged in");
            return;
        }

        IEdmFolder5 root =
            _vault.RootFolder;

        MessageBox.Show(
    "Root Folder:\n" +
    _vault.RootFolder.LocalPath);

        LoggerService.Log("PdmService", "Root folder: " + root.LocalPath);

    }

    public void ShowSerialNumberSchemes()
    {
        IEdmSerNoGen7 serNo =
            (IEdmSerNoGen7)_vault.CreateUtility(
                EdmUtility.EdmUtil_SerNoGen);

        string[] names;

        serNo.GetSerialNumberNames(out names);
        LoggerService.Log("PdmService", "Serial number schemes: " + string.Join(",", names ?? new string[0]));

    }

    public string GetNextAssemblyNumber()
    {
        IEdmSerNoGen7 serNo =
            (IEdmSerNoGen7)_vault.CreateUtility(
                EdmUtility.EdmUtil_SerNoGen);

        string nextNumber =
            serNo.GenerateSerNo(
                "ASSEMBLY NUMBER");

        LoggerService.Log("PdmService", "Generated assembly number: " + nextNumber);

        return nextNumber;
    }

    /// <summary>
    /// The next bare serial from a NAMED serial-number scheme (e.g. "PART NUMBER" /
    /// "ASSEMBLY NUMBER"). The caller composes the full number by prepending category +
    /// item group + sub group. On a bad scheme name PDM throws; we log every available
    /// scheme so the Settings.json name can be corrected, then rethrow.
    /// </summary>
    public string GetNextSerial(string schemeName)
    {
        if (string.IsNullOrWhiteSpace(schemeName))
            throw new Exception("Serial scheme name is empty (set PartNumbering.PartSerialScheme / AssemblySerialScheme in Settings.json).");

        IEdmSerNoGen7 serNo =
            (IEdmSerNoGen7)_vault.CreateUtility(EdmUtility.EdmUtil_SerNoGen);

        try
        {
            string serial = serNo.GenerateSerNo(schemeName);
            LoggerService.Log("PdmService", $"Serial from scheme '{schemeName}': {serial}");
            return serial;
        }
        catch (Exception ex)
        {
            LoggerService.Error("PdmService",
                new Exception($"Could not generate a serial from scheme '{schemeName}'. " +
                    "The scheme name in Settings.json may be wrong - see the 'Available PDM serial schemes' log line.", ex));
            LogAvailableSerialSchemes();
            throw;
        }
    }

    /// <summary>Logs every serial-number scheme the vault offers (names are what GenerateSerNo expects).</summary>
    public void LogAvailableSerialSchemes()
    {
        try
        {
            IEdmSerNoGen7 serNo =
                (IEdmSerNoGen7)_vault.CreateUtility(EdmUtility.EdmUtil_SerNoGen);

            string[] names;
            serNo.GetSerialNumberNames(out names);

            LoggerService.Log("PdmService",
                "Available PDM serial schemes: " +
                ((names == null || names.Length == 0) ? "(none)" : string.Join(" | ", names)));
        }
        catch (Exception ex)
        {
            LoggerService.Warning("PdmService", "Could not list serial-number schemes: " + ex.Message);
        }
    }

    public void ShowFileIds(string filePath)
    {
        IEdmFolder5 folder;

        IEdmFile5 file =
            _vault.GetFileFromPath(
                filePath,
                out folder);

        if (file == null)
        {
            LoggerService.Warning("PdmService", "ShowFileIds - file not found: " + filePath);
            return;
        }

        LoggerService.Log("PdmService", $"File ID = {file.ID}, Folder ID = {folder.ID}, Folder Path = {folder.LocalPath}");
    }

    public bool EnsureCheckedOut(string filePath)
    {
        IEdmFolder5 folder;

        IEdmFile5 file =
            _vault.GetFileFromPath(filePath, out folder);

        if (file == null)
        {
            LoggerService.Error("PdmService", new Exception("File not found: " + filePath));
            return false;
        }

        IEdmFile10 file10 =
            (IEdmFile10)file;

        if (file10.IsLocked)
        {
            LoggerService.Log("PdmService", "File already checked out: " + filePath);
            return false;     // Already checked out
        }

        file10.LockFile(folder.ID, 0);

        LoggerService.Log("PdmService", "Checked out file: " + filePath);

        return true;          // Checked out now
    }

    /// <summary>
    /// Confirms the PDM add-in registered the newly saved file in the vault.
    /// A file written into the vault view without the add-in stays private:
    /// visible in Explorer, unknown to PDM, and impossible to check in.
    /// </summary>
    public void AssertAddedToVault(string filePath)
    {
        IEdmFolder5 folder;
        IEdmFile5 file = null;
        bool sawAccessError = false;
        string folderDir = Path.GetDirectoryName(filePath);

        // The add-in registers the file as SaveAs completes, so give it a moment
        // rather than failing on a race.
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                file = _vault.GetFileFromPath(filePath, out folder);
            }
            catch (COMException ex) when ((uint)ex.ErrorCode == 0x80040203)
            {
                // 0x80040203 on a JUST-created output folder usually means the vault view has
                // not indexed the new folder/file yet - NOT that the user lacks rights. Refresh
                // the folder and RETRY within the deadline instead of blaming permissions.
                sawAccessError = true;
                try { if (!string.IsNullOrEmpty(folderDir)) _vault.RefreshFolder(folderDir); }
                catch { /* refresh best-effort */ }

                System.Threading.Thread.Sleep(500);
                continue;
            }

            if (file != null)
                break;

            System.Threading.Thread.Sleep(500);
        }

        if (file == null)
        {
            // NON-FATAL: don't assert a rights problem - the far more common cause here is a
            // brand-new output folder the vault view has not registered yet.
            LoggerService.Warning("PdmService",
                $"Could not confirm the file is registered in the vault within 15s" +
                (sawAccessError ? " (GetFileFromPath kept returning 0x80040203 after RefreshFolder)" : "") +
                ". Most likely the new output folder is not a vault folder yet or the add-in has not " +
                "finished adding it; a rights problem is possible but less likely if manual check-in works. " +
                "Continuing - check-in is the real gate. Path: " + filePath);
            return;
        }

        LoggerService.Log(
            "PdmService",
            $"Add-in added file to vault. ID={file.ID} Locked={file.IsLocked} Path={filePath}");
    }

    /// <summary>
    /// IEdmFolder5.GetFile is documented to return null for a file the vault
    /// does not know, but some PDM versions THROW instead - 0x8004021D
    /// ("the file/key name was invalid") for an unregistered name. Normalize
    /// both behaviours to null = not in vault.
    /// </summary>
    private static IEdmFile5 TryGetFile(IEdmFolder5 folder, string fileName)
    {
        try
        {
            return folder.GetFile(fileName);
        }
        catch (COMException ex) when (
            (uint)ex.ErrorCode == 0x8004021D ||   // thrown for unknown names
            (uint)ex.ErrorCode == 0x80040202)     // file not found
        {
            return null;
        }
    }

    /// <summary>
    /// Ensures a vault file is present on the local disk. A file can exist in
    /// the vault database yet not be cached locally (never "got"); check-in of
    /// a parent assembly then fails because the file-format plugin cannot read
    /// the reference. Pulls the latest version - and, for an assembly, its
    /// whole reference tree - into the local view. Read-only get (no lock).
    /// </summary>
    public void EnsureLocalCopy(string filePath)
    {
        IEdmFolder5 folder;

        IEdmFile5 file =
            _vault.GetFileFromPath(filePath, out folder);

        if (file == null)
        {
            LoggerService.Warning("PdmService",
                "EnsureLocalCopy: path is NOT in the vault database (check the path / vault view): " + filePath);
            return;
        }

        if (File.Exists(filePath))
        {
            LoggerService.Log("PdmService", "EnsureLocalCopy: already cached locally: " + filePath);
            return;
        }

        LoggerService.Log("PdmService",
            $"EnsureLocalCopy: getting latest version from vault (ID={file.ID}) -> {filePath}");

        try
        {
            IEdmBatchGet batch =
                (IEdmBatchGet)_vault.CreateUtility(EdmUtility.EdmUtil_BatchGet);

            EdmSelItem[] items = new EdmSelItem[1];
            items[0].mlDocID = file.ID;
            items[0].mlProjID = folder.ID;

            batch.AddSelection((EdmVault5)_vault, ref items);

            // Build the reference tree so an assembly's children are fetched too.
            // Flags = 0 (get latest, no lock).
            batch.CreateTree(0, 0);

            batch.GetFiles(0, null);
        }
        catch (COMException ex)
        {
            LoggerService.Error("PdmService",
                new Exception($"EnsureLocalCopy failed. HRESULT=0x{ex.ErrorCode:X8} File={filePath}", ex));
            throw;
        }

        if (File.Exists(filePath))
            LoggerService.Log("PdmService", "EnsureLocalCopy: cached locally: " + filePath);
        else
            LoggerService.Warning("PdmService",
                "EnsureLocalCopy: file still not on disk after Get (permission or path issue): " + filePath);
    }

    /// <summary>
    /// Refreshes a folder and every sub-folder in the vault view, so files/folders created on
    /// disk this run (the output tree) become known to the vault before we build a check-in
    /// reference tree over them. Best-effort: a refresh that throws is logged, never fatal.
    /// </summary>
    private void RefreshFolderTree(string rootPath)
    {
        if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath))
            return;

        try
        {
            _vault.RefreshFolder(rootPath);

            foreach (string dir in Directory.GetDirectories(rootPath, "*", SearchOption.AllDirectories))
            {
                try { _vault.RefreshFolder(dir); }
                catch { /* one bad sub-folder must not stop the rest */ }
            }

            LoggerService.Log("PdmService", "Refreshed the vault view for the run folder tree: " + rootPath);
        }
        catch (Exception ex)
        {
            LoggerService.Warning("PdmService",
                "RefreshFolderTree before check-in failed (continuing): " + ex.Message);
        }
    }

    public void CheckIn(string filePath, string comment)
    {
        string folderPath = Path.GetDirectoryName(filePath);
        string fileName = Path.GetFileName(filePath);

        // The generated files sit in output folders CREATED THIS RUN. If the vault view has
        // not indexed them, building the reference tree below fails with E_INVALIDARG on the
        // still-unknown references. Refresh the whole run-folder tree first so every generated
        // file/folder (the master AND the change parts in sub-folders it references) is known.
        RefreshFolderTree(folderPath);

        IEdmFolder5 folder =
            _vault.GetFolderFromPath(folderPath);

        if (folder == null)
            throw new Exception("Folder is not in the vault: " + folderPath);

        // GetFile reads a cached list; refresh so a file the PDM add-in just
        // added during SaveAs is visible.
        folder.Refresh();

        IEdmFile5 file =
            TryGetFile(folder, fileName);

        if (file == null)
            throw new Exception("File is not in the vault: " + filePath);

        file.Refresh();

        if (!file.IsLocked)
        {
            LoggerService.Log("PdmService", "Not checked out, nothing to check in: " + filePath);
            return;
        }

        string lockedBy = file.LockedByUser?.Name;
        string lockedOn = file.LockedOnComputer;

        LoggerService.Log(
            "PdmService",
            $"Checking in ID={file.ID} Version={file.CurrentVersion} " +
            $"LockedBy='{lockedBy}' LockedOn='{lockedOn}' " +
            $"ApiUser='{LoggedInUserName ?? "(vault view user)"}' ThisComputer='{System.Environment.MachineName}'");

        // PDM will not let one user check in a file another user holds the lock on.
        if (LoggedInUserName != null &&
            !string.IsNullOrEmpty(lockedBy) &&
            !string.Equals(lockedBy, LoggedInUserName, StringComparison.OrdinalIgnoreCase))
        {
            throw new Exception(
                $"'{filePath}' is checked out to PDM user '{lockedBy}', but this application " +
                $"is logged in as '{LoggedInUserName}'. PDM denies check-in across users " +
                $"(0x80040203).\n\nSet \"UseAutoLogin\": true in Settings.json so the API uses " +
                $"the same vault view user the SOLIDWORKS add-in checks files out as.");
        }

        if (!string.IsNullOrEmpty(lockedOn) &&
            !string.Equals(lockedOn, System.Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            throw new Exception(
                $"'{filePath}' is checked out on computer '{lockedOn}', not '{System.Environment.MachineName}'. " +
                $"PDM only allows check-in from the machine holding the lock.");
        }

        // Names the batch-unlock call in flight, so the catch can say WHICH step failed
        // (an E_INVALIDARG surfaces as ArgumentException, not COMException, and would
        // otherwise escape with no context about where it came from).
        string step = "create batch-unlock utility";

        try
        {
            // IEdmFile5.UnlockFile fails 0x80040229 ("file format is not
            // recognized") on assemblies even when a manual Explorer check-in
            // of the SAME checked-out file succeeds. Explorer checks in through
            // the batch-unlock utility, which builds the reference tree before
            // unlocking - use the same mechanism instead of the single-file call.
            IEdmBatchUnlock2 batch =
                (IEdmBatchUnlock2)_vault.CreateUtility(EdmUtility.EdmUtil_BatchUnlock);

            EdmSelItem[] items = new EdmSelItem[1];
            items[0].mlDocID = file.ID;
            items[0].mlProjID = folder.ID;

            // Log the exact IDs: an E_INVALIDARG here usually means one of these is 0/invalid
            // (e.g. the output folder is not a real vault folder yet, so folder.ID is bad).
            LoggerService.Log("PdmService",
                $"Batch unlock AddSelection: DocID={file.ID} ProjID={folder.ID} FolderPath='{folder.LocalPath}' File='{fileName}'");

            step = "AddSelection";
            batch.AddSelection((EdmVault5)_vault, ref items);

            // Give PDM a real parent window when the UI exists (0 as fallback);
            // some file-format plugin operations misbehave with a null parent.
            int parentWnd = 0;
            try
            {
                var mainWindow = System.Windows.Application.Current?.MainWindow;
                if (mainWindow != null)
                    parentWnd = (int)new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle;
            }
            catch { /* no UI available - stay parentless */ }

            // Build the reference tree of the files to check in; Eubtf_MayUnlock
            // selects everything the user is allowed to check in.
            step = "CreateTree";
            batch.CreateTree(parentWnd, (int)EdmUnlockBuildTreeFlags.Eubtf_MayUnlock);

            // "Unprocessed" entries are the referenced components that are NOT
            // part of this check-in (they are already checked in) - a large
            // count is NORMAL for an assembly. But a reference that is missing
            // from the LOCAL DISK would make the file-format plugin fail, so
            // auto-fetch any absent ones from the vault, then rebuild the tree.
            // Never let this healing pass itself break the check-in.
            try
            {
                IEdmSelectionList6 unprocessed =
                    (IEdmSelectionList6)batch.GetFileList((int)EdmUnlockFileListFlag.Euflf_GetUnprocessed);

                int fetched = 0;

                if (unprocessed != null && unprocessed.Count > 0)
                {
                    IEdmPos5 pos = unprocessed.GetHeadPosition();
                    while (pos != null && !pos.IsNull)
                    {
                        EdmSelectionObject sel;
                        unprocessed.GetNext2(pos, out sel);

                        string refPath = sel.mbsPath;

                        if (string.IsNullOrEmpty(refPath) || File.Exists(refPath))
                            continue;

                        // Skip pseudo entries like "...SLDPRT\Sheet<1>"
                        // (configurations, not files on disk).
                        string ext = Path.GetExtension(refPath);
                        bool isRealFile =
                            ext.Equals(".sldprt", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".sldasm", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".slddrw", StringComparison.OrdinalIgnoreCase);

                        if (!isRealFile)
                            continue;

                        LoggerService.Warning("PdmService",
                            "Referenced file missing locally; fetching from vault: " + refPath);

                        EnsureLocalCopy(refPath);

                        if (File.Exists(refPath))
                            fetched++;
                    }
                }

                LoggerService.Log("PdmService",
                    $"Batch unlock tree: {unprocessed?.Count ?? -1} referenced files not part of " +
                    $"this check-in; {fetched} were missing locally and fetched from the vault.");

                // Anything fetched changed the picture on disk - rebuild the
                // tree so PDM sees the now-present files.
                if (fetched > 0)
                {
                    batch = (IEdmBatchUnlock2)_vault.CreateUtility(EdmUtility.EdmUtil_BatchUnlock);
                    batch.AddSelection((EdmVault5)_vault, ref items);
                    batch.CreateTree(parentWnd, (int)EdmUnlockBuildTreeFlags.Eubtf_MayUnlock);
                }
            }
            catch (Exception diagEx)
            {
                LoggerService.Log("PdmService",
                    "Reference pre-check unavailable (continuing with check-in): " + diagEx.Message);
            }

            step = "UnlockFiles";
            batch.Comment = comment;

            batch.UnlockFiles(parentWnd, null);
        }
        catch (Exception ex)
        {
            // An EPDM COM error may surface as COMException OR, for some HRESULTs, as a
            // mapped managed type (E_INVALIDARG 0x80070057 -> ArgumentException,
            // E_ACCESSDENIED-style 0x80040203 -> UnauthorizedAccess/COM). Read the real
            // HRESULT off whatever was thrown so the message is accurate either way.
            uint hr = (uint)Marshal.GetHRForException(ex);
            string detail = string.Empty;

            // 0x80040229 "format not recognized" / 0x80040245 "component missing": the
            // file-format plugin could not parse the file or its references. Verify 64-bit
            // and that no other SOLIDWORKS holds referenced files open.
            if (hr == 0x80040229 || hr == 0x80040245)
                detail =
                    " The file-format plugin could not handle the file. Verify the app " +
                    "runs 64-bit (log line 'Process64Bit = True' at login; Prefer32Bit=false), " +
                    "that no other SOLIDWORKS instance holds referenced files open, and try " +
                    "a manual Explorer check-in of the same file to isolate the cause.";
            else if (hr == 0x80070057)
                detail =
                    " E_INVALIDARG - PDM rejected a parameter of the '" + step + "' call. This is " +
                    "commonly a referenced file in a vault folder the login user has NO rights on " +
                    "(the run logged 'Cannot verify vault status ... no permission on folder ...' " +
                    "for the output subfolders). Grant the login user read/add/check-in on the whole " +
                    "output folder tree in PDM Administration, or set OutputFolder to a permitted folder.";
            else if (hr == 0x80040203)
                detail =
                    " Access denied - the login user lacks permission on this vault folder. Grant " +
                    "read/add/check-in in PDM Administration, or use a permitted output folder.";

            LoggerService.Error(
                "PdmService",
                new Exception(
                    $"Batch check-in failed at step '{step}'. HRESULT=0x{hr:X8} File={filePath}.{detail}",
                    ex));
            throw;
        }

        LoggerService.Log("PdmService", "Checked in: " + filePath);
    }

    /// <summary>
    /// Adds a local file (already sitting in a vault-view folder) to the vault and checks it in,
    /// entirely through the EPDM API - no SolidWorks add-in, no data-card dialog (lParentWnd = 0
    /// keeps every step silent). This replaces relying on the interactive add-in during SolidWorks
    /// SaveAs, which pops the properties card and, if it does not complete, leaves a half-registered
    /// file that fails check-in with 0x80040229. If the file is already in the vault, just checks in.
    /// </summary>
    public void AddFileToVault(string filePath, string comment)
    {
        string folderPath = Path.GetDirectoryName(filePath);
        string fileName = Path.GetFileName(filePath);

        IEdmFolder5 folder = _vault.GetFolderFromPath(folderPath);

        if (folder == null)
            throw new Exception("Folder is not in the vault: " + folderPath);

        // Re-run / already-registered case: nothing to add, just check it in.
        folder.Refresh();
        IEdmFile5 existing = TryGetFile(folder, fileName);
        if (existing != null)
        {
            LoggerService.Log("PdmService", "File already in vault; checking in instead of adding: " + filePath);
            CheckIn(filePath, comment);
            return;
        }

        LoggerService.Log("PdmService", "Adding file to vault via API (silent): " + filePath);

        IEdmBatchAdd2 batch =
            (IEdmBatchAdd2)_vault.CreateUtility(EdmUtility.EdmUtil_BatchAdd);

        batch.AddFileFromPath(filePath, folder.ID, 0, "", 0);

        EdmFileInfo[] files = null;
        batch.CommitAdd(0, ref files, 0, null);   // lParentWnd = 0 => no dialog

        folder.Refresh();
        IEdmFile5 added = TryGetFile(folder, fileName);

        if (added == null)
            throw new Exception("BatchAdd did not register the file in the vault: " + filePath);

        // Make sure it ends up checked in (some configs leave the added file locked).
        // Route through CheckIn so it uses the batch-unlock path.
        added.Refresh();
        if (added.IsLocked)
        {
            CheckIn(filePath, comment);
            LoggerService.Log("PdmService", "Checked in after add: " + filePath);
        }

        LoggerService.Log("PdmService", $"Added to vault: {filePath} ID={added.ID}");
    }

    /// <summary>
    /// Adds MANY files to the vault and checks them in with just TWO EPDM operations: one batch
    /// ADD (CommitAdd) for every file not already in the vault, then one batch UNLOCK (CreateTree +
    /// UnlockFiles) over the WHOLE selection. This replaces adding/checking in one file at a time
    /// (which re-ran CreateTree over the big master for every single file). Silent - no add-in, no
    /// data-card. All EPDM struct-array marshaling here needs EmbedInteropTypes=False in the csproj.
    /// </summary>
    public void AddFilesToVaultBatch(System.Collections.Generic.IList<string> filePaths, string comment)
    {
        if (filePaths == null || filePaths.Count == 0)
            return;

        var paths = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (paths.Count == 0)
            return;

        // ---- 1) ONE batch ADD for every file not already in the vault ----
        IEdmBatchAdd2 add = (IEdmBatchAdd2)_vault.CreateUtility(EdmUtility.EdmUtil_BatchAdd);
        int toAdd = 0;

        foreach (string p in paths)
        {
            string dir = Path.GetDirectoryName(p);
            IEdmFolder5 folder = _vault.GetFolderFromPath(dir);
            if (folder == null)
            {
                LoggerService.Warning("PdmService", "Batch add: folder not in the vault, skipping: " + dir);
                continue;
            }

            folder.Refresh();
            if (TryGetFile(folder, Path.GetFileName(p)) == null)
            {
                add.AddFileFromPath(p, folder.ID, 0, "", 0);
                toAdd++;
            }
        }

        if (toAdd > 0)
        {
            EdmFileInfo[] files = null;
            add.CommitAdd(0, ref files, 0, null);   // lParentWnd = 0 => silent
            LoggerService.Log("PdmService", $"Batch add: committed {toAdd} new file(s) to the vault in one operation.");
        }
        else
        {
            LoggerService.Log("PdmService", "Batch add: every file was already in the vault; none added.");
        }

        // ---- 2) ONE batch UNLOCK (check-in) over the whole selection ----
        var items = new System.Collections.Generic.List<EdmSelItem>();

        foreach (string p in paths)
        {
            IEdmFolder5 folder;
            IEdmFile5 file = _vault.GetFileFromPath(p, out folder);
            if (file == null || folder == null)
                continue;

            file.Refresh();
            if (!((IEdmFile10)file).IsLocked)
                continue;   // not checked out => nothing to check in

            EdmSelItem it = new EdmSelItem();
            it.mlDocID = file.ID;
            it.mlProjID = folder.ID;
            items.Add(it);
        }

        if (items.Count == 0)
        {
            LoggerService.Log("PdmService", "Batch check-in: nothing checked out to check in.");
            return;
        }

        int parentWnd = 0;
        try
        {
            var mainWindow = System.Windows.Application.Current?.MainWindow;
            if (mainWindow != null)
                parentWnd = (int)new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle;
        }
        catch { /* no UI - stay parentless */ }

        try
        {
            EdmSelItem[] arr = items.ToArray();
            IEdmBatchUnlock2 unlock = (IEdmBatchUnlock2)_vault.CreateUtility(EdmUtility.EdmUtil_BatchUnlock);

            unlock.AddSelection((EdmVault5)_vault, ref arr);
            unlock.CreateTree(parentWnd, (int)EdmUnlockBuildTreeFlags.Eubtf_MayUnlock);
            unlock.Comment = comment;
            unlock.UnlockFiles(parentWnd, null);

            LoggerService.Log("PdmService",
                $"Batch check-in: {items.Count} file(s) checked in in one operation.");
        }
        catch (Exception ex)
        {
            uint hr = (uint)Marshal.GetHRForException(ex);
            LoggerService.Error("PdmService",
                new Exception($"Batch check-in of {items.Count} file(s) failed. HRESULT=0x{hr:X8}.", ex));
            throw;
        }
    }

    public string CreateCustomerFolder(
    AppSettings settings,
    string assemblyNumber)
    {
        // One folder per generated assembly, named after its number, so the
        // assembly and its change parts stay together (matches the offline
        // NullPdmService behaviour).
        string folder =
            string.IsNullOrWhiteSpace(assemblyNumber)
                ? settings.OutputFolder
                : Path.Combine(settings.OutputFolder, assemblyNumber);

        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder);
            LoggerService.Log("PdmService", "Created customer folder: " + folder);
        }

        return folder;
    }

    public void BatchAddToVault(string filePath)
    {
        try
        {
            IEdmBatchAdd2 batch =
                (IEdmBatchAdd2)_vault.CreateUtility(
                    EdmUtility.EdmUtil_BatchAdd);

            string folderPath =
                Path.GetDirectoryName(filePath);

            IEdmFolder5 folder =
                _vault.GetFolderFromPath(folderPath);

            if (folder == null)
                throw new Exception("PDM Folder not found.");

            batch.AddFileFromPath(
                filePath,
                folder.ID,
                0,
                "",
                0);

            EdmFileInfo[] files = null;

            int result =
                batch.CommitAdd(
                    0,
                    ref files,
                    0,
                    null);

            MessageBox.Show(
                "Commit Result = " + result);

            MessageBox.Show(
    files == null
        ? "files = NULL"
        : "files = " + files.Length);

            IEdmFolder5 folder2;

            IEdmFile5 file2 =
                _vault.GetFileFromPath(
                    filePath,
                    out folder2);

            MessageBox.Show(
                file2 == null
                    ? "NOT IN VAULT"
                    : $"IN VAULT\nID={file2.ID}");

            _vault.RefreshFolder(
    Path.GetDirectoryName(filePath));

            IEdmFolder5 folder3;

            IEdmFile5 file3 =
                _vault.GetFileFromPath(
                    filePath,
                    out folder3);

            StringBuilder sb = new StringBuilder();

            foreach (var p in typeof(EdmFileInfo).GetFields())
            {
                sb.AppendLine(p.Name);
            }

            MessageBox.Show(sb.ToString());

            if (files != null)
            {
                foreach (EdmFileInfo file in files)
                {
                    MessageBox.Show(
                        $"FileID = {file.mlFileID}\n");
                    
                }
            }
            else
            {
                MessageBox.Show(
                    "No files returned.");
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.ToString());
        }
    }

    public void TestGetFileFromPath(string filePath)
    {
        try
        {
            MessageBox.Show("Testing:\n" + filePath);

            IEdmFolder5 folder;

            IEdmFile5 file =
                _vault.GetFileFromPath(
                    filePath,
                    out folder);

            if (file == null)
            {
                MessageBox.Show("RESULT : FILE IS NULL");
                return;
            }

            MessageBox.Show(
                "SUCCESS\n\n" +
                "File ID = " + file.ID +
                "\nFolder ID = " + folder.ID +
                "\nName = " + file.Name);
        }
        catch (COMException ex)
        {
            MessageBox.Show(
                "COM ERROR\n\n" +
                "HRESULT = 0x" + ex.ErrorCode.ToString("X") +
                "\n\n" +
                ex.Message);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.ToString());
        }
    }

    public void TestFolder(string filePath)
    {
        try
        {
            string folderPath =
                Path.GetDirectoryName(filePath);

            IEdmFolder5 folder =
                _vault.GetFolderFromPath(folderPath);

            if (folder == null)
            {
                MessageBox.Show("Folder = NULL");
                return;
            }

            MessageBox.Show(
                "Folder ID = " + folder.ID +
                "\nPath = " + folder.LocalPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.ToString());
        }
    }
    public bool FileExistsInVault(string filePath)
    {
        IEdmFolder5 folder;

        IEdmFile5 file =
            _vault.GetFileFromPath(
                filePath,
                out folder);

        bool exists = file != null;
        LoggerService.Log("PdmService", "FileExistsInVault: " + filePath + " -> " + exists);
        return exists;
    }
    public bool IsCheckedOut(string filePath)
    {
        IEdmFolder5 folder;

        IEdmFile5 file =
            _vault.GetFileFromPath(
                filePath,
                out folder);

        if (file == null)
            return false;

        return ((IEdmFile10)file).IsLocked;
    }
}