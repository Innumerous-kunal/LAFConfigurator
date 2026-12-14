using Microsoft.Win32;
using Newtonsoft.Json;
using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;


namespace LAFConfigurator.Services
{
    public class SolidWorksGenerationService
    {
        private SldWorks _swApp;

        public SldWorks Application
        {
            get
            {
                return _swApp;
            }
        }

        public ModelDoc2 ActiveModel
        {
            get;
            private set;
        }

        public AssemblyDoc ActiveAssembly
        {
            get;
            private set;
        }


        public void DumpComponentFeatures(Component2 comp)
        {
            Feature feat = comp.FirstFeature();

            string text = "";

            while (feat != null)
            {
                text += feat.Name + "   -->   " + feat.GetTypeName2() + "\n";

                feat = feat.GetNextFeature();
            }

            LoggerService.Log("SolidWorksGenerationService", "Component features:\n" + text);
        }
        //public bool StartSolidWorks()
        //{
        //    try
        //    {
        //        LoggerService.Log("SolidWorksGenerationService", "Starting SolidWorks");
        //        _swApp = Activator.CreateInstance(
        //                    Type.GetTypeFromProgID(
        //                        "SldWorks.Application"))
        //                as SldWorks;

        //        if (_swApp == null)
        //        {
        //            LoggerService.Error("SolidWorksGenerationService", new Exception("Unable to create SldWorks instance"));
        //            return false;
        //        }

        //        _swApp.Visible = true;

        //        LoggerService.Log("SolidWorksGenerationService", "SolidWorks started");

        //        return true;
        //    }
        //    catch
        //    {
        //        LoggerService.Error("SolidWorksGenerationService", new Exception("StartSolidWorks failed"));
        //        return false;
        //    }
        //}



        /// <summary>
        /// Whether the SOLIDWORKS window is shown during generation. False (default) = run
        /// hidden; set from settings.json 'ShowSolidWorks' before StartSolidWorks.
        /// </summary>
        public bool ShowSolidWorks { get; set; }

        /// <summary>
        /// Whether to load the SOLIDWORKS PDM add-in into the automation session. Only the
        /// real-PDM path needs it (so SaveAs into the vault is registered and check-in works).
        /// In the offline/No-PDM build it must stay FALSE: with the add-in loaded, any file
        /// operation inside the vault view (the library and output folder live under C:\INN...)
        /// raises the add-in's OWN modal dialogs ("not checked out", "Failed to add to the
        /// vault") - which SOLIDWORKS batch mode does NOT suppress - blocking the hidden process.
        /// Default true preserves the historical behaviour; GenerationService sets it from UsePdm.
        /// </summary>
        public bool LoadPdmAddIn { get; set; } = true;

        // PID of the SOLIDWORKS process THIS service launched, so CloseSolidWorks can
        // force-terminate it when the graceful ExitApp() does not take - otherwise a leftover
        // SLDWORKS.exe lingers and a new one is spawned on the next Generate, piling up.
        private int _ourSwPid;

        /// <summary>
        /// Applies the hidden/visible + user-control state to SOLIDWORKS per ShowSolidWorks.
        ///
        /// Hidden is NOT sticky: the PDM add-in pops the window back up whenever it does
        /// something (adding a file to the vault, checking one in), and a batch run does that
        /// dozens of times while building change parts. So this is re-applied after every
        /// operation known to raise the window, not only at start-up.
        ///
        /// Best-effort - a refused toggle is logged, not fatal.
        /// </summary>
        public void ApplyVisibility()
        {
            if (_swApp == null)
                return;

            try
            {
                _swApp.Visible = ShowSolidWorks;
                _swApp.UserControl = ShowSolidWorks;
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not set SOLIDWORKS visibility: " + ex.Message);
            }

            ApplyBatchMode();
        }

        /// <summary>
        /// Puts SOLIDWORKS into BATCH mode: no dialog may wait for a person.
        ///
        /// What this stops: the "Open" browse dialog SOLIDWORKS raises when a referenced
        /// component cannot be found. Silent open options do NOT cover it, so a run would sit
        /// there until somebody pressed Cancel - the file is missing either way, and the log
        /// (see <see cref="LogMissingComponentFiles"/>) is where that belongs, not a dialog.
        ///
        /// Re-asserted with the visibility state, because the PDM add-in resets both.
        /// Best-effort: each toggle is independent and a refusal is logged, never fatal.
        /// </summary>
        private bool _batchModeLogged;

        private void ApplyBatchMode()
        {
            if (_swApp == null)
                return;

            try
            {
                // "An API command is running" - SOLIDWORKS holds back the prompts it would
                // otherwise raise for a person sitting in front of it.
                _swApp.CommandInProgress = true;

                // Auto-dismiss the messages raised while an assembly opens (missing/unresolved
                // references among them) instead of waiting for an answer.
                _swApp.SetUserPreferenceToggle(
                    (int)swUserPreferenceToggle_e.swWhileOpeningAssembliesAutoDismissMessages, true);

                // Never prompt about external references on open/save.
                _swApp.SetUserPreferenceToggle(
                    (int)swUserPreferenceToggle_e.swExtRefNoPromptOrSave, true);

                // Pre-answers the NEXT "where is this file?" prompt with "no file", which is
                // what stops the Open/browse dialog when a reference cannot be found. It is
                // consumed by each prompt, so it is re-armed here and before every open.
                _swApp.SetPromptFilename2(string.Empty, string.Empty);

                if (!_batchModeLogged)
                {
                    _batchModeLogged = true;
                    LoggerService.Log("SolidWorksGenerationService",
                        "SOLIDWORKS batch mode ON: prompts auto-dismissed, missing references " +
                        "are reported to this log instead of a dialog.");
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not put SOLIDWORKS into batch mode (it may stop on a dialog): " + ex.Message);
            }
        }

        /// <summary>
        /// Names every component of the ACTIVE assembly whose file is NOT on disk - the exact
        /// references that used to raise the "Open / browse for the missing file" dialog.
        ///
        /// Batch mode dismisses that dialog, so this is what keeps the problem visible: the
        /// assembly loads with an unresolved component, and shipping that silently would be
        /// worse than the dialog. Returns how many were missing.
        /// </summary>
        public int LogMissingComponentFiles(string label)
        {
            AssemblyDoc asm = ActiveModel as AssemblyDoc;

            if (asm == null)
                return 0;

            var missing = new List<string>();

            try
            {
                object[] comps = (object[])asm.GetComponents(false);   // all levels

                foreach (object o in comps ?? new object[0])
                {
                    Component2 comp = o as Component2;
                    if (comp == null)
                        continue;

                    string path = comp.GetPathName();

                    if (!string.IsNullOrEmpty(path) && !File.Exists(path))
                        missing.Add(Path.GetFileName(path) + "  <- " + path);
                }

                if (missing.Count > 0)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"{label}: {missing.Count} referenced file(s) are MISSING on disk, so those " +
                        "components are unresolved in the assembly (SOLIDWORKS would have stopped " +
                        "here asking you to browse for them):" +
                        System.Environment.NewLine + "   " +
                        string.Join(System.Environment.NewLine + "   ", missing));
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"{label}: could not check for missing references: {ex.Message}");
            }

            return missing.Count;
        }

        public bool StartSolidWorks()
        {
            try
            {
                // SOLIDWORKS is a single-instance COM server, so Activator.CreateInstance
                // MAY attach to an already-running SLDWORKS.exe instead of launching a new
                // one. Attaching to a leftover/degraded instance (leaked COM refs from an
                // earlier run) is what makes equation edits intermittently no-op - the
                // "sometimes chr changes, sometimes not" failure. Per request we do NOT close
                // any running SOLIDWORKS. Instead, snapshot the running processes now so that,
                // after we create our instance below, we can report whether we got a FRESH
                // process (reliable) or attached to an existing one (may not persist edits).
                var beforePids = new HashSet<int>(
                    Array.ConvertAll(Process.GetProcessesByName("SLDWORKS"), p => p.Id));

                try
                {
                    LoggerService.Log("SolidWorksGenerationService", "Starting SolidWorks");

                    //_swApp =
                    //(SldWorks)Marshal.GetActiveObject(
                    //    "SldWorks.Application");

                    _swApp = Activator.CreateInstance(
                            Type.GetTypeFromProgID(
                                "SldWorks.Application"))
                        as SldWorks;

                    if (_swApp == null)
                    {
                        LoggerService.Error("SolidWorksGenerationService", new Exception("Unable to create SldWorks instance"));
                        return false;
                    }

                    // Run HIDDEN by default (no window, less flicker, a bit faster). Set
                    // ShowSolidWorks=true (settings.json) to watch it. Best-effort - if the COM
                    // server refuses the toggle, carry on rather than failing the whole run.
                    try
                    {
                        _swApp.Visible = ShowSolidWorks;
                        _swApp.UserControl = ShowSolidWorks;   // also stop it grabbing focus when hidden
                    }
                    catch (Exception visEx)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            "Could not set SOLIDWORKS visibility: " + visEx.Message);
                    }

                    LoggerService.Log("SolidWorksGenerationService",
                        $"SolidWorks started ({(ShowSolidWorks ? "VISIBLE" : "HIDDEN - no window")}).");

                    // Generation must own its OWN SOLIDWORKS. If CreateInstance ATTACHED to an
                    // already-open instance (no new process appeared) rather than launching a
                    // fresh one, edits to that busy/borrowed instance silently do NOT persist
                    // (chr/bd/th keep their old values) - a wasted 25-minute run. Detect that
                    // and REFUSE to run on the open instance, per request: never take an
                    // already-open SOLIDWORKS.
                    bool attachedToExisting = false;

                    try
                    {
                        Process[] nowRunning = Process.GetProcessesByName("SLDWORKS");
                        Process[] ours = Array.FindAll(nowRunning, p => !beforePids.Contains(p.Id));

                        if (ours.Length > 0)
                        {
                            _ourSwPid = ours[0].Id;   // remember OUR process so we can kill it on close

                            LoggerService.Success("SolidWorksGenerationService",
                                $"Started a FRESH SOLIDWORKS process (PID {ours[0].Id}); " +
                                (beforePids.Count > 0
                                    ? $"{beforePids.Count} other instance(s) left untouched. "
                                    : "") +
                                "Variable edits should persist reliably.");
                        }
                        else if (beforePids.Count > 0)
                        {
                            attachedToExisting = true;
                        }

                        foreach (Process p in nowRunning) p.Dispose();
                    }
                    catch (Exception pidEx)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            "Could not determine the SOLIDWORKS process identity: " + pidEx.Message);
                    }

                    if (attachedToExisting)
                    {
                        LoggerService.Error("SolidWorksGenerationService", new Exception(
                            $"ATTACHED to an already-open SOLIDWORKS (PID {string.Join(", ", beforePids)}) instead of a " +
                            "fresh instance. Edits to a borrowed/busy instance do NOT persist (chr/bd/th silently keep " +
                            "their old values), so generation is ABORTED now, before the long build. CLOSE all SOLIDWORKS " +
                            "windows (check Task Manager for SLDWORKS.exe), then run again."));

                        // The open instance is the USER'S - drop only OUR reference to it,
                        // never ExitApp/close it.
                        try { if (_swApp != null) Marshal.ReleaseComObject(_swApp); }
                        catch { /* best-effort */ }
                        _swApp = null;

                        return false;
                    }
                }
                catch (Exception exStart)
                {
                    LoggerService.Error("SolidWorksGenerationService", exStart);
                    return false;
                }

                // Respect ShowSolidWorks (default false = hidden). This line previously forced
                // Visible=true, which overrode the hidden setting above and always popped the
                // SOLIDWORKS window into the foreground.
                ApplyVisibility();

                // Load the PDM add-in ONLY when PDM is in use. In the offline build the add-in
                // would intercept vault-view file operations with modal dialogs that hang the
                // hidden process (see LoadPdmAddIn).
                if (LoadPdmAddIn)
                {
                    EnsurePdmAddInLoaded();

                    // The SOLIDWORKS PDM add-in pops the SOLIDWORKS window back up when it loads,
                    // so re-apply the hidden state AFTER the add-in is in.
                    ApplyVisibility();
                }
                else
                {
                    LoggerService.Log("SolidWorksGenerationService",
                        "SOLIDWORKS PDM add-in NOT loaded (offline build, or PDM build with PDM.LoadAddIn=false): " +
                        "vault-view file operations run without the add-in's check-out / add-to-vault prompts; " +
                        "generated files are added to the vault via the EPDM API instead.");
                }

                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Error("SolidWorksGenerationService", ex);
                return false;
            }
        }

        /// <summary>
        /// An automation instance of SOLIDWORKS does not always load the PDM add-in.
        /// Without it, SaveAs into the vault view leaves a private file that PDM has
        /// no record of, and check-in later fails. Load it explicitly.
        /// </summary>
        public bool EnsurePdmAddInLoaded()
        {
            if (_swApp == null)
            {
                LoggerService.Warning("SolidWorksGenerationService", "EnsurePdmAddInLoaded called before SolidWorks started");
                return false;
            }

            string dllPath = FindPdmAddInDll();

            if (dllPath == null)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "PDM add-in is not registered on this machine; files will not be added to the vault.");
                return false;
            }

            try
            {
                int status = _swApp.LoadAddIn(dllPath);

                LoggerService.Log(
                    "SolidWorksGenerationService",
                    $"LoadAddIn('{dllPath}') returned {status}");

                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Error("SolidWorksGenerationService", ex);
                return false;
            }
        }

        /// <summary>
        /// Locates the PDM add-in DLL by scanning the registered SOLIDWORKS add-ins
        /// for one whose Title or Description mentions PDM, then reading its
        /// InProcServer32 path. Returns null when no such add-in is registered.
        /// </summary>
        private static string FindPdmAddInDll()
        {
            using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey addIns = hklm.OpenSubKey(@"SOFTWARE\SolidWorks\Addins"))
            {
                if (addIns == null)
                {
                    LoggerService.Warning("SolidWorksGenerationService", @"HKLM\SOFTWARE\SolidWorks\Addins not found");
                    return null;
                }

                foreach (string guid in addIns.GetSubKeyNames())
                {
                    using (RegistryKey addIn = addIns.OpenSubKey(guid))
                    {
                        if (addIn == null)
                            continue;

                        string title = addIn.GetValue("Title") as string ?? string.Empty;
                        string description = addIn.GetValue("Description") as string ?? string.Empty;

                        if (title.IndexOf("PDM", StringComparison.OrdinalIgnoreCase) < 0 &&
                            description.IndexOf("PDM", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        // The key's default value is the load-at-startup flag (1 or 0).
                        object startupFlag = addIn.GetValue(string.Empty);

                        LoggerService.Log(
                            "SolidWorksGenerationService",
                            $"PDM add-in registered: {guid} Title='{title}' StartupFlag={startupFlag}");

                        using (RegistryKey server = hklm.OpenSubKey($@"SOFTWARE\Classes\CLSID\{guid}\InProcServer32"))
                        {
                            string dll = server?.GetValue(string.Empty) as string;

                            if (!string.IsNullOrEmpty(dll) && File.Exists(dll))
                                return dll;

                            LoggerService.Warning(
                                "SolidWorksGenerationService",
                                $"InProcServer32 missing or DLL not on disk for add-in {guid}: '{dll}'");
                        }
                    }
                }
            }

            return null;
        }

        public bool OpenAssembly(string assemblyPath)
        {
            int errors = 0;
            int warnings = 0;

            // Re-arm the no-prompt state: a missing reference inside this assembly would
            // otherwise raise the "browse for the file" dialog and stall the run.
            ApplyBatchMode();

            if (!File.Exists(assemblyPath))
            {
                LoggerService.Error("SolidWorksGenerationService", new FileNotFoundException("Assembly not found: " + assemblyPath));
                throw new FileNotFoundException(assemblyPath);
            }

            ActiveModel =
                _swApp.OpenDoc6(
                    assemblyPath,
                    (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    "",
                    ref errors,
                    ref warnings);

            if (ActiveModel == null)
            {
                LoggerService.Error("SolidWorksGenerationService", new Exception($"Unable to open assembly. Errors={errors} Warnings={warnings}"));
                return false;
            }

            ActiveAssembly =
                (AssemblyDoc)ActiveModel;

            _swApp.ActivateDoc3(
                ActiveModel.GetTitle(),
                true,
                (int)swRebuildOnActivation_e.swUserDecision,
                ref errors);

            LoggerService.Log("SolidWorksGenerationService", "Opened assembly: " + assemblyPath);

            return true;
        }

        /// <summary>
        /// Resolves any lightweight components so their internal features (coordinate
        /// systems) become selectable for mating.
        /// </summary>
        public void ResolveLightweightComponents()
        {
            if (ActiveAssembly == null)
                return;

            try
            {
                int lw = ActiveAssembly.GetLightWeightComponentCount();
                LoggerService.Log("SolidWorksGenerationService", "Lightweight components: " + lw);

                if (lw > 0)
                {
                    ActiveAssembly.ResolveAllLightWeightComponents(false);
                    LoggerService.Log("SolidWorksGenerationService", "Resolved all lightweight components.");
                }
            }
            catch (Exception ex)
            {
                LoggerService.Error("SolidWorksGenerationService", ex);
            }
        }

        public string SaveAssemblyAs(string outputFolder, string newAssemblyNumber)
        {
            Directory.CreateDirectory(outputFolder);

            string newAssemblyPath =
                Path.Combine(
                    outputFolder,
                    newAssemblyNumber + ".sldasm");

            int errors = 0;
            int warnings = 0;

            LoggerService.Log("SolidWorksGenerationService", "SaveAs from " + ActiveModel.GetPathName());

            bool result =
    ActiveModel.Extension.SaveAs(
        newAssemblyPath,
        (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
        null,
        ref errors,
        ref warnings);

            if (!result)
            {
                LoggerService.Error("SolidWorksGenerationService", new Exception($"Save As Failed Errors={errors} Warnings={warnings}"));
                throw new Exception(
                    $"Save As Failed\nErrors={errors}\nWarnings={warnings}");
            }

            LoggerService.Log("SolidWorksGenerationService", "Saved assembly to " + newAssemblyPath);

            return newAssemblyPath;
        }

        public void ReopenAssembly(string path)
        {
            CloseActiveDocument();

            if (!OpenAssembly(path))
            {
                LoggerService.Error("SolidWorksGenerationService", new Exception("Unable to reopen assembly: " + path));
                throw new Exception(
                    "Unable to reopen assembly.");
            }
        }

        public Component2 InsertAssembly(string assemblyPath)
        {
            if (ActiveAssembly == null)
            {
                LoggerService.Error("SolidWorksGenerationService", new Exception("ActiveAssembly is null."));
                throw new Exception("ActiveAssembly is null.");
            }

            int errors = 0;
            int warnings = 0;

            // AddComponent5 needs the referenced document LOADED first, so open it
            // silently with the correct type (.sldprt = PART, .sldasm = ASSEMBLY), add
            // it to the assembly, then close the standalone document so it does not
            // linger open. Without this load, AddComponent5 returns NULL.
            string ext = Path.GetExtension(assemblyPath).ToLowerInvariant();
            int docType = (ext == ".sldprt")
                ? (int)swDocumentTypes_e.swDocPART
                : (int)swDocumentTypes_e.swDocASSEMBLY;

            ModelDoc2 child =
                _swApp.OpenDoc6(
                    assemblyPath,
                    docType,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    "",
                    ref errors,
                    ref warnings);

            if (child == null)
            {
                LoggerService.Error("SolidWorksGenerationService", new Exception($"Unable to load '{assemblyPath}'. Errors={errors} Warnings={warnings}"));
                throw new Exception($"Unable to load part/assembly: {assemblyPath} (Errors={errors})");
            }

            string childTitle = child.GetTitle();

            // Reactivate the working assembly so AddComponent5 adds to it. Do NOT rebuild on
            // activation: this method is called ONCE PER inserted component (16 bolts per change
            // part, ~16 parts per master), so a rebuild here rebuilds the whole (groove-patterned
            // change part, or 1763-component master) on EVERY insert - the dominant per-vial /
            // Phase-4 cost. The caller rebuilds ONCE after all inserts (RebuildActiveModel / the
            // module engine's final save), so per-insert rebuilds are pure waste.
            _swApp.ActivateDoc3(ActiveModel.GetTitle(), true, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref errors);

            ActiveModel = (ModelDoc2)_swApp.ActiveDoc;
            ActiveAssembly = (AssemblyDoc)ActiveModel;

            Component2 component =
                ActiveAssembly.AddComponent5(
                    assemblyPath,
                    (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig,
                    "",
                    false,
                    "",
                    0,
                    0,
                    0);

            if (component == null)
            {
                LoggerService.Error("SolidWorksGenerationService", new Exception("AddComponent5 returned NULL for " + assemblyPath));
                throw new Exception("AddComponent5 returned NULL: " + assemblyPath);
            }

            // Close the standalone document; the component keeps its own reference.
            Marshal.ReleaseComObject(child);
            child = null;
            _swApp.CloseDoc(childTitle);

            LoggerService.Debug("SolidWorksGenerationService", "Inserted: " + assemblyPath);
            return component;
        }
        /// <summary>
        /// Sets a global variable (equation) on the PART that <paramref name="comp"/>
        /// points to, then rebuilds that part. Returns false (logged) if the variable
        /// name is not present. The component must be resolved (not lightweight) so its
        /// ModelDoc2 is available - call ResolveLightweightComponents first.
        /// </summary>
        /// <summary>
        /// Opens a PART FILE on its own, sets a global variable in it, saves and
        /// closes it. Editing the part through its parent assembly is unreliable -
        /// once the containing sub-assembly has itself been re-saved, SOLIDWORKS
        /// silently refuses the equation edit ("setter did not take"). A standalone
        /// part document has no such ambiguity: it is the active document, it owns
        /// its equations, and Save writes exactly it.
        ///
        /// Assemblies that reference the file pick up the new geometry the next time
        /// they open, because they reference it by path.
        /// </summary>
        public bool SetGlobalVariableInPartFile(string partPath, string variableName, double value)
        {
            if (string.IsNullOrWhiteSpace(partPath) || !File.Exists(partPath))
                throw new Exception("Part file not found for variable set: " + partPath);

            int errors = 0;
            int warnings = 0;

            LoggerService.Debug("SolidWorksGenerationService",
                "Opening the part on its own to set the variable: " + partPath);

            ModelDoc2 partModel =
                _swApp.OpenDoc6(
                    partPath,
                    (int)swDocumentTypes_e.swDocPART,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (partModel == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"Could not open the part standalone (errors={errors}): {partPath}"));
                return false;
            }

            try
            {
                // Make sure it really is the active document before editing.
                ActivateDocumentByPath(partPath);

                bool ok = SetGlobalVariableOnModel(partModel, variableName, value);

                if (!ok)
                    return false;

                bool saved = partModel.Save3(
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                    ref errors,
                    ref warnings);

                if (!saved)
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception($"Could not save the part after the variable change " +
                                      $"(errors={errors}): {partPath}"));
                    return false;
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Part saved with {variableName}={value}: " + partPath);

                return true;
            }
            finally
            {
                try { _swApp.CloseDoc(Path.GetFileName(partPath)); }
                catch { /* closing is best-effort */ }
            }
        }

        /// <summary>True for the four vial dimensions bd/nd/th/sh, which come from the UI and
        /// MUST be present in every change-part skeleton. Mirrors the planner's IsUiDimension.</summary>
        private static bool IsCoreVialDimension(string name)
        {
            return string.Equals(name, "bd", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "nd", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "th", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "sh", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Sets SEVERAL global variables on one part file in a single open/save cycle.
        /// The single-variable overload opens and closes the document every call, which
        /// costs ten seconds or more per variable on a large part - and a vial change
        /// part carries four (body diameter, neck diameter, total height, shoulder
        /// height). Every variable is verified individually. A variable that EXISTS but
        /// will not persist, or a missing CORE dimension (bd/nd/th/sh), abandons the whole
        /// part - three of four dimensions applied is worse than none, because it looks
        /// finished. A NON-core variable the skeleton simply does not define (the turntable
        /// and conveyor skeletons carry different globals) is skipped with a warning, so the
        /// variables that DO exist - including the UI dimensions - are still applied and saved.
        /// </summary>
        public bool SetGlobalVariablesInPartFile(string partPath, IDictionary<string, double> variables)
        {
            if (string.IsNullOrWhiteSpace(partPath) || !File.Exists(partPath))
                throw new Exception("Part file not found for variable set: " + partPath);

            if (variables == null || variables.Count == 0)
                throw new Exception("No variables supplied for " + partPath);

            int errors = 0;
            int warnings = 0;

            LoggerService.Debug("SolidWorksGenerationService",
                $"Opening the part on its own to set {variables.Count} variable(s): " + partPath);

            ModelDoc2 partModel =
                _swApp.OpenDoc6(
                    partPath,
                    DocumentTypeOf(partPath),
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (partModel == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"Could not open the part standalone (errors={errors}): {partPath}"));
                return false;
            }

            try
            {
                ActivateDocumentByPath(partPath);

                foreach (KeyValuePair<string, double> variable in variables)
                {
                    // Quiet per-variable: setting e.g. 25 globals would otherwise repeat
                    // the full 75-equation cascade dump (and the out-of-range/rebuild
                    // scans) once PER variable. Each set still logs its "Set" + "Verified"
                    // line; the whole part is dumped once below.
                    bool found;
                    // rebuildAndVerify:false -> just set the equation; NO per-variable rebuild
                    // (the ~5 s x 30 = ~2.5 min/vial cost). One rebuild + verify-all happens below.
                    if (SetGlobalVariableOnModel(partModel, variable.Key, variable.Value, out found, verbose: false, rebuildAndVerify: false))
                        continue;

                    // The global EXISTS but its value would not persist (read-only dim,
                    // linked equation file, design-table driven): a real failure. A part
                    // with some dimensions applied is worse than none - abandon it.
                    if (found)
                    {
                        LoggerService.Error("SolidWorksGenerationService",
                            new Exception($"Variable '{variable.Key}' did not persist in {partPath}. " +
                                          "Abandoning this change part rather than saving it half-set."));
                        return false;
                    }

                    // The skeleton has NO such global. The four vial dimensions bd/nd/th/sh
                    // (from the UI) MUST exist and drive the geometry - if one of THOSE is
                    // missing the part is wrong, so abandon. Any OTHER variable the sheet
                    // lists but this skeleton does not define (turntable vs conveyor
                    // skeletons differ) is skipped with a warning, so the variables that DO
                    // exist - including the UI dimensions - are still applied and saved, and
                    // EVERY missing global is surfaced in one run instead of one per run.
                    if (IsCoreVialDimension(variable.Key))
                    {
                        LoggerService.Error("SolidWorksGenerationService",
                            new Exception($"Core vial dimension '{variable.Key}' is not a global in " +
                                          $"{partPath}. The skeleton must define bd/nd/th/sh (they carry the " +
                                          "UI dimensions); abandoning this change part."));
                        return false;
                    }

                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Variable '{variable.Key}' is not a global in this skeleton " +
                        $"('{Path.GetFileName(partPath)}' has no such variable, though the changeparts " +
                        "sheet lists it); skipping it and continuing. Add it to the skeleton if the " +
                        "geometry should respond to it.");
                }

                // One final rebuild + equation dump for the WHOLE part, now that every
                // variable is set (per-variable dumps were suppressed to keep the log
                // readable). Intermediate out-of-range states often resolve here.
                try
                {
                    EquationMgr finalEq = partModel.GetEquationMgr();
                    if (finalEq != null)
                    {
                        int evalResult = -1;
                        try { evalResult = finalEq.EvaluateAll(); } catch { /* transient - final rebuild reports it */ }

                        // EvaluateAll's return is a SOLIDWORKS status code (observed -1 on a
                        // fully-resolved part), NOT an error count - do not read it as a
                        // failure. The authoritative pass/fail is the CHANGE PART verdict below.
                        LoggerService.Log("SolidWorksGenerationService",
                            "EquationMgr.EvaluateAll status = " + evalResult +
                            " (SOLIDWORKS status code; see the CHANGE PART verdict for the result).");

                        DumpEquationValues(finalEq);
                    }
                }
                catch (Exception dumpEx)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Final equation dump failed: " + dumpEx.Message);
                }

                if (!partModel.ForceRebuild3(false))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Final rebuild after all variables reported errors (see the dump above; " +
                        "some intermediate out-of-range states can persist if a value is truly unachievable).");
                    LogRebuildErrors(partModel);
                }

                // Verify ALL variables now, after the single final rebuild (the per-variable verify
                // was skipped to avoid 30 rebuilds). A value that did not persist is a real failure -
                // a part with some dimensions applied is worse than none, so abandon it.
                string notPersisted = VerifyGlobalVariables(partModel, variables);
                if (notPersisted != null)
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception($"Global variable did NOT persist in '{partPath}': {notPersisted}. " +
                                      "Abandoning this change part rather than saving it half-set."));
                    return false;
                }

                bool saved = partModel.Save3(
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                    ref errors,
                    ref warnings);

                if (!saved)
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception($"Could not save the part after the variable changes " +
                                      $"(errors={errors}): {partPath}"));
                    return false;
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Part saved with {variables.Count} variable(s) applied " +
                    $"({string.Join(", ", variables.Select(v => v.Key + "=" + v.Value))}): " + partPath);

                // Single grep-able verdict so a run can be judged from the log alone.
                LogChangePartDrivenVerdict(partModel, variables.Count);

                return true;
            }
            finally
            {
                try { _swApp.CloseDoc(Path.GetFileName(partPath)); }
                catch { /* closing is best-effort */ }
            }
        }

        /// <summary>
        /// States plainly, in ONE grep-able line, whether a change part is actually DRIVEN
        /// or silently carries default geometry. The failure mode is a read-only COMPONENT
        /// file (Pack and Go preserves the vault's read-only attribute): its dimensions are
        /// read-only, so the assembly equations that drive them are "not evaluated because
        /// dimension is read-only" and the guide geometry never changes - which the
        /// per-global verify does NOT catch (it only checks the assembly-level globals like
        /// bd/nd, not the derived "@..Part" equations). Scans every component file for the
        /// read-only attribute and prints a PASS/FAIL verdict. Fully guarded and diagnostic
        /// only - never fails the build.
        /// </summary>
        private void LogChangePartDrivenVerdict(ModelDoc2 model, int variableCount)
        {
            try
            {
                string label = Path.GetFileName(model.GetPathName());

                var asm = model as AssemblyDoc;
                if (asm == null)
                {
                    LoggerService.Log("SolidWorksGenerationService",
                        $">>> CHANGE PART CHECK '{label}': not an assembly; component read-only scan skipped.");
                    return;
                }

                object[] comps = (object[])asm.GetComponents(false);   // all levels

                var readOnly = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int checkedCount = 0;

                if (comps != null)
                {
                    foreach (object o in comps)
                    {
                        var c = o as Component2;
                        string p = c != null ? c.GetPathName() : null;

                        if (string.IsNullOrEmpty(p) || !seen.Add(p) || !File.Exists(p))
                            continue;

                        checkedCount++;

                        try
                        {
                            if ((File.GetAttributes(p) & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                                readOnly.Add(Path.GetFileName(p));
                        }
                        catch { /* ignore a single unreadable attribute */ }
                    }
                }

                if (readOnly.Count == 0)
                {
                    LoggerService.Success("SolidWorksGenerationService",
                        $">>> CHANGE PART OK: '{label}' - {variableCount} variable(s) applied and all " +
                        $"{checkedCount} component file(s) WRITABLE, so the geometry-driving equations could evaluate.");
                }
                else
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception(
                            $">>> CHANGE PART PROBLEM: '{label}' has {readOnly.Count} of {checkedCount} component " +
                            "file(s) still READ-ONLY, so the equations that drive their geometry did NOT evaluate " +
                            "('dimension is read-only') and those parts carry DEFAULT geometry: " +
                            string.Join(", ", readOnly) + "."));
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Change-part driven-verdict check failed: " + ex.Message);
            }
        }

        /// <summary>
        /// swDocPART or swDocASSEMBLY, from the file extension. OpenDoc6 is told the
        /// type up front, and passing the wrong one fails the open - the change-part
        /// skeletons are assemblies while the ceiling-height driven file is a part, so
        /// this cannot be hard-coded either way.
        /// </summary>
        private static int DocumentTypeOf(string path)
        {
            string ext = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();

            if (ext == ".sldasm")
                return (int)swDocumentTypes_e.swDocASSEMBLY;

            if (ext == ".slddrw")
                return (int)swDocumentTypes_e.swDocDRAWING;

            return (int)swDocumentTypes_e.swDocPART;
        }

        /// <summary>
        /// Builds one change part from a skeleton/template: copies the template to the
        /// change-parts folder under a new number FIRST, then applies the dimensions to
        /// the copy. The template is a standard library file, so the SaveAs happens
        /// before any equation is touched - a failure part-way through leaves the
        /// library file exactly as it was. Returns the new file's path, or null when the
        /// part could not be built.
        /// </summary>
        public string CreateChangePartFromTemplate(
            string templatePath,
            string outputFolder,
            string newNumber,
            IDictionary<string, double> variables)
        {
            if (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath))
                throw new Exception("Change-part template not found: " + templatePath);

            if (string.IsNullOrWhiteSpace(newNumber))
                throw new Exception("Change-part number is empty for template " + templatePath);

            Directory.CreateDirectory(outputFolder);

            string extension = Path.GetExtension(templatePath);
            string newPath = Path.Combine(outputFolder, newNumber + extension);

            int errors = 0;
            int warnings = 0;

            LoggerService.Log("SolidWorksGenerationService",
                $"Change part from template '{Path.GetFileName(templatePath)}' -> '{newNumber}{extension}'");

            ModelDoc2 template =
                _swApp.OpenDoc6(
                    templatePath,
                    DocumentTypeOf(templatePath),
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (template == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"Could not open the change-part template (errors={errors}): {templatePath}"));
                return null;
            }

            bool savedAs = false;

            try
            {
                ActivateDocumentByPath(templatePath);

                savedAs =
                    template.Extension.SaveAs(
                        newPath,
                        (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        null,
                        ref errors,
                        ref warnings);

                if (!savedAs)
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception($"SaveAs of the change-part template failed " +
                                      $"(errors={errors}, warnings={warnings}): {newPath}"));
                    return null;
                }

                LoggerService.Debug("SolidWorksGenerationService", "Change part copied to " + newPath);
            }
            finally
            {
                // After a successful SaveAs the open document IS the new file, so it
                // has to be closed under the new name; if SaveAs failed it is still
                // the template.
                try { _swApp.CloseDoc(Path.GetFileName(savedAs ? newPath : templatePath)); }
                catch { /* closing is best-effort */ }
            }

            // Apply the dimensions to the COPY, opened standalone. This is the same
            // route the ceiling-height part takes, which is the one proven to persist -
            // editing through an open parent assembly silently reverts.
            if (!SetGlobalVariablesInPartFile(newPath, variables))
                return null;

            return newPath;
        }

        /// <summary>
        /// After a skeleton assembly is copied to a new number, its equations can still
        /// be DRIVEN BY THE SKELETON: either the whole equation set is linked to the
        /// skeleton's external equation file, or individual equations name the skeleton
        /// file in an external reference ("d1@sketch@skeleton.sldprt"). Either way the
        /// change part keeps following the skeleton instead of itself - the reason the
        /// operator has to answer "No" to "keep the reference to the skeleton?" by hand.
        /// This does that automatically on the copy: drops the external equation-file
        /// link and rewrites every equation that names the skeleton so it names the new
        /// file, then rebuilds and saves. Best-effort and fully logged; a failure here is
        /// a warning, not a stopped run. Uses only EquationMgr members already exercised
        /// by SetGlobalVariableOnModel.
        /// </summary>
        public bool BreakSkeletonEquationReferences(string filePath, string skeletonPath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "BreakSkeletonEquationReferences: file not found: " + filePath);
                return false;
            }

            string skeletonBase = Path.GetFileNameWithoutExtension(skeletonPath ?? string.Empty);
            string newBase = Path.GetFileNameWithoutExtension(filePath);

            int errors = 0;
            int warnings = 0;

            ModelDoc2 model =
                _swApp.OpenDoc6(
                    filePath,
                    DocumentTypeOf(filePath),
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (model == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"BreakSkeletonEquationReferences: could not open (errors={errors}): {filePath}"));
                return false;
            }

            try
            {
                ActivateDocumentByPath(filePath);

                EquationMgr eqMgr = model.GetEquationMgr();
                if (eqMgr == null)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "BreakSkeletonEquationReferences: no equation manager on " + filePath);
                    return false;
                }

                // 1) Drop any external equation-FILE link so the copy owns its equations.
                try
                {
                    if (eqMgr.LinkToFile)
                    {
                        eqMgr.LinkToFile = false;
                        LoggerService.Log("SolidWorksGenerationService",
                            "Broke external equation-file link on " + Path.GetFileName(filePath) +
                            " (the file itself is not modified).");
                    }
                }
                catch (Exception linkEx)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Could not clear the equation-file link: " + linkEx.Message);
                }

                // 2) Re-point any equation that still NAMES the skeleton at the new file.
                int rewrites = 0;
                if (!string.IsNullOrEmpty(skeletonBase) &&
                    !string.Equals(skeletonBase, newBase, StringComparison.OrdinalIgnoreCase))
                {
                    int count = eqMgr.GetCount();
                    for (int i = 0; i < count; i++)
                    {
                        string text = eqMgr.get_Equation(i);
                        if (string.IsNullOrEmpty(text))
                            continue;

                        if (text.IndexOf(skeletonBase, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        string updated = ReplaceCaseInsensitive(text, skeletonBase, newBase);
                        eqMgr.set_Equation(i, updated);

                        // The indexed setter is a no-op in current SOLIDWORKS; fall back to
                        // the supported call (same pattern as SetGlobalVariableOnModel).
                        if (!string.Equals(eqMgr.get_Equation(i), updated, StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                eqMgr.SetEquationAndConfigurationOption(
                                    i, updated,
                                    (int)swInConfigurationOpts_e.swAllConfiguration, null);
                            }
                            catch (Exception setEx)
                            {
                                LoggerService.Warning("SolidWorksGenerationService",
                                    $"Could not rewrite equation[{i}] on {Path.GetFileName(filePath)}: " + setEx.Message);
                            }
                        }

                        rewrites++;
                        LoggerService.Log("SolidWorksGenerationService",
                            $"Re-pointed equation[{i}] from skeleton '{skeletonBase}' to '{newBase}': {updated}");
                    }
                }

                try { eqMgr.EvaluateAll(); }
                catch (Exception evalEx)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "EvaluateAll after breaking skeleton references failed: " + evalEx.Message);
                }

                if (!model.ForceRebuild3(false))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Rebuild after breaking skeleton references reported errors on " + filePath);
                    LogRebuildErrors(model);
                }

                bool saved =
                    model.Save3(
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        ref errors,
                        ref warnings);

                if (!saved)
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception($"BreakSkeletonEquationReferences: save failed (errors={errors}): {filePath}"));
                    return false;
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Skeleton reference broken on '{Path.GetFileName(filePath)}' " +
                    $"(equation-file link cleared, {rewrites} equation(s) re-pointed to the new assembly).");
                return true;
            }
            finally
            {
                try { _swApp.CloseDoc(Path.GetFileName(filePath)); }
                catch { /* closing is best-effort */ }
            }
        }

        /// <summary>
        /// Copies a part OR assembly file to <paramref name="outputFolder"/> under a new
        /// name, keeping its extension, WITHOUT changing any variable - used for standard
        /// vials, whose dimensions come from the catalogue (nothing is parameterised).
        /// Opens the source, SaveAs to the new name, closes. Returns the new path, or null
        /// on failure. Same open/SaveAs/close pattern as CreateChangePartFromTemplate.
        /// </summary>
        public string CopyDocumentAs(string sourcePath, string outputFolder, string newName)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                throw new Exception("Source document not found for copy: " + sourcePath);

            if (string.IsNullOrWhiteSpace(newName))
                throw new Exception("New name is empty for copy of " + sourcePath);

            Directory.CreateDirectory(outputFolder);

            string ext = Path.GetExtension(sourcePath);
            string newPath = Path.Combine(outputFolder, newName + ext);

            int errors = 0;
            int warnings = 0;

            LoggerService.Log("SolidWorksGenerationService",
                $"Copying '{Path.GetFileName(sourcePath)}' -> '{newName}{ext}'");

            ModelDoc2 doc =
                _swApp.OpenDoc6(
                    sourcePath,
                    DocumentTypeOf(sourcePath),
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (doc == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"CopyDocumentAs: could not open (errors={errors}): {sourcePath}"));
                return null;
            }

            bool savedAs = false;

            try
            {
                ActivateDocumentByPath(sourcePath);

                savedAs =
                    doc.Extension.SaveAs(
                        newPath,
                        (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        null,
                        ref errors,
                        ref warnings);

                if (!savedAs)
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception($"CopyDocumentAs: SaveAs failed (errors={errors}, warnings={warnings}): {newPath}"));
                    return null;
                }

                LoggerService.Log("SolidWorksGenerationService", "Copied document to " + newPath);
                return newPath;
            }
            finally
            {
                try { _swApp.CloseDoc(Path.GetFileName(savedAs ? newPath : sourcePath)); }
                catch { /* closing is best-effort */ }
            }
        }

        /// <summary>
        /// Hides the given part codes in EVERY view of a drawing, then saves it. Used on the
        /// non-standard change-part drawings: the bolts are fitted into the assembly so the
        /// model is complete, but they must not appear on the drawing.
        ///
        /// Matching is by file name without extension, at any level of the view's component
        /// tree, so a bolt nested inside a sub-assembly is found too. Best-effort throughout -
        /// a drawing that cannot be opened or a component that refuses to hide is logged and
        /// the run carries on; a drawing is never worth failing a built change part over.
        /// Returns the number of component instances hidden.
        /// </summary>
        // Fit the existing view group into a conservative drawing area.
        // Sheet coordinates and view outlines are in metres.
        private static bool LafOverlap(double[] a,double[] b,double gap)
        {
            return a[0]<b[2]+gap && a[2]>b[0]-gap && a[1]<b[3]+gap && a[3]>b[1]-gap;
        }

        private static double[] LafBounds(IEnumerable<View> views)
        {
            var boxes=views.Select(v=>v.GetOutline() as double[]).ToList();
            if(boxes.Count==0 || boxes.Any(b=>b==null || b.Length!=4 || b.Any(x=>double.IsNaN(x)||double.IsInfinity(x))))
                throw new IOException("Drawing view bounds unavailable.");
            return new[]{boxes.Min(b=>b[0]),boxes.Min(b=>b[1]),boxes.Max(b=>b[2]),boxes.Max(b=>b[3])};
        }

        private static void MoveLafView(View view,double x,double y)
        {
            var b=LafBounds(new[]{view});
            var p=view.Position as double[];
            if(p==null||p.Length<2) throw new IOException("View position unavailable.");
            view.Position=new[]{p[0]+x-(b[0]+b[2])/2,p[1]+y-(b[1]+b[3])/2};
        }

        private void FitLafDrawingViews(DrawingDoc drawing, ModelDoc2 model, double denominator)
        {
            var sheet=(Sheet)drawing.GetCurrentSheet();
            double width=0,height=0;
            sheet.GetSize(ref width,ref height);
            if(width<=0 || height<=0) throw new IOException("Invalid sheet size.");
            const double gap=0.005;
            var views=new List<View>();
            var sheetView=(View)drawing.GetFirstView();
            for(var v=sheetView==null?null:(View)sheetView.GetNextView();v!=null;v=(View)v.GetNextView()) views.Add(v);
            if(views.Count!=6) throw new IOException("Expected six master drawing views.");
            var byName=views.ToDictionary(v=>v.Name,StringComparer.OrdinalIgnoreCase);
            var front=byName["Drawing View1"];var side=byName["Drawing View2"];
            var upper=byName["Drawing View3"];var lower=byName["Drawing View4"];
            var isoLeft=byName["Drawing View6"];var isoRight=byName["Drawing View5"];
            var original=views.ToDictionary(v=>v.Name,v=>(double[])v.Position);
            var originalUse=views.ToDictionary(v=>v.Name,v=>v.UseSheetScale);
            var originalScale=views.ToDictionary(v=>v.Name,v=>v.ScaleDecimal);
            var annotations=new List<Tuple<View,Annotation,double[]>>();
            foreach(var v in views)
                for(var a=v.GetFirstAnnotation3() as Annotation;a!=null;a=a.GetNext3() as Annotation)
                {
                    if(a.GetType()!=(int)swAnnotationType_e.swDisplayDimension && a.GetType()!=(int)swAnnotationType_e.swNote) continue;
                    var p=a.GetPosition() as double[];
                    if(p!=null && p.Length>=2) annotations.Add(Tuple.Create(v,a,p));
                }
            // Measure the live BOM table using its annotation anchor and row/column sizes.
            // Protect the upper-right rectangle even if the table grows.
            double[] bom=null;
            foreach(var v in new[]{sheetView}.Concat(views))
            {
                if(v==null) continue;
                var table=v.GetFirstTableAnnotation() as TableAnnotation;
                while(table!=null)
                {
                    if(table.Type==(int)swTableAnnotationType_e.swTableAnnotation_BillOfMaterials)
                    {
                        var annotation=table.GetAnnotation() as Annotation;
                        var pos=annotation==null?null:annotation.GetPosition() as double[];
                        if(pos==null || pos.Length<2) throw new IOException("BOM anchor unavailable.");
                        double tw=0,th=0;
                        for(int c=0;c<table.ColumnCount;c++) tw+=table.GetColumnWidth(c);
                        for(int row=0;row<table.RowCount;row++) th+=table.GetRowHeight(row);
                        if(tw<=0||th<=0) throw new IOException("BOM dimensions unavailable.");
                        // Upper-right anchor assumed from approved master; conservative
                        // union also protects against a top-left annotation origin.
                        var b=new[]{Math.Max(0,pos[0]-tw),Math.Max(0,pos[1]-th),width,height};
                        bom=bom==null?b:new[]{Math.Min(bom[0],b[0]),Math.Min(bom[1],b[1]),width,height};
                    }
                    table=table.GetNext() as TableAnnotation;
                }
            }
            if(bom==null) throw new IOException("BOM table not found; layout not approved.");
            // Use the measured table width and height, not a fixed right-hand strip.
            var title=new[]{width*0.65,0.0,width,height*0.15};
            var props=sheet.GetProperties() as double[];
            if(props==null||props.Length<4||props[2]<=0||props[3]<=0) throw new IOException("Sheet scale unavailable.");
            double margin=0.012, spacing=0.012;
            double scale=1/denominator;
            LoggerService.Log("SolidWorksGenerationService","Linear working area scale 1:"+denominator);
                if(!sheet.SetScale(1,denominator,true,false)) throw new IOException("Cannot set sheet scale.");
                foreach(var v in views) v.UseSheetScale=1;
                if(!model.ForceRebuild3(false)) throw new IOException("Layout rebuild failed.");
                foreach(var v in views)
                {
                    LoggerService.Log("SolidWorksGenerationService","Actual view scale "+v.Name+"="+v.ScaleDecimal+" requested="+scale);
                    if(Math.Abs(v.ScaleDecimal-scale)>scale*0.0001)
                        throw new IOException("SolidWorks did not apply requested scale to "+v.Name);
                }
                var actual=views.ToDictionary(v=>v.Name,v=> {
                    var q=LafBounds(new[]{v});return new[]{q[2]-q[0],q[3]-q[1]};
                });
                double actualLeft=Math.Max(actual[front.Name][0],Math.Max(actual[upper.Name][0],actual[lower.Name][0]));
                double actualMid=Math.Max(actual[front.Name][1],actual[side.Name][1]);
                double actualOrthW=actualLeft+actual[side.Name][0];
                double actualOrthH=actualMid+actual[upper.Name][1]+actual[lower.Name][1];
                double x=margin+actualLeft/2;
                double y=(height-actualOrthH-2*spacing)/2+actual[lower.Name][1]+spacing+actualMid/2;
                MoveLafView(front,x,y);
                MoveLafView(side,x+actualLeft/2+spacing+actual[side.Name][0]/2,y);
                MoveLafView(lower,x,y-actualMid/2-spacing-actual[lower.Name][1]/2);
                MoveLafView(upper,x,y+actualMid/2+spacing+actual[upper.Name][1]/2);
                double start=margin+actualOrthW+2*spacing;
                double iy=(bom[1]+title[3])/2;
                MoveLafView(isoLeft,start+actual[isoLeft.Name][0]/2,iy);
                MoveLafView(isoRight,start+actual[isoLeft.Name][0]+spacing+actual[isoRight.Name][0]/2,iy);
                if(!model.ForceRebuild3(false)) throw new IOException("Position rebuild failed.");
                foreach(var item in annotations)
                {
                    var p=(double[])item.Item1.Position;var o=original[item.Item1.Name];var q=item.Item3;
                    double ratio=scale/originalScale[item.Item1.Name];
                    double ax=p[0]+(q[0]-o[0])*ratio,ay=p[1]+(q[1]-o[1])*ratio;
                    if(!item.Item2.SetPosition2(ax,ay,0)) LoggerService.Warning("SolidWorksGenerationService","Annotation reposition rejected; checking actual position: "+item.Item1.Name);
                }
                if(!model.ForceRebuild3(false)) throw new IOException("Annotation rebuild failed.");
                foreach(var v in views)
                {
                    var q=LafBounds(new[]{v});
                    if(q[0]<gap||q[1]<gap||q[2]>width-gap||q[3]>height-gap||LafOverlap(q,bom,gap)||LafOverlap(q,title,gap))
                        LoggerService.Warning("SolidWorksGenerationService","View outside safe area: "+v.Name);
                }
                for(int k=0;k<views.Count;k++)
                    for(int l=k+1;l<views.Count;l++)
                        if(LafOverlap(LafBounds(new[]{views[k]}),LafBounds(new[]{views[l]}),gap))
                            LoggerService.Warning("SolidWorksGenerationService","View overlap: "+views[k].Name+" / "+views[l].Name);
                foreach(var item in annotations)
                {
                    var p=item.Item2.GetPosition() as double[];
                    if(p==null||p.Length<2||p[0]<gap||p[1]<gap||p[0]>width-gap||p[1]>height-gap||
                        LafOverlap(new[]{p[0],p[1],p[0],p[1]},bom,gap)||LafOverlap(new[]{p[0],p[1],p[0],p[1]},title,gap))
                        LoggerService.Warning("SolidWorksGenerationService","Annotation outside safe area: "+item.Item1.Name);
                }
                LoggerService.Log("SolidWorksGenerationService","Layout checks completed at 1:"+denominator+"; annotations="+annotations.Count);
        }

        public bool PrepareLafDrawing(string drawingPath, string assemblyPath, string workOrder, string number, string customer, double denominator, bool fitAssembly = true)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(drawingPath) || !File.Exists(drawingPath))
                    throw new IOException("Numbered assembly drawing missing.");
                string root = Path.GetDirectoryName(Path.GetFullPath(assemblyPath)) + Path.DirectorySeparatorChar;
                if (!Path.GetFullPath(drawingPath).StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Path.GetDirectoryName(Path.GetFullPath(drawingPath)), Path.Combine(Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar)), "Drawings"), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Drawing is outside generated CAD folder.");
                var dependencies = _swApp.GetDocumentDependencies2(drawingPath, true, true, false) as object[];
                if (dependencies == null || dependencies.Length < 2 || dependencies.Length % 2 != 0)
                    throw new IOException("Drawing dependency audit unavailable.");
                bool assemblyFound = false;
                for (int i=1;i<dependencies.Length;i+=2)
                {
                    string reference = Convert.ToString(dependencies[i]);
                    if (!Path.IsPathRooted(reference) || !Path.GetFullPath(reference).StartsWith(root,StringComparison.OrdinalIgnoreCase) || !File.Exists(reference))
                        throw new IOException("Unsafe drawing reference: " + reference);
                    if (string.Equals(Path.GetFullPath(reference),Path.GetFullPath(assemblyPath),StringComparison.OrdinalIgnoreCase)) assemblyFound=true;
                }
                if (!assemblyFound) throw new IOException("Drawing does not reference generated assembly.");
                int errors=0, warnings=0;
                ModelDoc2 model = _swApp.OpenDoc6(drawingPath,(int)swDocumentTypes_e.swDocDRAWING,(int)swOpenDocOptions_e.swOpenDocOptions_Silent,"",ref errors,ref warnings);
                var drawing = model as DrawingDoc;
                if (drawing == null || errors != 0 || warnings != 0)
                    throw new IOException("Drawing open errors/warnings: " + errors + "/" + warnings);
                if (!string.Equals(Path.GetFullPath(model.GetPathName()),Path.GetFullPath(drawingPath),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Wrong drawing opened.");
                var props = model.Extension.CustomPropertyManager[""];
                var values = new Dictionary<string,string> { {"PART NUMBER",number},{"DRAWING NUMBER",number},{"WORK ORDER",workOrder},{"CUSTOMER",customer ?? ""},{"DATE",DateTime.Now.ToString("yyyy-MM-dd")} };
                foreach (var pair in values)
                    props.Add3(pair.Key,(int)swCustomInfoType_e.swCustomInfoText,pair.Value,(int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd);
                if (!model.ForceRebuild3(false)) throw new IOException("Drawing rebuild reported failure.");
                var sheets = drawing.GetSheetNames() as object[];
                if (sheets == null || sheets.Length == 0) throw new IOException("No drawing sheets.");
                int views = 0;
                foreach (object sheet in sheets)
                {
                    if (!drawing.ActivateSheet(Convert.ToString(sheet))) throw new IOException("Cannot activate drawing sheet.");
                    if (fitAssembly) FitLafDrawingViews(drawing, model, denominator);
                    var view = (View)drawing.GetFirstView();
                    if (view != null) view = (View)view.GetNextView();
                    while (view != null)
                    {
                        views++;
                        string reference = view.GetReferencedModelName();
                        if (string.IsNullOrWhiteSpace(reference) || !Path.IsPathRooted(reference) || !Path.GetFullPath(reference).StartsWith(root,StringComparison.OrdinalIgnoreCase) || !File.Exists(reference))
                            throw new IOException("Unverified drawing view reference: " + reference);
                        var annotation = view.GetFirstAnnotation3() as Annotation;
                        while (annotation != null)
                        {
                            if (annotation.IsDangling()) throw new IOException("Dangling drawing annotation in sheet " + sheet);
                            annotation = annotation.GetNext3() as Annotation;
                        }
                        view = (View)view.GetNextView();
                    }
                }
                if (views == 0) throw new IOException("No model drawing views.");
                errors=0; warnings=0;
                if (!model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent,ref errors,ref warnings) || errors != 0 || warnings != 0)
                    throw new IOException("Drawing save errors/warnings: " + errors + "/" + warnings);
                LoggerService.Log("SolidWorksGenerationService","Numbered drawing saved; verified views: " + views);
                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService","Drawing requires review; exports must be skipped: " + ex.Message);
                return false;
            }
        }

        // Audit every packed drawing, including drawings of unchanged components.
        public void AuditLafDrawingFiles(string drawingFolder, string cadFolder)
        {
            string root = Path.GetFullPath(cadFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (string path in Directory.GetFiles(drawingFolder, "*.slddrw"))
            {
                GenerationCancellation.ThrowIfCancelled("drawing dependency audit");
                var deps = _swApp.GetDocumentDependencies2(path, true, true, false) as object[];
                if (deps == null || deps.Length < 2 || deps.Length % 2 != 0)
                    throw new IOException("Cannot verify drawing dependencies: " + path);
                for (int i = 1; i < deps.Length; i += 2)
                {
                    string reference = Convert.ToString(deps[i]);
                    if (!Path.IsPathRooted(reference) || !Path.GetFullPath(reference).StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(reference))
                        throw new IOException("Unsafe drawing dependency: " + reference);
                }
            }
        }

        public bool LafPartExportRequested(string path, string property)
        {
            var model = _swApp.GetOpenDocumentByName(path) as ModelDoc2;
            if (model == null || !string.Equals(model.GetPathName(), path, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Generated part not loaded: " + path);
            string stored, resolved;
            bool wasResolved;
            model.Extension.CustomPropertyManager[""].Get5(property, false, out stored, out resolved, out wasResolved);
            return string.Equals((string.IsNullOrWhiteSpace(resolved) ? stored : resolved)?.Trim(), "YES", StringComparison.OrdinalIgnoreCase);
        }

        public bool ExportLafFile(string source, string destination, bool dxf = false)
        {
            try
            {
                GenerationCancellation.ThrowIfCancelled("CAD export");
                if (File.Exists(destination)) throw new IOException("Export destination exists: " + destination);
                int errors = 0, warnings = 0;
                var model = _swApp.GetOpenDocumentByName(source) as ModelDoc2;
                if (model == null || !string.Equals(model.GetPathName(), source, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Export source is not loaded: " + source);
                ActivateDocumentByPath(source);
                object exportData = null;
                bool isPdf = string.Equals(Path.GetExtension(destination), ".pdf", StringComparison.OrdinalIgnoreCase);
                if (isPdf)
                {
                    var drawing = model as DrawingDoc;
                    var names = drawing == null ? null : drawing.GetSheetNames() as Array;
                    if (names == null) throw new IOException("Cannot retrieve PDF drawing sheets.");
                    var sheets = names.Cast<object>().Select(x => Convert.ToString(x))
                        .Where(x => !string.IsNullOrWhiteSpace(x) && !string.Equals(x, "DXF", StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (sheets.Length == 0) throw new IOException("No eligible PDF sheets (DXF excluded).");
                    var pdf = _swApp.GetExportFileData((int)swExportDataFileType_e.swExportPdfData) as ExportPdfData;
                    if (pdf == null) throw new IOException("Cannot initialize PDF export data.");
                    if (!pdf.SetSheets((int)swExportDataSheetsToExport_e.swExportData_ExportSpecifiedSheets, sheets))
                        throw new IOException("Cannot select PDF sheets: " + string.Join(", ", sheets));
                    pdf.ViewPdfAfterSaving = false;
                    exportData = pdf;
                    LoggerService.Log("SolidWorksGenerationService", "PDF sheets: " + string.Join(", ", sheets));
                }
                if (dxf)
                {
                    var drawing = model as DrawingDoc;
                    if (drawing == null || !drawing.ActivateSheet("DXF"))
                        throw new IOException("DXF sheet missing: " + source);
                    var sheet = drawing.GetCurrentSheet() as Sheet;
                    var props = sheet == null ? null : sheet.GetProperties() as double[];
                    if (props == null || props.Length < 4 || props[2] <= 0 || props[3] <= 0)
                        throw new IOException("Cannot read DXF sheet scale.");
                    bool changed = Math.Abs(props[2] / props[3] - 1.0) > 0.000001;
                    if (changed && !sheet.SetScale(1, 1, true, false))
                        throw new IOException("Cannot set DXF sheet scale to 1:1.");
                    var view = drawing.GetFirstView() as View;
                    if (view != null) view = view.GetNextView() as View;
                    while (view != null)
                    {
                        if (Math.Abs(view.ScaleDecimal - 1.0) > 0.000001)
                        {
                            view.UseSheetScale = 1;
                            changed = true;
                        }
                        view = view.GetNextView() as View;
                    }
                    if (changed && !model.ForceRebuild3(false))
                        throw new IOException("DXF drawing rebuild failed.");
                    props = sheet.GetProperties() as double[];
                    if (props == null || props.Length < 4 || props[2] <= 0 || props[3] <= 0 ||
                        Math.Abs(props[2] / props[3] - 1.0) > 0.000001)
                        throw new IOException("DXF sheet scale verification failed.");
                    view = drawing.GetFirstView() as View;
                    if (view != null) view = view.GetNextView() as View;
                    while (view != null)
                    {
                        if (Math.Abs(view.ScaleDecimal - 1.0) > 0.000001)
                            throw new IOException("DXF view scale verification failed: " + view.Name);
                        view = view.GetNextView() as View;
                    }
                    if (changed)
                    {
                        int saveErrors = 0, saveWarnings = 0;
                        if (!model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref saveErrors, ref saveWarnings)
                            || saveErrors != 0 || saveWarnings != 0)
                            throw new IOException("Cannot save corrected DXF drawing: " + saveErrors + "/" + saveWarnings);
                    }
                    LoggerService.Log("SolidWorksGenerationService", changed ? "DXF scale corrected and saved: 1:1" : "DXF scale already 1:1.");
                }
                int multiSheet = (int)swUserPreferenceIntegerValue_e.swDxfMultiSheetOption;
                int noScale = (int)swUserPreferenceIntegerValue_e.swDxfOutputNoScale;
                int oldMulti = 0, oldScale = 0;
                bool restore = false;
                try
                {
                    if (dxf)
                    {
                        oldMulti = _swApp.GetUserPreferenceIntegerValue(multiSheet);
                        oldScale = _swApp.GetUserPreferenceIntegerValue(noScale);
                        restore = true;
                        if (!_swApp.SetUserPreferenceIntegerValue(multiSheet, (int)swDxfMultiSheet_e.swDxfActiveSheetOnly)
                            || !_swApp.SetUserPreferenceIntegerValue(noScale, 1))
                            throw new IOException("Cannot configure active-sheet-only 1:1 DXF export.");
                    }
                    if (isPdf || dxf) model.ClearSelection2(true);
                    if (!model.Extension.SaveAs(destination, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent | (int)swSaveAsOptions_e.swSaveAsOptions_Copy,
                        exportData, ref errors, ref warnings) || errors != 0 || warnings != 0 || !File.Exists(destination)
                        || ((isPdf || dxf) && new FileInfo(destination).Length == 0))
                        throw new IOException("Export failed, empty, or reported warnings: " + errors + "/" + warnings);
                }
                finally
                {
                    if (restore)
                    {
                        bool multiRestored = _swApp.SetUserPreferenceIntegerValue(multiSheet, oldMulti);
                        bool scaleRestored = _swApp.SetUserPreferenceIntegerValue(noScale, oldScale);
                        if (!multiRestored || !scaleRestored)
                            LoggerService.Warning("SolidWorksGenerationService", "Could not restore original DXF export preferences.");
                    }
                }
                LoggerService.Log("SolidWorksGenerationService", "Export saved: " + destination);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService", "Export requires review: " + destination + ": " + ex.Message);
                return false;
            }
        }

        public int HideComponentsInDrawing(string drawingPath, IEnumerable<string> partCodes)
        {
            if (string.IsNullOrWhiteSpace(drawingPath) || !File.Exists(drawingPath))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "HideComponentsInDrawing: no drawing at '" + drawingPath + "'; nothing hidden.");
                return 0;
            }

            var wanted = new HashSet<string>(
                (partCodes ?? Enumerable.Empty<string>())
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Select(c => c.Trim()),
                StringComparer.OrdinalIgnoreCase);

            if (wanted.Count == 0)
            {
                LoggerService.Log("SolidWorksGenerationService",
                    "HideComponentsInDrawing: no part codes given for '" +
                    Path.GetFileName(drawingPath) + "'; nothing to hide.");
                return 0;
            }

            ModelDoc2 drawingModel = null;
            int hidden = 0;
            int views = 0;

            try
            {
                // A vault copy is often read-only, and a read-only drawing cannot be saved.
                try { File.SetAttributes(drawingPath, File.GetAttributes(drawingPath) & ~FileAttributes.ReadOnly); }
                catch { /* best effort */ }

                int errors = 0;
                int warnings = 0;

                drawingModel = _swApp.OpenDoc6(
                    drawingPath,
                    (int)swDocumentTypes_e.swDocDRAWING,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    "",
                    ref errors,
                    ref warnings);

                var drawing = drawingModel as DrawingDoc;

                if (drawing == null)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"HideComponentsInDrawing: could not open '{Path.GetFileName(drawingPath)}' as a " +
                        $"drawing (errors={errors}, warnings={warnings}); bolts NOT hidden.");
                    return 0;
                }

                // GetFirstView returns the SHEET; the drawing views hang off it as siblings.
                var view = (View)drawing.GetFirstView();
                if (view != null)
                    view = (View)view.GetNextView();

                // Every component name the views actually hold, so a no-match can be diagnosed
                // from the log instead of needing another run.
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                while (view != null)
                {
                    views++;
                    hidden += HideInView(view, wanted, seen);
                    view = (View)view.GetNextView();
                }

                if (hidden > 0)
                {
                    drawingModel.EditRebuild3();
                    drawingModel.Save3(
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);

                    LoggerService.Log("SolidWorksGenerationService",
                        $"Drawing '{Path.GetFileName(drawingPath)}': hid {hidden} bolt instance(s) " +
                        $"across {views} view(s) and saved it.");
                }
                else
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Drawing '{Path.GetFileName(drawingPath)}': NOTHING matched across {views} " +
                        $"view(s), so no bolt was hidden." + System.Environment.NewLine +
                        "        looked for : " + string.Join(", ", wanted.OrderBy(w => w)) + System.Environment.NewLine +
                        "        views hold : " +
                        (seen.Count == 0
                            ? "(no components at all - the views may be of a part, not the assembly)"
                            : string.Join(", ", seen.OrderBy(s => s))));
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"HideComponentsInDrawing failed for '{Path.GetFileName(drawingPath)}': {ex.Message} " +
                    "(the drawing is left as it was; hide the bolts by hand).");
            }
            finally
            {
                try
                {
                    if (drawingModel != null)
                        _swApp.CloseDoc(drawingModel.GetTitle());
                }
                catch { /* best effort */ }
            }

            return hidden;
        }

        /// <summary>
        /// Hides every component of one drawing view whose file name matches, at any depth.
        ///
        /// Visibility here is PER VIEW, which is what DrawingComponent.Visible controls - the
        /// model's own component visibility is not touched, so the bolts stay in the assembly
        /// and only vanish from the drawing. A view with no model (a detail or note view) has
        /// no root component and simply yields nothing.
        /// </summary>
        private static int HideInView(View view, HashSet<string> wanted, HashSet<string> seen)
        {
            DrawingComponent root;

            try
            {
                root = view.RootDrawingComponent;
            }
            catch (Exception ex)
            {
                LoggerService.Debug("SolidWorksGenerationService",
                    $"   view '{SafeViewName(view)}': no component tree ({ex.Message}); skipped.");
                return 0;
            }

            if (root == null)
                return 0;

            return HideInDrawingComponent(root, wanted, seen, SafeViewName(view));
        }

        /// <summary>
        /// Depth-first walk of one view's drawing-component tree, hiding matches. Recurses into
        /// sub-assemblies so a bolt nested below the top level is still found.
        /// </summary>
        private static int HideInDrawingComponent(
            DrawingComponent node, HashSet<string> wanted, HashSet<string> seen, string viewName)
        {
            int hidden = 0;

            string path = null;

            try
            {
                Component2 comp = node.Component;
                if (comp != null)
                    path = comp.GetPathName();
            }
            catch { /* a node without a resolvable model: fall through to its children */ }

            if (!string.IsNullOrEmpty(path))
                seen.Add(Path.GetFileNameWithoutExtension(path));

            if (!string.IsNullOrEmpty(path) &&
                MatchesWanted(Path.GetFileNameWithoutExtension(path), wanted))
            {
                try
                {
                    node.Visible = false;
                    hidden++;

                    LoggerService.Debug("SolidWorksGenerationService",
                        $"   view '{viewName}': hid '{Path.GetFileNameWithoutExtension(path)}'.");
                }
                catch (Exception ex)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"   view '{viewName}': could not hide " +
                        $"'{Path.GetFileNameWithoutExtension(path)}': {ex.Message}");
                }
            }

            object[] children = null;

            try { children = node.GetChildren() as object[]; }
            catch { /* leaf */ }

            if (children != null)
            {
                foreach (object o in children)
                {
                    var child = o as DrawingComponent;
                    if (child != null)
                        hidden += HideInDrawingComponent(child, wanted, seen, viewName);
                }
            }

            return hidden;
        }

        private static string SafeViewName(View view)
        {
            try { return view.GetName2(); }
            catch { return "?"; }
        }

        /// <summary>
        /// True when a drawing component's file name is one of the wanted parts. Exact name first;
        /// failing that, the leading DIGITS are compared, because the sheet names a bolt by its
        /// bare number ("504614800002031") while the file on disk carries a suffix
        /// ("504614800002031_INN"). Without that, nothing ever matched.
        /// </summary>
        private static bool MatchesWanted(string fileName, HashSet<string> wanted)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;

            if (wanted.Contains(fileName))
                return true;

            string stem = LeadingDigits(fileName);

            if (stem.Length == 0)
                return false;

            foreach (string w in wanted)
            {
                if (string.Equals(LeadingDigits(w), stem, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>"504614800002031_INN" -> "504614800002031". Empty when it starts with a letter.</summary>
        private static string LeadingDigits(string text)
        {
            var sb = new System.Text.StringBuilder();

            foreach (char c in (text ?? string.Empty).Trim())
            {
                if (char.IsDigit(c))
                    sb.Append(c);
                else
                    break;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Copies the drawing that sits BESIDE a source model (same folder, same base
        /// name, .slddrw) into <paramref name="targetFolder"/> renamed to
        /// <paramref name="newBaseName"/> - the new assembly's name, so the drawing
        /// travels with it. Returns the new drawing path, or null when the source model
        /// has no drawing beside it (not an error - many change parts have none).
        ///
        /// NOTE: this is a file copy + rename only. The copied drawing's internal model
        /// reference still points at the SOURCE model; re-pointing a drawing's reference
        /// needs a confirmed SOLIDWORKS/Document-Manager API on the target machine and is
        /// intentionally left out here so the build stays compile-safe. The gap is logged.
        /// </summary>
        public string CopyDrawingForModel(string sourceModelPath, string targetFolder, string newBaseName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sourceModelPath) || string.IsNullOrWhiteSpace(newBaseName))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "CopyDrawingForModel: no source model path or new name given; drawing NOT copied " +
                        $"(source='{sourceModelPath}', newName='{newBaseName}').");
                    return null;
                }

                string sourceDrawing = Path.ChangeExtension(sourceModelPath, ".slddrw");

                if (!File.Exists(sourceDrawing))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "DRAWING NOT FOUND beside " + Path.GetFileName(sourceModelPath) + " (looked for '" +
                        sourceDrawing + "'); no drawing was copied for this change part.");
                    return null;
                }

                Directory.CreateDirectory(targetFolder);
                string destDrawing = Path.Combine(targetFolder, newBaseName + ".slddrw");

                File.Copy(sourceDrawing, destDrawing, true);

                // A vault copy is often read-only; clear it so the drawing can be opened,
                // re-pointed and checked in later.
                try { File.SetAttributes(destDrawing, File.GetAttributes(destDrawing) & ~FileAttributes.ReadOnly); }
                catch { /* attribute clear is best-effort */ }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Copied drawing '{Path.GetFileName(sourceDrawing)}' -> '{Path.GetFileName(destDrawing)}'. " +
                    "Its model reference still points at the source model - re-point/verify before use.");

                return destDrawing;
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "CopyDrawingForModel failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>Case-insensitive replace of every occurrence (String.Replace is case-sensitive).</summary>
        private static string ReplaceCaseInsensitive(string input, string search, string replacement)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(search))
                return input;

            var sb = new StringBuilder();
            int index = 0;

            while (true)
            {
                int found = input.IndexOf(search, index, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    sb.Append(input.Substring(index));
                    break;
                }

                sb.Append(input.Substring(index, found - index));
                sb.Append(replacement);
                index = found + search.Length;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Removes the assembly-level equations that DRIVE dimensions INSIDE component parts
        /// (external references whose target name ends in ".Part", e.g.
        /// "D1@Boss-Extrude1@&lt;part&gt;.Part" = "ofbg1t"). By the time this runs the vial
        /// dimensions are already BAKED into the component files, so dropping these links
        /// loses no geometry - but it stops SOLIDWORKS from trying to WRITE through the
        /// external reference on every open. That write fails ("Equation N not evaluated
        /// because dimension is read-only") whenever the component is opened non-editable
        /// (checked-in / vault / locked reference), which is exactly the dialog the operator
        /// hits. The INTERNAL derived equations (bd -> ifwth -> assembly sketch dims) stay.
        /// Deletes from the last index backward so earlier indices remain valid. Returns the
        /// number stripped. Best-effort and fully logged; never throws out.
        /// </summary>
        public int StripComponentDrivingEquations(string assemblyPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "StripComponentDrivingEquations: file not found: " + assemblyPath);
                return 0;
            }

            int errors = 0;
            int warnings = 0;

            ModelDoc2 model =
                _swApp.OpenDoc6(
                    assemblyPath,
                    DocumentTypeOf(assemblyPath),
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (model == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"StripComponentDrivingEquations: could not open (errors={errors}): {assemblyPath}"));
                return 0;
            }

            int stripped = 0;

            try
            {
                ActivateDocumentByPath(assemblyPath);

                EquationMgr eqMgr = model.GetEquationMgr();
                if (eqMgr == null)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "StripComponentDrivingEquations: no equation manager on " + assemblyPath);
                    return 0;
                }

                for (int i = eqMgr.GetCount() - 1; i >= 0; i--)
                {
                    string text = eqMgr.get_Equation(i);
                    if (string.IsNullOrEmpty(text))
                        continue;

                    string name = ExtractQuotedName(text);
                    if (string.IsNullOrEmpty(name))
                        continue;

                    // Drive-into-component external reference: "...@<component>.Part".
                    if (name.IndexOf('@') >= 0 &&
                        name.EndsWith(".Part", StringComparison.OrdinalIgnoreCase))
                    {
                        eqMgr.Delete(i);
                        stripped++;

                        LoggerService.Log("SolidWorksGenerationService",
                            $"   Stripped component-driving equation[{i}]: {text}");
                    }
                }

                if (stripped == 0)
                {
                    LoggerService.Log("SolidWorksGenerationService",
                        "No component-driving (@..Part) equations to strip in " + Path.GetFileName(assemblyPath));
                    return 0;
                }

                try { eqMgr.EvaluateAll(); } catch { /* transient - rebuild reports it */ }

                if (!model.ForceRebuild3(false))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Rebuild after stripping component-driving equations reported errors on " + assemblyPath);
                    LogRebuildErrors(model);
                }

                bool saved =
                    model.Save3(
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        ref errors,
                        ref warnings);

                if (!saved)
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception($"StripComponentDrivingEquations: save failed (errors={errors}): {assemblyPath}"));
                    return stripped;
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Stripped {stripped} component-driving equation(s) from '{Path.GetFileName(assemblyPath)}'. " +
                    "The vial dimensions stay baked in the component files, so it opens without the " +
                    "'dimension is read-only' equation errors.");

                return stripped;
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "StripComponentDrivingEquations failed for " + assemblyPath + ": " + ex.Message);
                return stripped;
            }
            finally
            {
                try { _swApp.CloseDoc(Path.GetFileName(assemblyPath)); }
                catch { /* closing is best-effort */ }
            }
        }

        /// <summary>
        /// Copies a part/assembly AND every component it references (and any drawing beside
        /// it) into <paramref name="targetFolder"/> under NEW names, repointing every
        /// reference to the copies - SOLIDWORKS "Pack and Go". Because each component is
        /// copied and re-referenced to the copied parent, this is what BREAKS a skeleton /
        /// library link: the result no longer depends on the original files.
        ///
        /// Naming: the top document (and the first drawing) get <paramref name="topNewBaseName"/>;
        /// every other component gets a fresh number from <paramref name="nextComponentNumber"/>
        /// (the inner PARTS keep plain PDM numbers - only the assembly and its drawing carry
        /// the size-tagged name, per the agreed convention). Toolbox hardware is left standard
        /// (not copied). Uses the exact IPackAndGo signatures on this machine's interop.
        /// </summary>
        /// <summary>
        /// After the most recent <see cref="RunPackAndGo"/>, maps each ORIGINAL component
        /// base name (e.g. "IF SW", "OW SW") to the full path of its renamed copy. Lets a
        /// caller act on a specific renumbered component by its skeleton name even though
        /// the file on disk is now a DBGPART number. Rebuilt fresh on every call.
        /// </summary>
        public Dictionary<string, string> LastPackAndGoNewPathByOldBase { get; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// EXACT part numbers (from the workbook's "Rename skip" sheet) whose components Pack
        /// and Go must NOT rename or copy - they stay referenced from the library. In ADDITION,
        /// any component whose number's FIRST CHARACTER is '5' (bought-out) is always skipped.
        /// Set once at the start of a run; null/empty means only the first-character rule applies.
        /// </summary>
        public HashSet<string> RenameSkipExactNumbers { get; set; }

        /// <summary>
        /// True when a Pack-and-Go component must keep its original number and library location
        /// (not renamed, not copied): its number's FIRST CHARACTER is '5' (bought-out), OR it is
        /// listed in the "Rename skip" sheet - matched on the full base name or on the number
        /// before a '_INN'/'_CON' style suffix.
        /// </summary>
        private bool ShouldSkipRename(string baseName)
        {
            if (string.IsNullOrWhiteSpace(baseName))
                return false;

            string b = baseName.Trim();

            // Bought-out parts: first character '5'.
            if (b.Length > 0 && b[0] == '5')
                return true;

            if (RenameSkipExactNumbers == null || RenameSkipExactNumbers.Count == 0)
                return false;

            if (RenameSkipExactNumbers.Contains(b))
                return true;

            int us = b.IndexOf('_');
            if (us > 0 && RenameSkipExactNumbers.Contains(b.Substring(0, us)))
                return true;

            return false;
        }

        public bool RunPackAndGo(
            string sourcePath,
            string targetFolder,
            string topNewBaseName,
            Func<string> nextComponentNumber,
            out string newTopPath,
            out string newDrawingPath)
        {
            newTopPath = null;
            newDrawingPath = null;
            LastPackAndGoNewPathByOldBase.Clear();

            // Pack and Go runs through the PDM add-in, which raises the SOLIDWORKS window;
            // re-assert the batch (hidden) state around it.
            ApplyVisibility();

            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                throw new Exception("Pack and Go: source not found: " + sourcePath);

            Directory.CreateDirectory(targetFolder);

            int errors = 0;
            int warnings = 0;

            ModelDoc2 model =
                _swApp.OpenDoc6(
                    sourcePath,
                    DocumentTypeOf(sourcePath),
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (model == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"Pack and Go: could not open (errors={errors}): {sourcePath}"));
                return false;
            }

            string sourceTitle = model.GetTitle();

            try
            {
                ActivateDocumentByPath(sourcePath);

                ModelDocExtension ext = model.Extension;
                PackAndGo pg = ext.GetPackAndGo();

                pg.IncludeDrawings = true;              // carry the drawing beside the model
                pg.IncludeSimulationResults = false;
                pg.IncludeToolboxComponents = false;    // toolbox hardware stays standard
                pg.IncludeSuppressed = false;
                pg.FlattenToSingleFolder = true;

                string folder = targetFolder.EndsWith("\\") ? targetFolder : targetFolder + "\\";
                pg.SetSaveToName(true, folder);

                object namesObj;
                if (!pg.GetDocumentNames(out namesObj) || !(namesObj is string[]))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Pack and Go: could not read the document list for " + sourcePath);
                    return false;
                }

                string[] names = (string[])namesObj;

                // Pack and Go can only carry a drawing that EXISTS beside its model - it never
                // creates one. So when a change part comes out with only the assembly drawing,
                // the answer is in this list: name every drawing SOLIDWORKS offered and how many
                // models are in the set, so the two can be compared without another run.
                var drawingsInSet = names
                    .Where(n => string.Equals(Path.GetExtension(n), ".slddrw", StringComparison.OrdinalIgnoreCase))
                    .Select(Path.GetFileName)
                    .ToList();

                LoggerService.Log("SolidWorksGenerationService",
                    $"Pack and Go set for '{Path.GetFileName(sourcePath)}': {names.Length} document(s) = " +
                    $"{names.Length - drawingsInSet.Count} model(s) + {drawingsInSet.Count} drawing(s). " +
                    (drawingsInSet.Count == 0
                        ? "NO drawings at all - none exist beside these models in the library."
                        : "Drawings: " + string.Join(", ", drawingsInSet) +
                          ". A model with no drawing listed here has none beside it in the library; " +
                          "place one there and it is copied and renamed automatically."));

                // The default save-to array is in the same order as names; we only swap the
                // file-NAME part of each entry for our new name.
                object saveObj, statusObj;
                pg.GetDocumentSaveToNames(out saveObj, out statusObj);

                string[] saveTo = (saveObj is string[]) ? (string[])saveObj : new string[names.Length];
                if (saveTo.Length != names.Length)
                    saveTo = new string[names.Length];

                // Two passes. Pass 1 names every MODEL: the top gets topNewBaseName, every
                // other component gets its own fresh number, and we remember old-base ->
                // new-base. Pass 2 names each DRAWING after the model it belongs to (a
                // drawing X.slddrw follows model X) - so the ASSEMBLY drawing ends up with
                // the assembly name and each PART drawing follows that part's new number.
                var newBaseByIndex = new string[names.Length];
                var newBaseByOldModelBase =
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                // Components that must NOT be renamed or copied (bought-out parts whose number
                // starts with '5', plus any listed in the "Rename skip" sheet). They keep their
                // original file + location, and the packed assembly references them there.
                var skipIdx = new HashSet<int>();
                var skippedOldBases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < names.Length; i++)
                {
                    string src = names[i];
                    string extn = (Path.GetExtension(src) ?? string.Empty).ToLowerInvariant();
                    if (extn == ".slddrw")
                        continue;   // drawings handled in pass 2

                    bool isTop = string.Equals(src, sourcePath, StringComparison.OrdinalIgnoreCase);
                    string oldBase = Path.GetFileNameWithoutExtension(src);

                    // Never skip the TOP - that IS the change part we are creating.
                    if (!isTop && ShouldSkipRename(oldBase))
                    {
                        skipIdx.Add(i);
                        skippedOldBases.Add(oldBase);
                        continue;   // leave newBaseByIndex[i] null; the save-to pass keeps it in place
                    }

                    string newBase = isTop ? topNewBaseName : nextComponentNumber();

                    newBaseByIndex[i] = newBase;
                    newBaseByOldModelBase[oldBase] = newBase;

                    if (isTop)
                        newTopPath = Path.Combine(targetFolder, newBase + Path.GetExtension(src));
                }

                bool asmDrawingAssigned = false;

                for (int i = 0; i < names.Length; i++)
                {
                    string src = names[i];
                    string extn = (Path.GetExtension(src) ?? string.Empty).ToLowerInvariant();
                    if (extn != ".slddrw")
                        continue;

                    string oldBase = Path.GetFileNameWithoutExtension(src);

                    // A drawing of a skipped (bought-out) model is skipped too - stays in place.
                    if (skippedOldBases.Contains(oldBase))
                    {
                        skipIdx.Add(i);
                        continue;
                    }

                    string mapped;
                    string newBase;
                    if (newBaseByOldModelBase.TryGetValue(oldBase, out mapped))
                    {
                        // Drawing of a model in the pack set: follow that model's new name.
                        newBase = mapped;
                    }
                    else
                    {
                        // A stray drawing whose model is not in the set: fall back to the
                        // assembly name, suffixing if that name is already taken.
                        newBase = asmDrawingAssigned ? topNewBaseName + "_drw" + i : topNewBaseName;
                    }

                    newBaseByIndex[i] = newBase;

                    // The drawing that ends up with the assembly name is THE assembly drawing.
                    if (string.Equals(newBase, topNewBaseName, StringComparison.OrdinalIgnoreCase))
                    {
                        asmDrawingAssigned = true;
                        if (newDrawingPath == null)
                            newDrawingPath = Path.Combine(targetFolder, newBase + Path.GetExtension(src));
                    }
                }

                for (int i = 0; i < names.Length; i++)
                {
                    string src = names[i];

                    if (skipIdx.Contains(i))
                    {
                        // Bought-out / rename-skip: keep the ORIGINAL file and location; the
                        // packed assembly references it there. Not renamed, not copied to the
                        // output. It is deliberately NOT added to LastPackAndGoNewPathByOldBase.
                        saveTo[i] = src;
                        LoggerService.Debug("SolidWorksGenerationService",
                            $"   Pack&Go SKIP (bought-out/rename-skip): '{Path.GetFileName(src)}' " +
                            "stays referenced from the library.");
                        continue;
                    }

                    string newBase = newBaseByIndex[i];
                    if (string.IsNullOrEmpty(newBase))
                        newBase = nextComponentNumber();   // safety: never leave a document unnamed

                    string dest = Path.Combine(targetFolder, newBase + Path.GetExtension(src));
                    saveTo[i] = dest;

                    // Remember old base -> new full path for MODELS only (a drawing shares its
                    // model's old base; we want the .sldprt/.sldasm copy, not the .slddrw). Lets
                    // the caller find e.g. the renumbered "IF SW" / "OW SW" part afterwards.
                    string srcExt = (Path.GetExtension(src) ?? string.Empty).ToLowerInvariant();
                    if (srcExt != ".slddrw")
                        LastPackAndGoNewPathByOldBase[Path.GetFileNameWithoutExtension(src)] = dest;

                    // Per-document rename lines (27 per pack) are bulk; the summary line after
                    // SavePackAndGo reports the count. Keep the detail at Debug.
                    LoggerService.Debug("SolidWorksGenerationService",
                        $"   Pack&Go: '{Path.GetFileName(src)}' -> '{Path.GetFileName(dest)}'");
                }

                if (skipIdx.Count > 0)
                    LoggerService.Log("SolidWorksGenerationService",
                        $"Pack and Go: {skipIdx.Count} bought-out/rename-skip document(s) left " +
                        "referenced from the library (not renamed, not copied).");

                if (!pg.SetDocumentSaveToNames(saveTo))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Pack and Go: SetDocumentSaveToNames returned false for " + sourcePath +
                        " (the rename may not have been applied).");
                }

                ext.SavePackAndGo(pg);

                // Vault source files are READ-ONLY, and Pack and Go preserves that attribute
                // on every copy. A read-only COMPONENT part has read-only dimensions, so the
                // assembly's driving equations ("D1@..@<part>.Part = ifwth") cannot evaluate -
                // SOLIDWORKS reports "Equation N not evaluated because dimension is read-only"
                // and the component geometry never updates. Clear read-only on every produced
                // file so the whole change part is editable and its equations can drive it.
                int cleared = 0;
                foreach (string produced in saveTo)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(produced) || !File.Exists(produced))
                            continue;

                        FileAttributes attrs = File.GetAttributes(produced);
                        if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                        {
                            File.SetAttributes(produced, attrs & ~FileAttributes.ReadOnly);
                            cleared++;
                        }
                    }
                    catch (Exception attrEx)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            "Could not clear read-only on " + produced + ": " + attrEx.Message);
                    }
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Pack and Go saved {names.Length} document(s) from '{Path.GetFileName(sourcePath)}' " +
                    $"into '{targetFolder}' (top -> '{topNewBaseName}'). References repointed to the copies; " +
                    $"read-only cleared on {cleared} file(s).");
            }
            catch (Exception ex)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception("Pack and Go failed for " + sourcePath + ": " + ex.Message, ex));
                return false;
            }
            finally
            {
                try { _swApp.CloseDoc(sourceTitle); }
                catch { /* closing is best-effort */ }
            }

            if (string.IsNullOrEmpty(newTopPath) || !File.Exists(newTopPath))
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception("Pack and Go did not produce the top document for " + sourcePath +
                                  " (expected '" + (newTopPath ?? "<null>") + "')."));
                return false;
            }

            if (newDrawingPath != null && !File.Exists(newDrawingPath))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Pack and Go: the drawing was expected but is not on disk: " + newDrawingPath);
                newDrawingPath = null;
            }

            return true;
        }

        /// <summary>
        /// Pack and Go that RELOCATES a whole assembly - its parts and their drawings -
        /// into <paramref name="targetFolder"/> WITHOUT renaming anything: every file keeps
        /// its original PDM number / part code. Used for the turntable GUIDE change parts,
        /// which the operator wants organised into per-vial folders but whose numbers must
        /// NOT change. References are repointed to the copies and read-only is cleared.
        /// Returns the copied top assembly and its drawing (both with original names).
        /// Best-effort: any failure is logged and returns false; the run continues.
        /// </summary>
        // Inspect the dependency graph before permitting equation edits. Do not
        // break in-context references between documents inside the copied skeleton.
        public void SaveLafDocuments(string top, string folder, IDictionary<string,string> numbers = null)
        {
            AuditLafDependencies(top, folder);
            var assembly = ActiveModel;
            var docs = new Dictionary<string,ModelDoc2>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in (object[])ActiveAssembly.GetComponents(false))
            {
                var component = (Component2)item;
                if (component.IsSuppressed()) continue;
                var doc = component.GetModelDoc2() as ModelDoc2;
                if (doc == null) throw new IOException("Unresolved component during save.");
                docs[doc.GetPathName()] = doc;
            }
            docs[assembly.GetPathName()] = assembly;
            if (numbers != null)
            {
                foreach (var entry in numbers)
                {
                    ModelDoc2 doc;
                    if (!docs.TryGetValue(entry.Key, out doc))
                        throw new IOException("Renamed document not referenced: " + entry.Key);
                    var cpm = doc.Extension.get_CustomPropertyManager(string.Empty);
                    cpm.Add3("PART NUMBER", (int)swCustomInfoType_e.swCustomInfoText, entry.Value,
                        (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd);
                    string stored, resolved;
                    bool wasResolved;
                    cpm.Get5("PART NUMBER", false, out stored, out resolved, out wasResolved);
                    if (!string.Equals(stored, entry.Value, StringComparison.Ordinal) ||
                        !string.Equals(resolved, entry.Value, StringComparison.Ordinal))
                        throw new IOException("PART NUMBER write verification failed: " + entry.Key);
                }
            }
            if (!assembly.ForceRebuild3(false)) throw new IOException("Rebuild failed before save.");
            foreach (var doc in docs.Values.OrderBy(d => string.Equals(d.GetPathName(), top, StringComparison.OrdinalIgnoreCase) ? 2 :
                string.Equals(Path.GetExtension(d.GetPathName()), ".sldasm", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
            {
                if (doc.IsOpenedReadOnly()) throw new IOException("Read-only copied document: " + doc.GetPathName());
                int errors = 0, warnings = 0;
                if (!doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings) || errors != 0)
                    throw new IOException("CAD save failed: " + doc.GetPathName() + " errors=" + errors);
                if (warnings != 0) LoggerService.Warning("SolidWorksGenerationService", "CAD save warnings: " + doc.GetPathName() + " code=" + warnings);
            }
        }

        public void CloseLafWorkingDocuments()
        {
            _swApp.CloseAllDocuments(true);
        }

        // Filter identity is defined by its three physical dimensions, not its filename.
        // GetPartBox is approximate; use only for the explicitly approved filter tolerance.
        // Diagnostic geometry signature only: matching mass properties do not prove
        // identical geometry (for example, relocated symmetric holes).
        public Dictionary<string,string> CaptureLafGeometrySignatures()
        {
            var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in (object[])ActiveAssembly.GetComponents(false))
            {
                var component = (Component2)item;
                if (component.IsSuppressed()) continue;
                var doc = component.GetModelDoc2() as ModelDoc2;
                if (doc == null || !(doc is PartDoc)) continue;
                string path = doc.GetPathName();
                if (result.ContainsKey(path)) continue;
                try
                {
                    var box = ((PartDoc)doc).GetPartBox(true) as double[];
                    if (box == null || box.Length != 6 || box.Any(v => double.IsNaN(v) || double.IsInfinity(v))) continue;
                    result.Add(path, string.Join("|", box.Select(v => Math.Round(v, 7).ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
                }
                catch (Exception ex)
                {
                    LoggerService.Warning("SolidWorksGenerationService", "Geometry measurement unavailable: " + path + ": " + ex.Message);
                }
            }
            return result;
        }

        public double[] ReadLafFilterDimensions(string baseName = "MainFilter")
        {
            foreach (object item in (object[])ActiveAssembly.GetComponents(false))
            {
                var component = (Component2)item;
                if (component.IsSuppressed()) continue;
                var doc = component.GetModelDoc2() as ModelDoc2;
                if (doc == null || !string.Equals(Path.GetFileNameWithoutExtension(doc.GetPathName()), baseName, StringComparison.OrdinalIgnoreCase)) continue;
                var part = doc as PartDoc;
                if (part == null) return null;
                var box = part.GetPartBox(true) as double[];
                if (box == null || box.Length != 6) return null;
                var dimensions = new[] { Math.Abs(box[3]-box[0])*1000, Math.Abs(box[4]-box[1])*1000, Math.Abs(box[5]-box[2])*1000 };
                if (dimensions.Any(d => double.IsNaN(d) || double.IsInfinity(d) || d <= 0)) return null;
                return dimensions;
            }
            return null;
        }

        public Dictionary<string,string> ReadLafManufacturedParts()
        {
            var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in (object[])ActiveAssembly.GetComponents(false))
            {
                var component = (Component2)item;
                string path = component.GetPathName();
                if (!string.Equals(Path.GetExtension(path), ".sldprt", StringComparison.OrdinalIgnoreCase) || !seen.Add(path)) continue;
                var doc = component.GetModelDoc2() as ModelDoc2;
                if (doc == null) throw new IOException("Cannot inspect part number: " + path);
                var cpm = doc.Extension.get_CustomPropertyManager(string.Empty);
                string stored, resolved;
                bool wasResolved;
                cpm.Get5("PART NUMBER", false, out stored, out resolved, out wasResolved);
                string number = (string.IsNullOrWhiteSpace(resolved) ? stored : resolved) ?? "";
                number = number.Trim();
                LoggerService.Log("SolidWorksGenerationService", "PART NUMBER mapping: " + path + " -> " + number);
                if (number.Length == 0)
                    LoggerService.Warning("SolidWorksGenerationService", "Missing PART NUMBER: " + path);
                if (!number.StartsWith("101", StringComparison.Ordinal)) continue;
                int serial;
                if (number.Length != 8 || !int.TryParse(number.Substring(3), out serial))
                    throw new IOException("Malformed manufactured part number: " + number);
                result.Add(path, number);
            }
            if (result.Count == 0) throw new IOException("No manufactured parts identified.");
            return result;
        }

        public void ApplyLafPrimaryEquations(IDictionary<string, double> variables)
        {
            var model = ActiveModel;
            if (model == null || model.IsOpenedReadOnly())
                throw new IOException("Copied assembly is unavailable or read-only.");
            var eq = model.GetEquationMgr();
            if (eq == null || eq.LinkToFile)
                throw new IOException("Assembly equations unavailable or externally linked.");
            var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < eq.GetCount(); i++)
            {
                string name = ExtractQuotedName(eq.get_Equation(i));
                if (name == null || !variables.ContainsKey(name)) continue;
                if (indices.ContainsKey(name)) throw new IOException("Duplicate primary equation: " + name);
                indices.Add(name,i);
            }
            foreach (var item in variables)
            {
                if (!indices.ContainsKey(item.Key)) throw new IOException("Missing primary equation: " + item.Key);
                if (double.IsNaN(item.Value) || double.IsInfinity(item.Value) || item.Value <= 0)
                    throw new IOException("Invalid primary value: " + item.Key);
            }
            foreach (var item in variables)
            {
                int i = indices[item.Key];
                string old = eq.get_Equation(i);
                int comment = old.IndexOf('\'');
                string suffix = comment < 0 ? "" : " " + old.Substring(comment);
                string unit = item.Key.StartsWith("working", StringComparison.OrdinalIgnoreCase) ? "mm" : "";
                string expression = "\"" + item.Key + "\" = " + item.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + unit + suffix;
                eq.set_Equation(i, expression);
                if (!string.Equals(eq.get_Equation(i).Replace(" ", ""), expression.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                    eq.SetEquationAndConfigurationOption(i, expression, (int)swInConfigurationOpts_e.swAllConfiguration, null);
                LoggerService.Log("SolidWorksGenerationService", "Primary equation requested: " + expression);
            }
            eq.EvaluateAll();
            if (!model.ForceRebuild3(false)) throw new IOException("Primary equation rebuild failed.");
            foreach (var item in variables)
            {
                string actual = eq.get_Equation(indices[item.Key]);
                int equals = actual.IndexOf('=');
                if (equals < 0) throw new IOException("Invalid equation after rebuild: " + item.Key);
                string rhs = actual.Substring(equals + 1).Split('\'')[0].Trim();
                if (rhs.EndsWith("mm", StringComparison.OrdinalIgnoreCase)) rhs = rhs.Substring(0,rhs.Length-2).Trim();
                double parsed;
                if (!double.TryParse(rhs,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out parsed) ||
                    double.IsNaN(parsed) || Math.Abs(parsed-item.Value)>0.0001)
                    throw new IOException("Primary equation did not persist in memory: " + actual);
                LoggerService.Log("SolidWorksGenerationService", "Primary equation verified: " + actual);
            }
        }

        public void AuditLafDependencies(string path, string folder)
        {
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var dependencies = _swApp.GetDocumentDependencies2(path, true, true, false) as object[];
            // COM may return a string[] (also covariant with object[]).
            if (dependencies == null || dependencies.Length == 0 || dependencies.Length % 2 != 0)
                throw new IOException("Cannot establish copied CAD dependency graph.");
            for (int i = 1; i < dependencies.Length; i += 2)
            {
                string reference = Convert.ToString(dependencies[i]);
                if (string.IsNullOrWhiteSpace(reference) ||
                    !Path.IsPathRooted(reference) ||
                    !Path.GetFullPath(reference).StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(reference))
                    throw new IOException("Dependency outside copied skeleton or missing: " + reference);
                LoggerService.Log("SolidWorksGenerationService", "Copied dependency: " + reference);
            }
            var models = new List<ModelDoc2> { ActiveModel };
            foreach (object item in (object[])ActiveAssembly.GetComponents(false))
            {
                var component = (Component2)item;
                if (component.IsSuppressed()) continue;
                var model = component.GetModelDoc2() as ModelDoc2;
                if (model == null) throw new IOException("Cannot inspect component equations: " + component.GetPathName());
                models.Add(model);
            }
            foreach (var model in models)
            {
                var equations = model.GetEquationMgr();
                if (equations != null && equations.LinkToFile)
                    throw new IOException("External equation file link requires review: " + model.GetPathName() + " -> " + equations.FilePath);
            }
            LoggerService.Log("SolidWorksGenerationService", "Copied dependency and active equation-file audit passed.");
        }

        public void VerifyAndRebuildLafCopy(string path, string folder)
        {
            if (!OpenAssembly(path)) throw new IOException("Cannot open copied assembly.");
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!string.Equals(Path.GetFullPath(ActiveModel.GetPathName()), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Wrong active assembly.");
            ResolveLightweightComponents();
            var components = ActiveAssembly.GetComponents(false) as object[];
            if (components == null || components.Length == 0) throw new IOException("No copied components resolved.");
            foreach (object item in components)
            {
                var component = (Component2)item;
                string reference = component.GetPathName();
                if (string.IsNullOrWhiteSpace(reference) || !Path.GetFullPath(reference).StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(reference))
                    throw new IOException("Unisolated or missing component: " + reference);
            }
            // Rebuild in memory only. External equation and feature references require
            // separate verification before saving any modified CAD.
            if (!ActiveModel.ForceRebuild3(false))
                throw new IOException("Copied assembly rebuild reported errors.");
        }

        public bool RunPackAndGoKeepNames(
            string sourcePath,
            string targetFolder,
            out string newTopPath,
            out string newDrawingPath, string topNewBaseName = null, IDictionary<string,string> renameByPath = null, string drawingFolder = null)
        {
            newTopPath = null;
            newDrawingPath = null;

            ApplyBatchMode();

            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Pack and Go (keep names): source not found: " + sourcePath);
                return false;
            }

            Directory.CreateDirectory(targetFolder);

            int errors = 0;
            int warnings = 0;

            ModelDoc2 model =
                _swApp.OpenDoc6(
                    sourcePath,
                    DocumentTypeOf(sourcePath),
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent | (topNewBaseName != null ? (int)swOpenDocOptions_e.swOpenDocOptions_ReadOnly : 0),
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (model == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"Pack and Go (keep names): could not open (errors={errors}): {sourcePath}"));
                return false;
            }

            string sourceTitle = model.GetTitle();
            string topBase = Path.GetFileNameWithoutExtension(sourcePath);

            try
            {
                ActivateDocumentByPath(sourcePath);

                ModelDocExtension ext = model.Extension;
                PackAndGo pg = ext.GetPackAndGo();

                pg.IncludeDrawings = true;              // carry each drawing beside its model
                pg.IncludeSimulationResults = false;
                pg.IncludeToolboxComponents = topNewBaseName != null;
                pg.IncludeSuppressed = topNewBaseName != null;
                pg.FlattenToSingleFolder = true;

                string folder = targetFolder.EndsWith("\\") ? targetFolder : targetFolder + "\\";
                pg.SetSaveToName(true, folder);

                object namesObj;
                if (!pg.GetDocumentNames(out namesObj) || !(namesObj is string[]))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Pack and Go (keep names): could not read the document list for " + sourcePath);
                    return false;
                }

                string[] names = (string[])namesObj;

                object saveObj, statusObj;
                pg.GetDocumentSaveToNames(out saveObj, out statusObj);
                string[] saveTo = (saveObj is string[]) ? (string[])saveObj : new string[names.Length];
                if (saveTo.Length != names.Length)
                    saveTo = new string[names.Length];

                // Keep EVERY original file name; only the folder changes.
                for (int i = 0; i < names.Length; i++)
                {
                    string src = names[i];
                    string keepName = Path.GetFileName(src);   // original name + extension, unchanged
                    if (!string.IsNullOrWhiteSpace(topNewBaseName) &&
                        string.Equals(Path.GetFileNameWithoutExtension(src), topBase, StringComparison.OrdinalIgnoreCase))
                        keepName = topNewBaseName + Path.GetExtension(src);
                    if (renameByPath != null)
                    {
                        string mapped;
                        if (renameByPath.TryGetValue(src, out mapped))
                            keepName = mapped + Path.GetExtension(src);
                        else if (string.Equals(Path.GetExtension(src), ".slddrw", StringComparison.OrdinalIgnoreCase) &&
                            renameByPath.TryGetValue(Path.ChangeExtension(src, ".sldprt"), out mapped))
                            keepName = mapped + Path.GetExtension(src);
                    }
                    string dest = Path.Combine(drawingFolder != null && string.Equals(Path.GetExtension(src), ".slddrw", StringComparison.OrdinalIgnoreCase) ? drawingFolder : targetFolder, keepName);
                    if (topNewBaseName != null && (File.Exists(dest) ||
                        saveTo.Take(i).Any(p => string.Equals(p, dest, StringComparison.OrdinalIgnoreCase))))
                        throw new IOException("Pack and Go destination collision: " + dest);
                    saveTo[i] = dest;

                    string extn = (Path.GetExtension(src) ?? string.Empty).ToLowerInvariant();
                    if (string.Equals(Path.GetFileNameWithoutExtension(src), topBase,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        if (extn == ".slddrw")
                            newDrawingPath = dest;
                        else
                            newTopPath = dest;
                    }
                }

                if (!pg.SetDocumentSaveToNames(saveTo))
                {
                    if (topNewBaseName != null) throw new IOException("Pack and Go destination mapping failed.");
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Pack and Go (keep names): SetDocumentSaveToNames returned false for " + sourcePath + ".");
                }

                ext.SavePackAndGo(pg);
                if (topNewBaseName != null && saveTo.Any(p => !File.Exists(p)))
                    throw new IOException("Pack and Go did not produce every requested file.");

                int cleared = 0;
                foreach (string produced in saveTo)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(produced) || !File.Exists(produced))
                            continue;

                        FileAttributes attrs = File.GetAttributes(produced);
                        if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                        {
                            File.SetAttributes(produced, attrs & ~FileAttributes.ReadOnly);
                            cleared++;
                        }
                    }
                    catch (Exception attrEx)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            "Could not clear read-only on " + produced + ": " + attrEx.Message);
                    }
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Pack and Go (keep names) copied {names.Length} document(s) from " +
                    $"'{Path.GetFileName(sourcePath)}' into '{targetFolder}' - ORIGINAL numbers preserved; " +
                    $"read-only cleared on {cleared} file(s).");
            }
            catch (Exception ex)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception("Pack and Go (keep names) failed for " + sourcePath + ": " + ex.Message, ex));
                return false;
            }
            finally
            {
                try { _swApp.CloseDoc(sourceTitle); }
                catch { /* closing is best-effort */ }
            }

            if (string.IsNullOrEmpty(newTopPath) || !File.Exists(newTopPath))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Pack and Go (keep names) did not produce the top document for " + sourcePath + ".");
                return false;
            }

            if (newDrawingPath != null && !File.Exists(newDrawingPath))
                newDrawingPath = null;

            return true;
        }

        /// <summary>
        /// Opens an assembly/part on its own, does a full ForceRebuild3 to settle its
        /// component/in-context references, saves and closes it. Used for the standard
        /// change parts after Pack and Go (which have no variables to set, so they never
        /// get the open/rebuild/save the non-standard flow gets during parameterising) -
        /// without it a fresh copy can carry a stale '(Reference) code=1' into the master.
        /// Best-effort: rebuild issues are logged, never thrown.
        /// </summary>
        /// <summary>
        /// <paramref name="stampProperty"/> / <paramref name="generatedFolder"/>: when given, the
        /// generated files under that folder are stamped with their own number in that custom
        /// property while the document is open - see
        /// <see cref="StampNumberPropertyOnGeneratedFiles"/> - so no second open/close is needed.
        /// </summary>
        public bool RebuildAndSaveAssembly(string path, string stampProperty = null, string generatedFolder = null)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "RebuildAndSaveAssembly: file not found: " + path);
                return false;
            }

            try
            {
                return RebuildAndSaveOnce(path, stampProperty, generatedFolder);
            }
            catch (Exception ex)
            {
                // A COM fault here is one of two kinds:
                //  - a SERVER fault (RPC_E_SERVERFAULT 0x80010105, RPC_E_DISCONNECTED, RPC
                //    unavailable ...): the SLDWORKS.exe PROCESS itself is degraded (usually an
                //    over-full session after a heavy change-part phase). Clearing documents in
                //    that same process does NOT help - the retry faults again - so RESTART the
                //    whole process and retry the rebuild in a fresh one.
                //  - anything else (a transient hiccup): the lighter clear-documents retry is
                //    enough, and a full restart would waste ~20 s.
                bool serverFault = IsSolidWorksServerFault(ex);

                LoggerService.Warning("SolidWorksGenerationService",
                    $"RebuildAndSaveAssembly faulted for {Path.GetFileName(path)} ({ex.Message}); " +
                    (serverFault
                        ? "SOLIDWORKS server fault - RESTARTING SolidWorks and retrying once."
                        : "clearing the session and retrying once."));

                if (serverFault)
                {
                    // The process is bad - a fresh one, or bail out to the on-disk copy.
                    if (!RestartSolidWorksSession($"server fault rebuilding {Path.GetFileName(path)}"))
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            $"RebuildAndSaveAssembly: could not restart SolidWorks for {path}. The " +
                            "Pack-and-Go copy is on disk and will be mounted as-is (it may carry a stale " +
                            "reference flag).");
                        return false;
                    }
                }
                else
                {
                    CloseAllOpenDocuments();
                }

                try
                {
                    return RebuildAndSaveOnce(path, stampProperty, generatedFolder);
                }
                catch (Exception ex2)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"RebuildAndSaveAssembly retry also failed for {path}: {ex2.Message}. The " +
                        "Pack-and-Go copy is on disk and will be mounted as-is (it may carry a stale " +
                        "reference flag).");
                    return false;
                }
            }
        }

        /// <summary>
        /// COM HRESULTs that mean the SOLIDWORKS COM SERVER (the SLDWORKS.exe process) is
        /// degraded or gone - as opposed to a normal API-level error. On these, clearing
        /// documents and retrying in the SAME process is futile; only a fresh process recovers.
        /// </summary>
        private static readonly int[] _swServerFaultHResults =
        {
            unchecked((int)0x80010105), // RPC_E_SERVERFAULT      - the server threw an exception
            unchecked((int)0x80010108), // RPC_E_DISCONNECTED     - object invoked has disconnected
            unchecked((int)0x8001010A), // RPC_E_SERVERCALL_RETRYLATER
            unchecked((int)0x80010001), // RPC_E_CALL_REJECTED
            unchecked((int)0x800706BE), // RPC_S_CALL_FAILED      - the remote procedure call failed
            unchecked((int)0x800706BA), // RPC_S_SERVER_UNAVAILABLE
        };

        /// <summary>True when <paramref name="ex"/> (or its inner exception) is a server-level
        /// SOLIDWORKS COM fault that only a process restart can recover from.</summary>
        private static bool IsSolidWorksServerFault(Exception ex)
        {
            if (ex == null)
                return false;
            if (Array.IndexOf(_swServerFaultHResults, ex.HResult) >= 0)
                return true;
            return ex.InnerException != null &&
                   Array.IndexOf(_swServerFaultHResults, ex.InnerException.HResult) >= 0;
        }

        /// <summary>
        /// Tears down the current (degraded) SOLIDWORKS process and starts a fresh one, so a
        /// faulted operation can be retried cleanly. Returns false if a fresh process could not
        /// be started (the caller then falls back to the on-disk copy). Reuses the same
        /// Close/Start path as the between-phase restart, so <c>_swApp</c>/<c>_ourSwPid</c> are
        /// left pointing at the new process for everything that follows.
        /// </summary>
        private bool RestartSolidWorksSession(string why)
        {
            LoggerService.Warning("SolidWorksGenerationService", $"Restarting SolidWorks: {why}.");

            try { CloseSolidWorks(); }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Restart: closing the faulted SolidWorks threw (continuing to relaunch): " + ex.Message);
            }

            bool ok = StartSolidWorks();
            if (ok)
                LoggerService.Success("SolidWorksGenerationService",
                    "SolidWorks restarted in a fresh process; retrying the faulted operation.");
            else
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception("SolidWorks restart failed to start a fresh process."));
            return ok;
        }

        /// <summary>
        /// One open -> ForceRebuild3 -> Save3 -> close attempt. Lets a COM fault PROPAGATE
        /// (the finally still closes the doc) so <see cref="RebuildAndSaveAssembly"/> can
        /// decide whether to retry. Benign "rebuild reported errors" / "save failed" are
        /// logged and returned as a bool, not thrown.
        /// </summary>
        private bool RebuildAndSaveOnce(string path, string stampProperty = null, string generatedFolder = null)
        {
            int errors = 0;
            int warnings = 0;

            ApplyBatchMode();

            ModelDoc2 model =
                _swApp.OpenDoc6(
                    path,
                    DocumentTypeOf(path),
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings);

            if (model == null)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"RebuildAndSaveAssembly: could not open (errors={errors}): {path}"));
                return false;
            }

            try
            {
                ActivateDocumentByPath(path);

                if (!model.ForceRebuild3(false))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "RebuildAndSaveAssembly: rebuild reported errors on " + Path.GetFileName(path));
                    LogRebuildErrors(model);
                }

                LogMissingComponentFiles(Path.GetFileNameWithoutExtension(path));

                if (!string.IsNullOrWhiteSpace(stampProperty))
                    StampNumberPropertyOnGeneratedFiles(stampProperty, generatedFolder);

                bool saved =
                    model.Save3(
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        ref errors,
                        ref warnings);

                if (!saved)
                {
                    LoggerService.Error("SolidWorksGenerationService",
                        new Exception($"RebuildAndSaveAssembly: save failed (errors={errors}): {path}"));
                    return false;
                }

                LoggerService.Log("SolidWorksGenerationService",
                    "Rebuilt and saved the packed change part: " + Path.GetFileName(path));
                return true;
            }
            finally
            {
                try { _swApp.CloseDoc(Path.GetFileName(path)); }
                catch { /* closing is best-effort */ }
            }
        }

        /// <summary>
        /// Force-rebuilds specific components of the most-recent Pack and Go, addressed by
        /// their ORIGINAL skeleton names (e.g. "IF SW", "OW SW"). Each renumbered part file
        /// is opened on its own, ForceRebuild3'd, saved and closed via
        /// <see cref="RebuildAndSaveAssembly"/>. Purpose: after the copy is renumbered, settle
        /// these parts so a later dimension change on them rebuilds and is reflected, and no
        /// stale '(Reference) code=1' is carried into the assembly. Best-effort: a missing name
        /// or a rebuild issue is logged, never thrown, and never aborts the change part.
        /// </summary>
        public void ForceRebuildPackedComponents(params string[] originalBaseNames)
        {
            if (originalBaseNames == null) return;

            foreach (string name in originalBaseNames)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;

                string path;
                if (!LastPackAndGoNewPathByOldBase.TryGetValue(name.Trim(), out path) ||
                    string.IsNullOrEmpty(path))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Force-rebuild: component '{name}' was not found in the last Pack and Go " +
                        "(skipping it; check the skeleton still contains that part).");
                    continue;
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Force-rebuilding renumbered component '{name}' -> '{Path.GetFileName(path)}'.");
                RebuildAndSaveAssembly(path);
            }
        }

        /// <summary>
        /// Replicates the manual fix the user found for the groove count: open the change-part
        /// assembly, open each named starwheel PART in that context, and do a Force Rebuild ALL
        /// CONFIGURATIONS (Ctrl+Shift+Q = <c>ModelDocExtension.ForceRebuildAll()</c>) on it, then
        /// save. The groove pattern's instance count is driven by a REFERENCE dimension
        /// (RD#@Annotations): the count VALUE updates, but a normal / active-configuration force
        /// rebuild does NOT regenerate the pattern geometry - only an ALL-configurations force
        /// rebuild does. The assembly must be open so the part's in-context references resolve to
        /// the current vial. Best-effort: a missing component is logged and skipped, never thrown.
        /// </summary>
        public void ForceRebuildComponentsAllConfigs(string assemblyPath, string[] originalBaseNames)
        {
            if (originalBaseNames == null)
                return;

            // Resolve the components' NEW paths from the last Pack and Go.
            var targetPaths = new System.Collections.Generic.List<string>();
            foreach (string name in originalBaseNames)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                string p;
                if (LastPackAndGoNewPathByOldBase.TryGetValue(name.Trim(), out p) &&
                    !string.IsNullOrEmpty(p))
                    targetPaths.Add(p);
                else
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Force-rebuild-all-configs: component '{name}' not found in the last Pack and Go; skipping.");
            }
            if (targetPaths.Count == 0)
                return;

            // Open the change-part ASSEMBLY first, purely to provide in-context references for
            // the parts (same as the user opening the assembly before opening the part). Keep its
            // title so we can close it at the end.
            int aerr = 0, awarn = 0;
            ModelDoc2 asmDoc =
                _swApp.OpenDoc6(assemblyPath, (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent, string.Empty, ref aerr, ref awarn);
            if (asmDoc == null)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Force-rebuild-all-configs: could not open the assembly for context: " + assemblyPath);
                return;
            }
            string asmTitle = asmDoc.GetTitle();

            try
            {
                foreach (string path in targetPaths)
                {
                    if (!File.Exists(path))
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            $"Force-rebuild-all-configs: part not on disk: {path}; skipping.");
                        continue;
                    }

                    // Replicate the manual fix EXACTLY: OPEN the part as its own top-level document
                    // (not just the component-loaded copy), make it the ACTIVE window, then
                    // ForceRebuildAll = Ctrl+Shift+Q. A component-loaded doc reports ok but does not
                    // regenerate the reference-dim-driven groove pattern; an opened+activated part does.
                    int e = 0, w = 0;
                    ModelDoc2 partDoc =
                        _swApp.OpenDoc6(path, (int)swDocumentTypes_e.swDocPART,
                            (int)swOpenDocOptions_e.swOpenDocOptions_Silent, string.Empty, ref e, ref w);
                    if (partDoc == null)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            $"Force-rebuild-all-configs: could not open part {Path.GetFileName(path)} " +
                            $"(errors={e}); skipping.");
                        continue;
                    }

                    string partTitle = partDoc.GetTitle();
                    try
                    {
                        _swApp.ActivateDoc3(partTitle, true,
                            (int)swRebuildOnActivation_e.swUserDecision, ref e);

                        bool ok = partDoc.Extension.ForceRebuildAll();   // Ctrl+Shift+Q on the part

                        partDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);

                        LoggerService.Log("SolidWorksGenerationService",
                            $"Force-rebuilt ALL configurations (Ctrl+Shift+Q, part opened top-level) of " +
                            $"'{Path.GetFileName(path)}' and saved (ok={ok}) - groove pattern regenerated.");
                    }
                    finally
                    {
                        try { _swApp.CloseDoc(partTitle); } catch { /* best-effort */ }
                    }
                }

                // IF SW's groove is cut by an ASSEMBLY-LEVEL feature ('IF SW GROOVE' - its
                // equation 'Groovecount@IF SW GROOVE' has NO @..Part qualifier, so it lives at
                // the top of the change-part assembly, not inside the IF SW part). Rebuilding the
                // parts (above) fixes OF SW, whose groove is a PART feature, but NOT IF SW. So
                // Ctrl+Shift+Q the ASSEMBLY itself to regenerate that assembly-level pattern.
                // (Part names carry the config suffix, e.g. IF SW-LR-TT / OF SW-RL-CON; the
                //  assembly-level 'IF SW GROOVE' feature is matched by name and needs no suffix.)
                try
                {
                    int ae = 0, aw = 0;
                    _swApp.ActivateDoc3(asmTitle, true,
                        (int)swRebuildOnActivation_e.swUserDecision, ref ae);

                    bool asmOk = asmDoc.Extension.ForceRebuildAll();   // Ctrl+Shift+Q on the assembly

                    asmDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref ae, ref aw);

                    LoggerService.Log("SolidWorksGenerationService",
                        $"Force-rebuilt ALL configurations (Ctrl+Shift+Q) of the change-part ASSEMBLY " +
                        $"'{Path.GetFileName(assemblyPath)}' and saved (ok={asmOk}) - regenerates " +
                        "assembly-level groove features (e.g. IF SW).");
                }
                catch (Exception asmEx)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Force-rebuild-all-configs: assembly-level rebuild failed: " + asmEx.Message);
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "ForceRebuildComponentsAllConfigs failed for " + assemblyPath + ": " + ex.Message);
            }
            finally
            {
                try { _swApp.CloseDoc(asmTitle); } catch { /* best-effort */ }
            }
        }

        /// <summary>
        /// DYNAMIC geometry-settle pass for the components driven by assembly-level "@..Part"
        /// equations (e.g. D1@Boss-Extrude1@DBGPART..021.Part = ifwth). Those equations push
        /// the correct VALUE into each component, but the component's FEATURE GEOMETRY can lag
        /// behind - the dimension reads the new value while the extrude keeps its old size
        /// (same class as the groove). Rather than hardcode which components/dimensions those
        /// are, this reads the change-part assembly's EQUATION LIST at run time, collects
        /// every component named on the LEFT of a "@..Part" equation, force-rebuilds each of
        /// those component PARTS (Ctrl+Shift+Q, opened top-level) so the geometry catches up to
        /// the driven value, then rebuilds + saves the assembly. Best-effort throughout - a
        /// failure is logged and never fatal.
        /// </summary>
        public void ForceRebuildDrivenComponents(string assemblyPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
                return;

            int aerr = 0, awarn = 0;
            ModelDoc2 asmDoc =
                _swApp.OpenDoc6(assemblyPath, (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent, string.Empty, ref aerr, ref awarn);
            if (asmDoc == null)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Force-rebuild-driven-components: could not open the assembly: " + assemblyPath);
                return;
            }
            string asmTitle = asmDoc.GetTitle();

            try
            {
                // 1) DYNAMICALLY collect the component base names on the LEFT of a "@..Part"
                //    equation - the components whose geometry is driven from the assembly and
                //    can lag behind the value. No hardcoded names: whatever the sheet/skeleton
                //    put in the equation list is what gets settled.
                var wantedBases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Per component: (dimension name -> target value from the assembly equation),
                // e.g. "D1@Boss-Extrude1" -> 55. We BAKE these directly into the part below.
                // The assembly "@..Part" equation shows the value but cannot write it into the
                // (read-only-in-context) component, so the part keeps its OLD solid - confirmed
                // by opening the part standalone. Setting the dimension in the part itself fixes it.
                var dimsByBase = new Dictionary<string, List<KeyValuePair<string, double>>>(StringComparer.OrdinalIgnoreCase);
                EquationMgr eq = asmDoc.GetEquationMgr();
                if (eq != null)
                {
                    int n = eq.GetCount();
                    for (int i = 0; i < n; i++)
                    {
                        string lhs = ExtractQuotedName(eq.get_Equation(i));
                        string baseName = ExtractComponentBaseFromEquationName(lhs);
                        if (string.IsNullOrEmpty(baseName))
                            continue;

                        // Never open + re-save a bought-out / rename-skip part: it lives in the
                        // library (not copied to the output), so modifying it would edit the
                        // shared library file.
                        if (ShouldSkipRename(baseName))
                            continue;

                        wantedBases.Add(baseName);

                        // The dimension part of the name, without the "@<component>.Part" tail -
                        // i.e. the parameter name INSIDE the part ("D1@Boss-Extrude1").
                        int at = lhs.LastIndexOf('@');
                        string dimShort = at > 0 ? lhs.Substring(0, at) : lhs;
                        double val; try { val = eq.get_Value(i); } catch { val = double.NaN; }
                        if (double.IsNaN(val) || string.IsNullOrEmpty(dimShort))
                            continue;

                        List<KeyValuePair<string, double>> list;
                        if (!dimsByBase.TryGetValue(baseName, out list))
                            dimsByBase[baseName] = list = new List<KeyValuePair<string, double>>();
                        list.Add(new KeyValuePair<string, double>(dimShort, val));
                    }
                }

                // Reverse the last Pack-and-Go map (old skeleton base -> new path) so a
                // renamed "DBGPART..018" can be reported with its ORIGINAL skeleton name.
                var origByNewBase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in LastPackAndGoNewPathByOldBase)
                {
                    if (string.IsNullOrEmpty(kv.Value)) continue;
                    string nb = Path.GetFileNameWithoutExtension(kv.Value);
                    if (!origByNewBase.ContainsKey(nb)) origByNewBase[nb] = kv.Key;
                }

                if (wantedBases.Count == 0)
                {
                    LoggerService.Log("SolidWorksGenerationService",
                        "Force-rebuild-driven-components: no '@..Part' component equations in " +
                        Path.GetFileName(assemblyPath) + "; nothing to settle.");
                    return;
                }

                // 2) Map each wanted base name to a real file path via the assembly's own
                //    components (their GetPathName gives the file, whose name is the base).
                var pathByBase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                object[] comps = (object[])((AssemblyDoc)asmDoc).GetComponents(false);
                if (comps != null)
                {
                    foreach (object o in comps)
                    {
                        var c = o as Component2;
                        string p = c?.GetPathName();
                        if (string.IsNullOrEmpty(p)) continue;
                        string b = Path.GetFileNameWithoutExtension(p);
                        if (wantedBases.Contains(b) && !pathByBase.ContainsKey(b))
                            pathByBase[b] = p;
                    }
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"Force-rebuild-driven-components: {pathByBase.Count} driven component part(s) resolved " +
                    $"from {wantedBases.Count} equation reference(s): {string.Join(", ", pathByBase.Keys)}.");

                // 3) Open each driven PART top-level and Ctrl+Shift+Q it so the geometry catches
                //    up to the value the assembly equation already wrote. Opening it top-level
                //    (not the component-loaded copy) is what makes the regenerate actually take.
                foreach (var kv in pathByBase)
                {
                    string path = kv.Value;
                    if (!File.Exists(path))
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            $"Force-rebuild-driven-components: part not on disk: {path}; skipping.");
                        continue;
                    }

                    int e = 0, w = 0;
                    ModelDoc2 partDoc =
                        _swApp.OpenDoc6(path, (int)swDocumentTypes_e.swDocPART,
                            (int)swOpenDocOptions_e.swOpenDocOptions_Silent, string.Empty, ref e, ref w);
                    if (partDoc == null)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            $"Force-rebuild-driven-components: could not open {Path.GetFileName(path)} " +
                            $"(errors={e}); skipping.");
                        continue;
                    }

                    string on;
                    string origName = origByNewBase.TryGetValue(kv.Key, out on) ? on : "unknown original";
                    List<KeyValuePair<string, double>> dims;
                    dimsByBase.TryGetValue(kv.Key, out dims);

                    string partTitle = partDoc.GetTitle();
                    try
                    {
                        _swApp.ActivateDoc3(partTitle, true,
                            (int)swRebuildOnActivation_e.swUserDecision, ref e);

                        // BAKE the assembly-equation value(s) straight into the part's dimension.
                        // Opened standalone the dimension is EDITABLE (the assembly "@..Part"
                        // equation that makes it read-only in-context is not loaded here), so
                        // SetSystemValue3 takes and the solid regenerates to the right size.
                        // Unit-safe: derive the document->metre factor from the dimension itself
                        // (SystemValue is metres, Value is document units), so it is correct
                        // whatever the part's length unit is.
                        int applied = 0;
                        string log = string.Empty;
                        if (dims != null)
                        {
                            foreach (KeyValuePair<string, double> d in dims)
                            {
                                log += (log.Length > 0 ? ", " : string.Empty) + d.Key + "=" + d.Value;
                                try
                                {
                                    Dimension dim = partDoc.Parameter(d.Key) as Dimension;
                                    if (dim == null)
                                    {
                                        LoggerService.Warning("SolidWorksGenerationService",
                                            $"Force-rebuild-driven-components: dimension '{d.Key}' not found in " +
                                            $"'{Path.GetFileName(path)}' (was '{origName}'); cannot bake it.");
                                        continue;
                                    }

                                    double dimVal = dim.Value;         // current, document units
                                    double dimSys = dim.SystemValue;   // current, metres
                                    double factor = (Math.Abs(dimVal) > 1e-9) ? dimSys / dimVal : 0.001;

                                    dim.SetSystemValue3(d.Value * factor,
                                        (int)swSetValueInConfiguration_e.swSetValue_InAllConfigurations, null);
                                    applied++;
                                }
                                catch (Exception dimEx)
                                {
                                    LoggerService.Warning("SolidWorksGenerationService",
                                        $"Force-rebuild-driven-components: could not set '{d.Key}' in " +
                                        $"'{Path.GetFileName(path)}': {dimEx.Message}");
                                }
                            }
                        }

                        bool ok = partDoc.Extension.ForceRebuildAll();   // regenerate at the baked value(s)

                        partDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);

                        LoggerService.Log("SolidWorksGenerationService",
                            $"Force-rebuild-driven-components: baked {applied} dim(s) + rebuilt '{Path.GetFileName(path)}' " +
                            $"(was '{origName}') ok={ok} [{(log.Length > 0 ? log : "no dims")}].");

                        if (!ok)
                            LogRebuildErrors(partDoc);
                    }
                    finally
                    {
                        try { _swApp.CloseDoc(partTitle); } catch { /* best-effort */ }
                    }
                }

                // 4) Rebuild + save the assembly so it reflects the settled component geometry.
                try
                {
                    int ae = 0, aw = 0;
                    _swApp.ActivateDoc3(asmTitle, true,
                        (int)swRebuildOnActivation_e.swUserDecision, ref ae);
                    asmDoc.Extension.ForceRebuildAll();
                    asmDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref ae, ref aw);
                }
                catch (Exception asmEx)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Force-rebuild-driven-components: assembly rebuild/save failed: " + asmEx.Message);
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "ForceRebuildDrivenComponents failed for " + assemblyPath + ": " + ex.Message);
            }
            finally
            {
                try { _swApp.CloseDoc(asmTitle); } catch { /* best-effort */ }
            }
        }

        public bool SetPartGlobalVariable(Component2 comp, string variableName, double value)
        {
            if (comp == null)
                throw new Exception("Component is null for variable set.");

            if (string.IsNullOrWhiteSpace(variableName))
                throw new Exception("Variable name is empty.");

            ModelDoc2 partModel = ResolveComponentModel(comp);
            if (partModel == null)
                throw new Exception(
                    "Could not get the part model (component still lightweight/suppressed after resolve) for variable set.");

            return SetGlobalVariableOnModel(partModel, variableName, value);
        }

        /// <summary>
        /// Sets a global variable on an open part document, rebuilds, and VERIFIES
        /// that the new value actually persisted. Shared by the standalone path and
        /// the component path.
        /// </summary>
        private bool SetGlobalVariableOnModel(ModelDoc2 partModel, string variableName, double value, bool verbose = true)
        {
            bool found;
            return SetGlobalVariableOnModel(partModel, variableName, value, out found, verbose);
        }

        /// <summary>
        /// As <see cref="SetGlobalVariableOnModel(ModelDoc2,string,double,bool)"/>, but also
        /// reports whether the global variable EXISTS in the part via <paramref name="found"/>.
        /// A skeleton legitimately may not define every variable a changeparts sheet lists (the
        /// turntable and conveyor skeletons differ), so the batch caller can tell "this skeleton
        /// has no such global" (found=false -> skip it) apart from "the global exists but its
        /// value would not persist" (returns false with found=true -> a real failure worth
        /// abandoning the part for).
        /// </summary>
        private bool SetGlobalVariableOnModel(ModelDoc2 partModel, string variableName, double value, out bool found, bool verbose = true, bool rebuildAndVerify = true)
        {
            found = false;

            if (partModel == null)
                throw new Exception("Part model is null for variable set.");

            if (string.IsNullOrWhiteSpace(variableName))
                throw new Exception("Variable name is empty.");

            // A read-only document accepts equation edits silently and discards
            // them - the classic "set succeeded, value unchanged". Library files
            // copied out of a PDM vault view carry the read-only attribute, so
            // check the document state and the file attribute before editing.
            string partPath = partModel.GetPathName();

            bool docReadOnly = false;
            try { docReadOnly = partModel.IsOpenedReadOnly(); }
            catch { /* older API surface - fall back to the file attribute */ }

            bool fileReadOnly = false;
            try
            {
                if (!string.IsNullOrEmpty(partPath) && File.Exists(partPath))
                    fileReadOnly = (File.GetAttributes(partPath) & FileAttributes.ReadOnly) == FileAttributes.ReadOnly;
            }
            catch (Exception attrEx)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not read file attributes for " + partPath + ": " + attrEx.Message);
            }

            if (verbose)
                LoggerService.Debug("SolidWorksGenerationService",
                    $"Variable target: '{partPath}' DocOpenedReadOnly={docReadOnly} FileReadOnlyAttribute={fileReadOnly}");

            // Clear the read-only attribute so the part can be saved. This alone
            // does NOT fix an already-open read-only document (SOLIDWORKS decided
            // that at open time) - it makes the NEXT run work.
            if (fileReadOnly)
            {
                try
                {
                    File.SetAttributes(partPath, File.GetAttributes(partPath) & ~FileAttributes.ReadOnly);
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Cleared the READ-ONLY attribute on " + partPath +
                        " (it was blocking the equation edit).");
                }
                catch (Exception clearEx)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Could not clear the read-only attribute on " + partPath + ": " + clearEx.Message);
                }
            }

            if (docReadOnly)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception(
                        $"Part '{partPath}' is OPEN READ-ONLY in SOLIDWORKS, so equation edits cannot " +
                        "persist. The file's read-only attribute must be cleared BEFORE the assembly is " +
                        "opened (SOLIDWORKS fixes the read-only state at open time). Clear read-only on " +
                        "the standard-parts library tree, or check the file out of PDM, then re-run."));
                return false;
            }

            // SOLIDWORKS ignores many API edits to a component's part model while
            // the ASSEMBLY is the active document - the setter reports success and
            // the value never changes. Activate the part document, edit it there,
            // then restore the assembly as the active document.
            string assemblyTitle = null;
            try { assemblyTitle = _swApp.IActiveDoc2?.GetTitle(); }
            catch { /* no active doc - nothing to restore */ }

            try
            {
                int actErrors = 0;

                // Option 0 = let the user preference decide about rebuild on activation.
                ModelDoc2 activated =
                    _swApp.ActivateDoc3(Path.GetFileName(partPath), false, 0, ref actErrors);

                if (activated != null)
                {
                    partModel = activated;
                    if (verbose)
                        LoggerService.Debug("SolidWorksGenerationService",
                            $"Activated part document for editing: {Path.GetFileName(partPath)}");
                }
                else
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Could not activate part document '{Path.GetFileName(partPath)}' (errors={actErrors}); " +
                        "editing it while the assembly is active may not persist.");
                }
            }
            catch (Exception actEx)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Activating the part document failed: " + actEx.Message);
            }

            EquationMgr eqMgr = partModel.GetEquationMgr();
            if (eqMgr == null)
                throw new Exception("Part has no equation manager.");

            // Equations linked to an external .txt file silently revert API
            // edits when the list reloads from that file - the set "succeeds"
            // but the old value comes back (chr stayed 5500 in the field).
            // Break the link first so the edit persists in the part.
            try
            {
                if (eqMgr.LinkToFile)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Equations are LINKED to external file '{eqMgr.FilePath}'; " +
                        "unlinking so the API edit sticks (the file itself is not modified).");
                    eqMgr.LinkToFile = false;
                }
            }
            catch (Exception linkEx)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not inspect/unlink the equation file link: " + linkEx.Message);
            }

            int count = eqMgr.GetCount();
            found = false;
            int equationIndex = -1;

            for (int i = 0; i < count; i++)
            {
                string equation = eqMgr.get_Equation(i);   // e.g.  "chr"= 100
                if (string.IsNullOrEmpty(equation))
                    continue;

                string name = ExtractQuotedName(equation);
                if (!string.Equals(name, variableName, StringComparison.OrdinalIgnoreCase))
                    continue;

                string newEquation =
                    "\"" + variableName + "\" = " +
                    value.ToString(System.Globalization.CultureInfo.InvariantCulture);

                eqMgr.set_Equation(i, newEquation);
                found = true;
                equationIndex = i;

                LoggerService.Debug("SolidWorksGenerationService",
                    $"Set global variable [{i}] -> {newEquation}  (part: {partModel.GetPathName()})");

                // The legacy indexed setter (EquationMgr.Equation put) is DEPRECATED and
                // is a silent no-op in current SOLIDWORKS - the text does not even change.
                // The supported call is SetEquationAndConfigurationOption. It is a normal
                // member of the referenced interop, so call it DIRECTLY on the typed
                // interface: the previous reflection lookup ran against the COM RCW
                // (System.__ComObject), where GetMethod always returns null - which is why
                // the log said "not available in this interop version" on every run.
                if (!EquationTextMatches(eqMgr, i, value))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Indexed equation setter did not take (deprecated EquationMgr.Equation " +
                        "is a no-op here); retrying with SetEquationAndConfigurationOption (all configurations).");

                    try
                    {
                        // swAllConfiguration = 2; null config-names is valid for the all/this options.
                        eqMgr.SetEquationAndConfigurationOption(
                            i, newEquation,
                            (int)swInConfigurationOpts_e.swAllConfiguration,
                            null);

                        if (EquationTextMatches(eqMgr, i, value))
                        {
                            LoggerService.Log("SolidWorksGenerationService",
                                "SetEquationAndConfigurationOption applied for all configurations.");
                        }
                        else
                        {
                            LoggerService.Warning("SolidWorksGenerationService",
                                "SetEquationAndConfigurationOption did not change the equation text either - " +
                                $"'{variableName}' is almost certainly driven by a DESIGN TABLE or is " +
                                "configuration-specific. Open the part, check Equations and any design table.");
                        }
                    }
                    catch (Exception cfgEx)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            "SetEquationAndConfigurationOption failed: " +
                            (cfgEx.InnerException?.Message ?? cfgEx.Message));
                    }
                }

                break;
            }

            if (!found)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Global variable '{variableName}' not found in part '{partModel.GetPathName()}'.");
                RestoreActiveDocument(assemblyTitle);
                return false;
            }

            // Force the dependent equations to re-evaluate (e.g. chr -> diff -> plr -> the
            // driving dimension), then rebuild. If the new value drives a dimension out of
            // range (e.g. a negative pipe length), the rebuild fails and the geometry does
            // NOT change - surface that instead of saving a silently-unchanged part.
            try { eqMgr.EvaluateAll(); }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "EquationMgr.EvaluateAll failed: " + ex.Message);
            }

            // The per-variable ForceRebuild3 is the dominant per-vial cost (~5 s x 30 vars ~= 2.5 min).
            // In batch mode the caller sets ALL variables then rebuilds ONCE and verifies all, so skip
            // the per-variable rebuild+verify here.
            if (rebuildAndVerify)
            {
                bool rebuilt = partModel.ForceRebuild3(false);
                if (!rebuilt && verbose)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Part rebuild FAILED after setting {variableName}={value} on '{partModel.GetPathName()}'. " +
                        "The value likely drives a dimension out of range (e.g. a negative length), " +
                        "so the geometry did NOT change.");
                    LogRebuildErrors(partModel);
                }
            }

            // Dump every equation with its evaluated value so we can SEE the cascade
            // (e.g. chr -> diff -> plr -> the driving dimension) and confirm the geometry
            // actually changed / spot an out-of-range (negative) driven value. Skipped in
            // quiet (batch) mode - setting many variables would repeat the whole dump each
            // time; the caller dumps the final state once instead.
            if (verbose)
            {
                DumpEquationValues(eqMgr);
                WarnOnOutOfRangeEquations(eqMgr, variableName, value);
            }

            // VERIFY the edit persisted. set_Equation can "succeed" and yet the
            // old value comes back (linked equation file, read-only document).
            // Trusting the setter is how a 5500 part ships labelled as 4100.
            // Skipped in batch mode (rebuildAndVerify=false): the value is not reliably
            // readable until the ONE final rebuild, so the batch caller verifies all values
            // itself after that single rebuild (VerifyGlobalVariables).
            if (rebuildAndVerify)
            {
                try
                {
                    for (int i = 0; i < eqMgr.GetCount(); i++)
                    {
                        string eq = eqMgr.get_Equation(i);
                        if (string.IsNullOrEmpty(eq))
                            continue;

                        if (!string.Equals(ExtractQuotedName(eq), variableName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        double actual;
                        try { actual = eqMgr.get_Value(i); } catch { actual = double.NaN; }

                        if (double.IsNaN(actual) || Math.Abs(actual - value) > 0.0001)
                        {
                            LoggerService.Error("SolidWorksGenerationService",
                                new Exception(
                                    $"Global variable edit did NOT persist: '{variableName}' should be {value} " +
                                    $"but evaluates to {actual} in '{partModel.GetPathName()}'. Equation text: {eq}. " +
                                    "Ruled out so far: read-only document/file and linked equation file (see the " +
                                    "diagnostics above). Check whether the equation is driven by a design table " +
                                    "or is configuration-specific - open the part and inspect Equations."));
                            RestoreActiveDocument(assemblyTitle);
                            return false;
                        }

                        // Per-variable success is bulk noise (25 per change part); the "Part saved
                        // with N variable(s) applied (...)" line + CHANGE PART verdict confirm the
                        // result. Keep this at Debug; only a FAILURE (above) is logged loudly.
                        LoggerService.Debug("SolidWorksGenerationService",
                            $">>> PERSISTED OK: '{variableName}' = {actual} in " +
                            $"'{Path.GetFileName(partModel.GetPathName())}'.");
                        break;
                    }
                }
                catch (Exception verifyEx)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Could not verify the variable edit: " + verifyEx.Message);
                }
            }

            RestoreActiveDocument(assemblyTitle);

            return true;
        }

        /// <summary>
        /// Verifies a whole set of global variables in one pass, AFTER a single rebuild - the batch
        /// counterpart to the per-variable verify skipped when rebuildAndVerify=false. Reads each
        /// intended variable's evaluated value and returns the FIRST that did not persist (or null if
        /// all are OK). Only variables the part actually defines are checked (missing globals were
        /// already handled by the caller).
        /// </summary>
        private string VerifyGlobalVariables(ModelDoc2 partModel, IDictionary<string, double> variables)
        {
            EquationMgr eqMgr = partModel?.GetEquationMgr();
            if (eqMgr == null || variables == null)
                return null;

            foreach (KeyValuePair<string, double> want in variables)
            {
                try
                {
                    for (int i = 0; i < eqMgr.GetCount(); i++)
                    {
                        string eq = eqMgr.get_Equation(i);
                        if (string.IsNullOrEmpty(eq) ||
                            !string.Equals(ExtractQuotedName(eq), want.Key, StringComparison.OrdinalIgnoreCase))
                            continue;

                        double actual;
                        try { actual = eqMgr.get_Value(i); } catch { actual = double.NaN; }

                        if (double.IsNaN(actual) || Math.Abs(actual - want.Value) > 0.0001)
                            return $"'{want.Key}' should be {want.Value} but evaluates to {actual}";
                        break;
                    }
                }
                catch { /* a variable that cannot be read is not treated as a hard failure here */ }
            }

            return null;
        }

        /// <summary>
        /// Makes <paramref name="title"/> the active document again after a part
        /// document was activated for editing. Guarded - failing to restore must
        /// not fail the variable edit itself.
        /// </summary>
        private void RestoreActiveDocument(string title)
        {
            if (string.IsNullOrEmpty(title))
                return;

            try
            {
                int errors = 0;
                _swApp.ActivateDoc3(title, false, 0, ref errors);
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Could not reactivate '{title}': " + ex.Message);
            }
        }

        /// <summary>
        /// True when the equation text at <paramref name="index"/> now carries the
        /// requested value - i.e. the setter actually took. Used to decide whether
        /// a fallback setter is needed before spending a rebuild on it.
        /// </summary>
        private static bool EquationTextMatches(EquationMgr eqMgr, int index, double value)
        {
            try
            {
                string eq = eqMgr.get_Equation(index);
                if (string.IsNullOrEmpty(eq))
                    return false;

                // Compare the numeric right-hand side, ignoring any trailing
                // 'comment and whitespace differences.
                int eqPos = eq.IndexOf('=');
                if (eqPos < 0)
                    return false;

                string rhs = eq.Substring(eqPos + 1);

                int commentPos = rhs.IndexOf('\'');
                if (commentPos >= 0)
                    rhs = rhs.Substring(0, commentPos);

                double parsed;
                if (!double.TryParse(rhs.Trim(),
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out parsed))
                    return false;

                return Math.Abs(parsed - value) < 0.0001;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Warns when a driven equation evaluates to zero or negative. A driving
        /// dimension cannot be negative, so this means the input is outside the
        /// range the model supports (e.g. a ceiling height low enough that the
        /// required pipe length goes below zero). SOLIDWORKS may still "rebuild",
        /// leaving geometry that is silently wrong, so say it plainly.
        /// </summary>
        private static void WarnOnOutOfRangeEquations(EquationMgr eqMgr, string variableName, double value)
        {
            if (eqMgr == null)
                return;

            try
            {
                int count = eqMgr.GetCount();

                for (int i = 0; i < count; i++)
                {
                    string eq = eqMgr.get_Equation(i);
                    if (string.IsNullOrEmpty(eq))
                        continue;

                    // Only the derived equations matter; the one we set is an input.
                    string name = ExtractQuotedName(eq);
                    if (string.Equals(name, variableName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    double v;
                    try { v = eqMgr.get_Value(i); } catch { continue; }

                    if (v <= 0)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            $">>> OUT OF RANGE: with {variableName}={value}, equation '{name ?? eq}' " +
                            $"evaluates to {v}. A driven dimension cannot be zero or negative - the " +
                            "geometry for this input is not achievable with this model. Check that the " +
                            "selected option covers this value.");
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Range check failed: " + ex.Message);
            }
        }

        /// <summary>Logs each equation and its evaluated value. Guarded; diagnostic only.</summary>
        private static void DumpEquationValues(EquationMgr eqMgr)
        {
            if (eqMgr == null)
                return;

            try
            {
                int count = eqMgr.GetCount();
                for (int j = 0; j < count; j++)
                {
                    string eqStr = eqMgr.get_Equation(j);

                    string valText;
                    try { valText = eqMgr.get_Value(j).ToString(System.Globalization.CultureInfo.InvariantCulture); }
                    catch { valText = "?"; }

                    LoggerService.Debug("SolidWorksGenerationService",
                        $"   equation[{j}] {eqStr}  ->  {valText}");
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService", "Equation dump failed: " + ex.Message);
            }
        }

        /// <summary>Returns the text between the first pair of double quotes, or null.</summary>
        private static string ExtractQuotedName(string equation)
        {
            int first = equation.IndexOf('"');
            if (first < 0) return null;
            int second = equation.IndexOf('"', first + 1);
            if (second <= first) return null;
            return equation.Substring(first + 1, second - first - 1).Trim();
        }

        /// <summary>
        /// From a driving-equation LEFT-hand name, returns the COMPONENT file's base name, or
        /// null if the equation does not drive a component. Component-driving equations end
        /// with the component's document type, e.g.
        ///   "D1@Boss-Extrude1@DBGPART..021&lt;1&gt;.Part"  -> "DBGPART..021"
        /// Top-level equations ("D1@REF SKETCH", "Groovecount@IF SW GROOVE") do NOT end that
        /// way and return null, so they are ignored. Fully string-based - no hardcoded names.
        /// </summary>
        private static string ExtractComponentBaseFromEquationName(string lhsName)
        {
            if (string.IsNullOrWhiteSpace(lhsName))
                return null;

            bool isComponent =
                lhsName.EndsWith(".Part", StringComparison.OrdinalIgnoreCase) ||
                lhsName.EndsWith(".Assembly", StringComparison.OrdinalIgnoreCase);
            if (!isComponent)
                return null;

            int at = lhsName.LastIndexOf('@');
            if (at < 0)
                return null;

            string tail = lhsName.Substring(at + 1);          // "DBGPART..021<1>.Part"

            int dot = tail.LastIndexOf('.');
            if (dot >= 0) tail = tail.Substring(0, dot);      // "DBGPART..021<1>"

            int lt = tail.IndexOf('<');
            if (lt >= 0) tail = tail.Substring(0, lt);        // "DBGPART..021"

            return tail.Trim();
        }

        /// <summary>
        /// Walks the feature tree of <paramref name="model"/> after a failed rebuild and
        /// logs every feature (including individual mates, which live as sub-features of
        /// the mate group) that carries a non-zero error code, so the "What's Wrong" list
        /// ends up in our log. Best-effort and fully guarded: any API hiccup is swallowed
        /// so a diagnostic can never abort or crash a generation run. Capped to avoid
        /// flooding the log on a large assembly.
        /// </summary>
        private void LogRebuildErrors(ModelDoc2 model)
        {
            if (model == null)
                return;

            try
            {
                var cap = new int[1];   // boxed counter shared across the recursion
                cap[0] = 0;
                var problems = new List<string>();

                Feature feat = model.FirstFeature() as Feature;
                while (feat != null)
                {
                    LogFeatureErrorsRecursive(feat, 0, cap, problems);
                    if (cap[0] >= 60) break;   // stop flooding
                    feat = feat.GetNextFeature() as Feature;
                }

                if (cap[0] == 0)
                    LoggerService.Log("SolidWorksGenerationService",
                        "Rebuild-error scan: no assembly-level feature/mate reported an error code. " +
                        "NOTE: a component whose geometry did not regenerate but reported NO error " +
                        "(e.g. a reference-dimension-driven groove that kept its old shape) will NOT " +
                        "appear here - SOLIDWORKS does not flag that as an error, so this list cannot " +
                        "explain the groove problem.");
                else
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Rebuild-error scan: {cap[0]} problem(s) -> " + string.Join("  |  ", problems));
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService", "Rebuild-error scan failed: " + ex.Message);
            }
        }

        private void LogFeatureErrorsRecursive(Feature feat, int depth, int[] cap, List<string> problems)
        {
            if (feat == null || depth > 6 || cap[0] >= 60)
                return;

            try
            {
                bool isWarning = false;
                int code = feat.GetErrorCode2(out isWarning);
                if (code != 0)
                {
                    cap[0]++;

                    // Turn the raw code into its swFeatureError_e name so the log says WHAT
                    // failed, not just a number (e.g. code=1 -> swFeatureErrorUnknown, which
                    // on a '(Reference)' feature is a generic component-reference warning).
                    string meaning;
                    try { meaning = ((swFeatureError_e)code).ToString() + " (code " + code + ")"; }
                    catch { meaning = "code " + code; }

                    string line =
                        $"'{feat.Name}' ({feat.GetTypeName2()}) {meaning} [{(isWarning ? "warning" : "ERROR")}]";

                    problems?.Add(line);
                    LoggerService.Warning("SolidWorksGenerationService", "Rebuild issue: feature " + line);
                }
            }
            catch { /* some feature types don't support the query; ignore */ }

            // Recurse into sub-features - individual mates live under the mate-group feature.
            try
            {
                Feature sub = feat.GetFirstSubFeature() as Feature;
                while (sub != null && cap[0] < 60)
                {
                    LogFeatureErrorsRecursive(sub, depth + 1, cap, problems);
                    sub = sub.GetNextSubFeature() as Feature;
                }
            }
            catch { /* diagnostic feature walk is best-effort; some feature types reject sub-feature traversal */ }
        }

        /// <summary>
        /// Returns the loaded ModelDoc2 for a component, resolving it first if it is
        /// lightweight/suppressed (a just-inserted sub-assembly's children usually are,
        /// so GetModelDoc2 returns null until resolved). Returns null if still unavailable.
        /// </summary>
        private static ModelDoc2 ResolveComponentModel(Component2 comp)
        {
            if (comp == null)
                return null;

            ModelDoc2 model = comp.GetModelDoc2() as ModelDoc2;
            if (model != null)
                return model;

            LoggerService.Log("SolidWorksGenerationService",
                "Component model not loaded (lightweight/suppressed); resolving and retrying.");
            try
            {
                comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not resolve component: " + ex.Message);
            }

            return comp.GetModelDoc2() as ModelDoc2;
        }

        /// <summary>
        /// Saves the part OR assembly that <paramref name="comp"/> points to under a new
        /// number into <paramref name="outputFolder"/> (a "change part"/"change assembly"),
        /// keeping the component's own file extension. Because this is a plain SaveAs (not
        /// Save-As-Copy), the parent's reference is repointed to the new file for the rest
        /// of this session - which is exactly why we must SaveAs UP the chain (part first,
        /// then its containing assembly) so nothing dirty is left pointing at a standard
        /// library file. Returns the new file path.
        /// </summary>
        public string SaveComponentAs(Component2 comp, string outputFolder, string newNumber)
        {
            if (comp == null)
                throw new Exception("Component is null for SaveAs.");

            ModelDoc2 model = ResolveComponentModel(comp);
            if (model == null)
                throw new Exception("Could not get the component model (lightweight/suppressed) for SaveAs.");

            Directory.CreateDirectory(outputFolder);

            string ext = Path.GetExtension(model.GetPathName());
            if (string.IsNullOrEmpty(ext))
                ext = ".sldprt";

            string newPath = Path.Combine(outputFolder, newNumber + ext);

            int errors = 0;
            int warnings = 0;

            // Rebuild before saving so the file is written with up-to-date geometry.
            // The part changed (chr), so a containing assembly is dirty until rebuilt;
            // ForceRebuild3(false) rebuilds the WHOLE component tree (all sub-components
            // and mates), so everything dependent on the new value updates. A false result
            // means the rebuild hit errors - surface it rather than saving silently.
            bool rebuilt = model.ForceRebuild3(false);
            if (!rebuilt)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Rebuild reported errors for " + model.GetPathName() +
                    " - dependent geometry/mates may not have updated cleanly.");
                LogRebuildErrors(model);
            }

            LoggerService.Log("SolidWorksGenerationService",
                "Component SaveAs from " + model.GetPathName() + " -> " + newPath);

            bool result =
                model.Extension.SaveAs(
                    newPath,
                    (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                    null,
                    ref errors,
                    ref warnings);

            if (!result)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"Component SaveAs failed Errors={errors} Warnings={warnings}"));
                throw new Exception($"Component SaveAs failed\nErrors={errors}\nWarnings={warnings}");
            }

            LoggerService.Log("SolidWorksGenerationService", "Saved change component to " + newPath);
            return newPath;
        }

        /// <summary>
        /// Makes the document at <paramref name="path"/> the active one. Titles are
        /// unreliable for this (with/without extension varies), so activate by file
        /// name and report failure instead of silently leaving the wrong document
        /// active - saving then writes the wrong file.
        /// </summary>
        public bool ActivateDocumentByPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            int errors = 0;

            ModelDoc2 activated =
                _swApp.ActivateDoc3(Path.GetFileName(path), false, 0, ref errors);

            if (activated == null)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Could not activate '{Path.GetFileName(path)}' (errors={errors}).");
                return false;
            }

            ActiveModel = activated;
            ActiveAssembly = activated as AssemblyDoc;

            LoggerService.Debug("SolidWorksGenerationService",
                "Active document is now " + activated.GetPathName());

            return true;
        }

        /// <summary>
        /// Lists what the active assembly's top-level components actually point at,
        /// and reports whether <paramref name="mustContainPath"/> is among them.
        /// Used to PROVE a component replacement really took, rather than trusting
        /// the API's return value.
        /// </summary>
        public bool VerifyAssemblyReferences(string mustContainPath)
        {
            AssemblyDoc asm = ActiveAssembly;
            if (asm == null)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "No active assembly to verify references on.");
                return false;
            }

            bool found = false;

            try
            {
                // ALL levels: the part we care about is often nested inside a
                // sub-assembly, so a top-level-only check reports a false failure.
                object[] comps = (object[])asm.GetComponents(false);

                LoggerService.Log("SolidWorksGenerationService",
                    $"Assembly references ({comps?.Length ?? 0} components, all levels):");

                if (comps != null)
                {
                    foreach (object o in comps)
                    {
                        var c = o as Component2;
                        if (c == null)
                            continue;

                        string p = c.GetPathName();

                        // The full component list (100+ lines) is bulk noise; keep it at Debug.
                        LoggerService.Debug("SolidWorksGenerationService", "    -> " + p);

                        if (!string.IsNullOrEmpty(p) &&
                            string.Equals(p, mustContainPath, StringComparison.OrdinalIgnoreCase))
                            found = true;
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not enumerate assembly references: " + ex.Message);
                return false;
            }

            if (!found)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception(
                        "REFERENCE CHECK FAILED: the assembly does NOT reference " +
                        mustContainPath + " (see the list above). The replacement did not take."));
            }
            else
            {
                LoggerService.Log("SolidWorksGenerationService",
                    "Reference check OK: the assembly references " + mustContainPath);
            }

            return found;
        }

        /// <summary>
        /// The chain of files from a component UP to the top of the open assembly:
        /// [0] is the component itself, the last entry is the top assembly. When
        /// this has more than two entries the component is NESTED inside a
        /// sub-assembly - and then replacing it edits that SUB-ASSEMBLY, not the
        /// top one, so the change is lost unless every level is rebuilt.
        /// </summary>
        public List<string> GetAncestorChain(Component2 comp)
        {
            var chain = new List<string>();

            try
            {
                Component2 c = comp;

                while (c != null)
                {
                    string p = c.GetPathName();

                    if (!string.IsNullOrEmpty(p))
                        chain.Add(p);

                    c = c.GetParent();
                }

                // GetParent() returns null once it reaches a TOP-LEVEL component, so
                // the loop never yields the open document itself. Add it explicitly -
                // without this the last SUB-assembly is mistaken for the top, it is
                // never saved under a new number, and the standard file keeps the
                // reference to the changed part (which is then lost on disk).
                string topPath = ActiveModel?.GetPathName();

                if (!string.IsNullOrEmpty(topPath) &&
                    !chain.Any(p => string.Equals(p, topPath, StringComparison.OrdinalIgnoreCase)))
                {
                    chain.Add(topPath);
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not walk the component ancestry: " + ex.Message);
            }

            return chain;
        }

        /// <summary>
        /// Finds a component by its file path at ANY level of the active assembly.
        /// Used to walk the chain from a nested part up to the top.
        /// </summary>
        public Component2 FindComponentByPathAnyLevel(string path)
        {
            AssemblyDoc asm = ActiveAssembly;
            if (asm == null || string.IsNullOrWhiteSpace(path))
                return null;

            try
            {
                object[] comps = (object[])asm.GetComponents(false);   // all levels
                if (comps == null)
                    return null;

                foreach (object o in comps)
                {
                    var c = o as Component2;
                    if (c == null)
                        continue;

                    if (string.Equals(c.GetPathName(), path, StringComparison.OrdinalIgnoreCase))
                        return c;
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "FindComponentByPathAnyLevel failed: " + ex.Message);
            }

            return null;
        }

        /// <summary>Finds a direct child component of the active assembly by its file path.</summary>
        public Component2 FindChildByPath(string path)
        {
            AssemblyDoc asm = ActiveAssembly;
            if (asm == null || string.IsNullOrWhiteSpace(path))
                return null;

            try
            {
                object[] comps = (object[])asm.GetComponents(true);   // top level only
                if (comps == null)
                    return null;

                foreach (object o in comps)
                {
                    var c = o as Component2;
                    if (c == null)
                        continue;

                    if (string.Equals(c.GetPathName(), path, StringComparison.OrdinalIgnoreCase))
                        return c;
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "FindChildByPath failed: " + ex.Message);
            }

            return null;
        }

        /// <summary>The file a component points at, or null.</summary>
        public string GetComponentPath(Component2 comp)
        {
            try
            {
                return comp?.GetPathName();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Swaps the file a component points at, for every instance, re-attaching
        /// mates. This is the ONLY reliable way to make an assembly reference a
        /// different part: Extension.SaveAs on a component writes the copy but
        /// leaves the parent assembly pointing at the ORIGINAL file, so the
        /// assembly would keep the standard geometry while the copy carried the
        /// new value. The replacement file must exist on disk and must not be
        /// open in SOLIDWORKS.
        /// </summary>
        public bool ReplaceComponentFile(Component2 comp, string newFilePath, bool rebuild = true)
        {
            if (comp == null)
                throw new Exception("Component is null for replace.");

            if (string.IsNullOrWhiteSpace(newFilePath) || !File.Exists(newFilePath))
                throw new Exception("Replacement file does not exist: " + newFilePath);

            AssemblyDoc asm = ActiveAssembly;
            if (asm == null)
                throw new Exception("No active assembly for component replace.");

            var asmModel = (ModelDoc2)asm;

            asmModel.ClearSelection2(true);

            if (!comp.Select4(false, null, false))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not select the component to replace: " + comp.Name2);
                return false;
            }

            // AllInstances = true, ReAttachMates = true (the replacement is a copy
            // of the original, so every mate reference still exists).
            bool ok = asm.ReplaceComponents(newFilePath, string.Empty, true, true);

            asmModel.ClearSelection2(true);

            if (!ok)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "ReplaceComponents FAILED for " + newFilePath);
                return false;
            }

            // Rebuild re-solves the re-attached mates. The vault-repoint pass replaces MANY
            // components and rebuilding the (large) master after each one is the slow part of a
            // run, so it passes rebuild=false and rebuilds ONCE after all replacements.
            if (rebuild)
                asmModel.ForceRebuild3(false);

            // Per-item bulk line -> Verbose only (the repoint/driven-variant callers summarise).
            LoggerService.Debug("SolidWorksGenerationService",
                "Component replaced; assembly now references " + newFilePath);

            return true;
        }

        /// <summary>
        /// Removes SOLIDWORKS' stale "~$" owner file beside a document. Force-killing SOLIDWORKS
        /// can leave it, and PDM then thinks the file is still open and refuses check-in.
        /// </summary>
        public static void DeleteStaleOwnerFile(string filePath)
        {
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                string ownerFile = Path.Combine(dir, "~$" + Path.GetFileName(filePath));

                if (File.Exists(ownerFile))
                {
                    File.Delete(ownerFile);
                    LoggerService.Log("SolidWorksGenerationService", "Deleted stale owner file: " + ownerFile);
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Could not delete stale owner file for " + filePath + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Opens a just-packed change-part copy and repoints any reference that still points
        /// OUTSIDE the vault (a bought-out / rename-skip part Pack and Go left pointing at, e.g.,
        /// a D: library) to the SAME file INSIDE the vault, found under <paramref name="vaultRoot"/>.
        /// Per policy, a part NOT found in the vault is LOGGED and left as-is - it is NEVER
        /// resolved from another drive. Best-effort: failures are logged, never fatal. Saves the
        /// copy only if something changed, then closes it.
        /// </summary>
        public void RepointPackedCopyIntoVault(string topPath, string vaultRoot, string libraryRoot)
        {
            if (string.IsNullOrWhiteSpace(topPath) || string.IsNullOrWhiteSpace(vaultRoot) || !File.Exists(topPath))
                return;

            if (!OpenAssembly(topPath))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Vault repoint: could not open the packed copy to check its references: " + topPath);
                return;
            }

            try
            {
                int changed = RepointActiveAssemblyRefsIntoVault(vaultRoot, libraryRoot);
                if (changed > 0)
                {
                    Save();
                    LoggerService.Log("SolidWorksGenerationService",
                        $"Vault repoint: saved '{Path.GetFileName(topPath)}' after repointing " +
                        $"{changed} out-of-vault reference(s) into the vault.");
                }
            }
            finally
            {
                CloseActiveDocument();
            }
        }

        /// <summary>
        /// Repoints out-of-vault references on the ALREADY-OPEN active assembly (e.g. the master),
        /// then saves if anything changed. In-vault is judged by <paramref name="vaultRoot"/>
        /// (the vault view root); replacements are searched under <paramref name="libraryRoot"/>.
        /// </summary>
        public void RepointActiveAssemblyIntoVault(string vaultRoot, string libraryRoot)
        {
            if (string.IsNullOrWhiteSpace(vaultRoot) || ActiveAssembly == null)
                return;

            int changed = RepointActiveAssemblyRefsIntoVault(vaultRoot, libraryRoot);
            if (changed > 0)
            {
                Save();
                LoggerService.Log("SolidWorksGenerationService",
                    $"Vault repoint: saved the active assembly after repointing {changed} out-of-vault reference(s).");
            }
        }

        /// <summary>
        /// The engine of the vault-repoint pass on the ACTIVE assembly. A reference is "in vault"
        /// when its path is under <paramref name="vaultRoot"/> (the vault view root, e.g. C:\INN -
        /// this includes BOTH the library AND the output folder). An out-of-vault reference (e.g. a
        /// D: library) is replaced with the same-named file found under <paramref name="libraryRoot"/>
        /// (the vault LIBRARY - never the output folder). A part with no in-vault twin is logged and
        /// left untouched - never taken from another drive. Returns how many were repointed.
        /// </summary>
        private int RepointActiveAssemblyRefsIntoVault(string vaultRoot, string libraryRoot)
        {
            AssemblyDoc asm = ActiveAssembly;
            if (asm == null)
                return 0;

            // Collect DISTINCT out-of-vault reference paths FIRST (replacing mutates the tree).
            var outOfVault = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                object[] comps = (object[])asm.GetComponents(false);   // all levels
                if (comps != null)
                {
                    foreach (object o in comps)
                    {
                        string p = (o as Component2)?.GetPathName();
                        if (string.IsNullOrEmpty(p))
                            continue;

                        // Under the vault view root (library OR output folder) => in vault, leave it.
                        if (p.StartsWith(vaultRoot, StringComparison.OrdinalIgnoreCase))
                            continue;

                        outOfVault.Add(p);
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Vault repoint: could not enumerate references: " + ex.Message);
                return 0;
            }

            if (outOfVault.Count == 0)
                return 0;

            int repointed = 0;
            var nameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string searchRoot = string.IsNullOrWhiteSpace(libraryRoot) ? vaultRoot : libraryRoot;

            foreach (string oldPath in outOfVault)
            {
                // The repoint can replace many components (each with a rebuild), so give the
                // operator's Terminate a checkpoint here - otherwise the run cannot be stopped
                // until the whole repoint finishes.
                LAFConfigurator.Services.Infrastructure.GenerationCancellation.ThrowIfCancelled("vault repoint");

                string fileName = Path.GetFileName(oldPath);
                string vaultPath = FindFileUnderVault(searchRoot, fileName, nameCache);

                if (vaultPath == null)
                {
                    LoggerService.Error("SolidWorksGenerationService", new Exception(
                        $"Out-of-vault reference '{oldPath}': '{fileName}' was NOT found in the vault library under " +
                        $"'{searchRoot}'. Per policy it is NOT resolved from another drive - the change part " +
                        "keeps the external reference and will fail check-in until this part is in the vault."));
                    continue;
                }

                Component2 inst = FindComponentByPathAnyLevel(oldPath);
                if (inst == null)
                    continue;

                try
                {
                    // ReplaceComponentFile uses AllInstances = true, so one call fixes every
                    // instance of this file. rebuild=false: defer the (slow, on a big master)
                    // rebuild until AFTER all replacements - one rebuild instead of N.
                    if (ReplaceComponentFile(inst, vaultPath, rebuild: false))
                    {
                        repointed++;
                        // Bulk per-item detail -> Verbose only; the caller logs a one-line summary.
                        LoggerService.Debug("SolidWorksGenerationService",
                            $"Vault repoint: '{oldPath}' -> '{vaultPath}'.");
                    }
                }
                catch (Exception ex)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Vault repoint: could not replace '{oldPath}' (continuing): " + ex.Message);
                }
            }

            // Single rebuild after ALL replacements (re-solves every re-attached mate at once).
            if (repointed > 0)
            {
                try { ((ModelDoc2)asm).ForceRebuild3(false); }
                catch (Exception ex)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "Vault repoint: final rebuild after replacements threw (continuing): " + ex.Message);
                }
            }

            return repointed;
        }

        /// <summary>First file named <paramref name="fileName"/> anywhere under the vault root, or null.
        /// Cached per name. A name in several folders logs a warning and takes the first hit.</summary>
        private static string FindFileUnderVault(string vaultRoot, string fileName, Dictionary<string, string> cache)
        {
            string cached;
            if (cache.TryGetValue(fileName, out cached))
                return cached;

            string found = null;
            try
            {
                string[] hits = Directory.GetFiles(vaultRoot, fileName, SearchOption.AllDirectories);
                if (hits.Length > 0)
                {
                    found = hits[0];
                    if (hits.Length > 1)
                        LoggerService.Warning("SolidWorksGenerationService",
                            $"Vault repoint: '{fileName}' exists in {hits.Length} vault folders; using '{found}'.");
                }
            }
            catch (Exception ex)
            {
                // A search failure (path too long, access denied) would otherwise masquerade
                // as "file not in vault" for the caller - record why the search itself failed.
                LoggerService.Debug("SolidWorksGenerationService",
                    $"Vault repoint: search for '{fileName}' under '{vaultRoot}' threw ({ex.Message}); treating as not found.");
            }

            cache[fileName] = found;
            return found;
        }

        /// <summary>
        /// Writes a COMPONENT's own document to disk. Saving the parent assembly
        /// (Save3 on the active doc) does NOT write modified referenced parts, so
        /// after changing a global variable on a component the part file would keep
        /// its old value on disk while memory showed the new one - the assembly then
        /// reloads the stale part and the geometry never changes.
        /// </summary>
        public void SaveComponentDocument(Component2 comp)
        {
            if (comp == null)
                throw new Exception("Component is null for save.");

            ModelDoc2 model = ResolveComponentModel(comp);
            if (model == null)
                throw new Exception("Could not get the component model for save.");

            string path = model.GetPathName();

            int errors = 0;
            int warnings = 0;

            bool rebuilt = model.ForceRebuild3(false);
            if (!rebuilt)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Rebuild reported errors before saving " + path);
                LogRebuildErrors(model);
            }

            bool saved =
                model.Save3(
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                    ref errors,
                    ref warnings);

            if (!saved)
            {
                LoggerService.Error("SolidWorksGenerationService",
                    new Exception($"Component save FAILED Errors={errors} Warnings={warnings} Path={path}"));
                throw new Exception(
                    $"Component save failed\nErrors={errors}\nWarnings={warnings}\n{path}");
            }

            LoggerService.Log("SolidWorksGenerationService",
                "Saved component document to disk: " + path);
        }

        /// <summary>
        /// Forces a full rebuild of the active (top) assembly so every mate and dependent
        /// component re-solves - call right after a driven variable changes a part's
        /// geometry, before saving, so the whole assembly reflects the new value. Logs the
        /// "What's Wrong" list if the rebuild reports errors.
        /// </summary>
        /// <summary>
        /// Sets (creates or overwrites) a document-level custom property on the ACTIVE model -
        /// e.g. "Vial category" = "TUBULAR". Text type. Used to push a UI value onto a built
        /// change part instead of leaving the value baked into the skeleton. The caller saves
        /// the model afterwards. Best-effort: logged, never thrown.
        /// </summary>
        public bool SetCustomPropertyOnActiveModel(string name, string value)
        {
            if (ActiveModel == null)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Set custom property '{name}': no active model.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(name))
                return false;

            try
            {
                // Document-level (the "Custom" tab): empty configuration name.
                CustomPropertyManager cpm =
                    ActiveModel.Extension.get_CustomPropertyManager(string.Empty);

                // DeleteAndAdd overwrites an existing property of the same name.
                int rc = cpm.Add3(
                    name,
                    (int)swCustomInfoType_e.swCustomInfoText,
                    value ?? string.Empty,
                    (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd);

                LoggerService.Log("SolidWorksGenerationService",
                    $"Custom property '{name}' set to '{value}' on '{ActiveModel.GetTitle()}' (rc={rc}).");
                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Could not set custom property '{name}' to '{value}': {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Stamps every file THIS RUN generated with its own new number, in the custom property
        /// <paramref name="propertyName"/> (e.g. "PartNo"): the ACTIVE model and every component
        /// of it whose file lives under <paramref name="generatedFolder"/>.
        ///
        /// The folder is the guard rail. A generated assembly also contains STANDARD library
        /// components (bought-outs, bolts); writing a property into those would dirty - and try
        /// to save, and in a vault check out - files shared by every other machine. Only files
        /// inside this run's output folder are touched.
        ///
        /// The value is the file's own stem, which IS the number just issued (from the PDM
        /// serial when the vault is available, from the offline series when it is not).
        ///
        /// Every file that ends up WITHOUT the property is named in a warning, so a missing
        /// PartNo is visible in the log rather than only in SolidWorks. Returns how many files
        /// were stamped.
        /// </summary>
        public int StampNumberPropertyOnGeneratedFiles(string propertyName, string generatedFolder)
        {
            if (string.IsNullOrWhiteSpace(propertyName))
                return 0;

            if (ActiveModel == null)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Stamp '{propertyName}': no active model.");
                return 0;
            }

            string root = (generatedFolder ?? string.Empty).TrimEnd('\\');

            int stamped = 0;
            var missing = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                // The active model itself (the top assembly of what was just built).
                if (StampOne(ActiveModel, propertyName, root, seen, missing))
                    stamped++;

                AssemblyDoc asm = ActiveModel as AssemblyDoc;

                if (asm != null)
                {
                    object[] comps = (object[])asm.GetComponents(false);   // all levels

                    foreach (object o in comps ?? new object[0])
                    {
                        Component2 comp = o as Component2;
                        if (comp == null)
                            continue;

                        ModelDoc2 doc = comp.GetModelDoc2() as ModelDoc2;

                        if (doc == null)
                        {
                            // Lightweight components have no loaded model; resolve on demand.
                            try { comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved); }
                            catch (Exception ex)
                            {
                                LoggerService.Debug("SolidWorksGenerationService",
                                    $"On-demand resolve of '{comp.Name2}' failed ({ex.Message}); it will be skipped.");
                            }
                            doc = comp.GetModelDoc2() as ModelDoc2;
                        }

                        if (doc == null)
                            continue;

                        if (StampOne(doc, propertyName, root, seen, missing))
                            stamped++;
                    }
                }

                if (missing.Count > 0)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"'{propertyName}' is MISSING on {missing.Count} generated file(s): " +
                        string.Join(", ", missing) +
                        $". Those files carry no part number in SolidWorks - set '{propertyName}' " +
                        "on them by hand, or re-run this change part.");
                }

                LoggerService.Log("SolidWorksGenerationService",
                    $"'{propertyName}' stamped on {stamped} generated file(s) under " +
                    $"'{System.IO.Path.GetFileName(root)}'.");
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Could not stamp '{propertyName}': {ex.Message}");
            }

            return stamped;
        }

        /// <summary>
        /// Writes the file's own number into <paramref name="propertyName"/> and saves it, when
        /// the file sits under <paramref name="root"/>. Reads the property back: a value that
        /// does not stick is added to <paramref name="missing"/> rather than passing silently.
        /// </summary>
        private static bool StampOne(
            ModelDoc2 doc,
            string propertyName,
            string root,
            HashSet<string> seen,
            List<string> missing)
        {
            string path = doc.GetPathName();

            if (string.IsNullOrEmpty(path))
                return false;

            // Only this run's own files - never a standard library part.
            if (root.Length > 0 &&
                !path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!seen.Add(path))
                return false;

            string number = System.IO.Path.GetFileNameWithoutExtension(path);
            string name = System.IO.Path.GetFileName(path);

            try
            {
                CustomPropertyManager cpm = doc.Extension.get_CustomPropertyManager(string.Empty);

                cpm.Add3(
                    propertyName,
                    (int)swCustomInfoType_e.swCustomInfoText,
                    number,
                    (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd);

                // Prove it took: an Add3 that returns "OK" on a read-only document still
                // leaves the property empty, and that must not pass as done.
                string stored;
                string resolved;
                bool wasResolved;
                cpm.Get5(propertyName, false, out stored, out resolved, out wasResolved);

                if (string.IsNullOrWhiteSpace(resolved) && string.IsNullOrWhiteSpace(stored))
                {
                    missing.Add(name);
                    return false;
                }

                int e = 0, w = 0;
                doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);

                LoggerService.Debug("SolidWorksGenerationService",
                    $"   {propertyName} = '{number}' on '{name}'.");

                return true;
            }
            catch (Exception ex)
            {
                missing.Add(name + " (" + ex.Message + ")");
                return false;
            }
        }

        /// <summary>
        /// Suppresses (or unsuppresses) a feature by NAME wherever it appears among the ACTIVE
        /// assembly's component parts, in ALL their configurations, and saves each part that
        /// changed. Used to drop the "top coupling cut" feature (in the IF SW / OF SW guide
        /// parts) for a 2 ml vial and keep it for larger vials. Matching by the distinctive
        /// feature name means it hits exactly those parts even though they are renumbered per
        /// change part. Best-effort: logged, never thrown. Returns how many parts changed.
        /// </summary>
        public int SetFeatureSuppressionByName(string featureName, bool suppress)
        {
            if (string.IsNullOrWhiteSpace(featureName))
                return 0;

            AssemblyDoc asm = ActiveModel as AssemblyDoc;
            if (asm == null)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Suppress feature '{featureName}': no active assembly.");
                return 0;
            }

            int state = suppress
                ? (int)swFeatureSuppressionAction_e.swSuppressFeature
                : (int)swFeatureSuppressionAction_e.swUnSuppressFeature;

            int affected = 0;
            var savedParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                object[] comps = (object[])asm.GetComponents(false); // all levels
                if (comps == null)
                    return 0;

                int scanned = 0;

                foreach (object o in comps)
                {
                    Component2 comp = o as Component2;
                    if (comp == null)
                        continue;

                    // A lightweight/suppressed component has no loaded model, so its features
                    // are invisible - resolve it first so 'top coupling cut' can be found.
                    ModelDoc2 part = comp.GetModelDoc2() as ModelDoc2;
                    if (part == null)
                    {
                        try { comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved); }
                        catch (Exception ex)
                        {
                            LoggerService.Debug("SolidWorksGenerationService",
                                $"On-demand resolve of '{comp.Name2}' failed ({ex.Message}); feature scan will skip it.");
                        }
                        part = comp.GetModelDoc2() as ModelDoc2;
                    }
                    if (part == null)
                        continue;

                    scanned++;

                    Feature feat = FindFeatureByName(part, featureName);
                    if (feat == null)
                        continue;

                    bool ok = feat.SetSuppression2(
                        state, (int)swInConfigurationOpts_e.swAllConfiguration, null);

                    if (!ok)
                        continue;

                    string path = part.GetPathName();
                    if (!string.IsNullOrEmpty(path) && savedParts.Add(path))
                    {
                        affected++;
                        int e = 0, w = 0;
                        part.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);
                        LoggerService.Log("SolidWorksGenerationService",
                            $"   Feature '{featureName}' {(suppress ? "suppressed" : "unsuppressed")} in " +
                            $"'{System.IO.Path.GetFileName(path)}' and saved.");
                    }
                }

                LoggerService.Debug("SolidWorksGenerationService",
                    $"Feature '{featureName}': scanned {scanned} resolved component part(s).");

                if (affected == 0)
                    LoggerService.Log("SolidWorksGenerationService",
                        $"Feature '{featureName}': NOT FOUND in this skeleton's components - nothing to " +
                        $"{(suppress ? "suppress" : "unsuppress")}. This is fine: not every skeleton has it.");
                else
                    LoggerService.Log("SolidWorksGenerationService",
                        $"Feature '{featureName}': {(suppress ? "SUPPRESSED" : "unsuppressed")} in " +
                        $"{affected} component part(s) (all configurations).");
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Could not set suppression of feature '{featureName}': {ex.Message}");
            }

            return affected;
        }

        /// <summary>
        /// A feature of a part matching <paramref name="name"/> (case-insensitive), searching the
        /// whole feature tree including sub-features (features inside folders / patterns), or null.
        /// </summary>
        private static Feature FindFeatureByName(ModelDoc2 part, string name)
        {
            Feature feat = part.FirstFeature() as Feature;
            while (feat != null)
            {
                Feature hit = MatchInFeatureTree(feat, name);
                if (hit != null)
                    return hit;
                feat = feat.GetNextFeature() as Feature;
            }
            return null;
        }

        /// <summary>The feature (or one of its sub-features) matching <paramref name="name"/>, or null.</summary>
        private static Feature MatchInFeatureTree(Feature feat, string name)
        {
            if (feat == null)
                return null;

            try
            {
                if (string.Equals(feat.Name, name, StringComparison.OrdinalIgnoreCase))
                    return feat;
            }
            catch { /* some feature types throw on .Name; skip them */ }

            Feature sub = feat.GetFirstSubFeature() as Feature;
            while (sub != null)
            {
                Feature hit = MatchInFeatureTree(sub, name);
                if (hit != null)
                    return hit;
                sub = sub.GetNextSubFeature() as Feature;
            }
            return null;
        }

        /// <summary>
        /// Final "settle" pass for a change-part assembly - mirrors EXACTLY what the operator
        /// does by hand: CLOSE every open document (so no stale in-memory component lingers),
        /// OPEN the assembly fresh so every component resolves from disk, Ctrl+Shift+Q
        /// (ForceRebuildAll = all configurations), SAVE, and close. This regenerates the
        /// mate-reference coordinate (MRC-SWNS) that positions the change part - it depends on
        /// the freshly-rebuilt component geometry, and without this final fresh rebuild it is
        /// saved STALE, so the master mates the part to an offset/rotated position until the
        /// operator opens the change part and rebuilds it. Best-effort: logged, never thrown.
        /// </summary>
        public bool SettleChangePartAssembly(string path, string suppressFeatureName = null, bool suppress = false)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "SettleChangePartAssembly: file not found: " + path);
                return false;
            }

            try
            {
                // Clear the session so the reopen resolves every component from disk (not a
                // stale copy a prior step left loaded).
                CloseAllOpenDocuments();

                if (!OpenAssembly(path))
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "SettleChangePartAssembly: could not reopen " + path);
                    return false;
                }

                int e = 0, w = 0;
                _swApp.ActivateDoc3(ActiveModel.GetTitle(), true,
                    (int)swRebuildOnActivation_e.swUserDecision, ref e);

                // Apply the vial-size feature suppression HERE, on the freshly-loaded components,
                // as the very last thing before the rebuild+save - so it is set on resolved parts
                // and can never be overwritten by an earlier rebuild pass.
                if (!string.IsNullOrWhiteSpace(suppressFeatureName))
                    SetFeatureSuppressionByName(suppressFeatureName, suppress);

                bool ok = ActiveModel.Extension.ForceRebuildAll();   // Ctrl+Shift+Q, all configs

                ActiveModel.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);

                LoggerService.Log("SolidWorksGenerationService",
                    $"Settled change-part assembly '{Path.GetFileName(path)}' (fresh open + Ctrl+Shift+Q, " +
                    $"ForceRebuildAll ok={ok}, saved) so its mount coordinate is regenerated before the " +
                    "master mates it.");

                CloseActiveDocument();
                return ok;
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "SettleChangePartAssembly failed for " + path + ": " + ex.Message);
                return false;
            }
        }

        public void RebuildActiveModel()
        {
            if (ActiveModel == null)
            {
                LoggerService.Warning("SolidWorksGenerationService", "RebuildActiveModel called with no active model.");
                return;
            }

            bool rebuilt = ActiveModel.ForceRebuild3(false);
            if (!rebuilt)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Rebuild after variable change reported errors - see the scan below.");
                LogRebuildErrors(ActiveModel);
            }
            else
            {
                LoggerService.Log("SolidWorksGenerationService",
                    "Rebuilt active assembly after variable change; dependent components/mates re-solved.");
            }
        }

        public void Save()
        {
            int errors = 0;
            int warnings = 0;

            // FINAL "rebuild again - ALL configurations" pass (Ctrl+Shift+Q on the whole
            // master). The normal ForceRebuild3 (fallback below) only re-solves the ACTIVE
            // configuration, so features driven PER CONFIGURATION keep their stale geometry -
            // most importantly the reference-dimension GROOVE patterns in the non-standard
            // starwheels (the count VALUE updates but the pattern is not re-cut). This is the
            // automated equivalent of opening the assembly and pressing Ctrl+Shift+Q, done
            // once at the very end when everything is assembled and settled - the user's own
            // manual fix. Best-effort and heavy on an 1800-component master: if it faults or
            // reports errors, the standard active-config rebuild below runs as a fallback, so
            // this can never cost the run.
            bool allConfigsRebuilt = false;
            try
            {
                LoggerService.Log("SolidWorksGenerationService",
                    "Final pass: force-rebuilding ALL configurations of the master (Ctrl+Shift+Q) so " +
                    "per-configuration features (e.g. the non-standard groove patterns) regenerate. " +
                    "This is heavy on a large master; give it time.");

                allConfigsRebuilt = ActiveModel.Extension.ForceRebuildAll();

                LoggerService.Log("SolidWorksGenerationService",
                    "Force-rebuild ALL configurations of the master returned ok=" + allConfigsRebuilt + ".");

                if (!allConfigsRebuilt)
                    LogRebuildErrors(ActiveModel);
            }
            catch (Exception allEx)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "Force-rebuild-ALL-configurations of the master faulted (" + allEx.Message +
                    "); falling back to the standard active-config rebuild.");
            }

            // Fallback: standard full-tree rebuild of the ACTIVE configuration, only if the
            // all-configurations pass above did not complete cleanly (skipping it when the
            // heavy pass already succeeded avoids a second multi-minute rebuild).
            //
            // On a master of this size ForceRebuild3 can also fault inside SOLIDWORKS itself
            // (RPC_E_SERVERFAULT). That must NOT cost the run: by this point every component
            // is inserted and mated, and the driven variables were applied and verified in
            // phase 3B on their own documents - the rebuild only re-solves what is already
            // correct. Saving an un-rebuilt assembly is recoverable (open it and hit
            // rebuild); losing half an hour of work is not.
            if (!allConfigsRebuilt)
            {
                try
                {
                    bool rebuilt = ActiveModel.ForceRebuild3(false);
                    if (!rebuilt)
                    {
                        LoggerService.Warning("SolidWorksGenerationService",
                            "Master rebuild reported errors - some dependent components/mates may not have updated cleanly.");
                        LogRebuildErrors(ActiveModel);
                    }
                }
                catch (Exception rebuildEx)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        "SOLIDWORKS faulted during the final rebuild (" + rebuildEx.Message +
                        "). Saving the assembly anyway - it is fully built, just not re-solved. " +
                        "Open it and rebuild manually (Ctrl+Shift+Q) to confirm nothing moved.");
                }
            }

            bool saved;

            try
            {
                saved =
                    ActiveModel.Save3(
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        ref errors,
                        ref warnings);
            }
            catch (Exception saveEx)
            {
                // A COM fault here means SOLIDWORKS itself has gone, not that the save
                // was refused - there is nothing left to retry against. Say what that
                // means for the file on disk instead of printing a bare stack trace.
                throw new Exception(
                    "SOLIDWORKS faulted during the final save (" + saveEx.Message + "). " +
                    "The application has stopped responding to the API, so this save did not " +
                    "happen. The assembly on disk is the last CHECKPOINT - everything up to " +
                    "the final module is there, but not the closing rebuild. Open it, rebuild " +
                    "(Ctrl+Q) and check it before use.", saveEx);
            }

            if (!saved)
            {
                LoggerService.Error("SolidWorksGenerationService", new Exception($"Save Failed Errors={errors} Warnings={warnings}"));
                throw new Exception(
                    $"Save Failed\nErrors={errors}\nWarnings={warnings}");
            }
            LoggerService.Log("SolidWorksGenerationService", "Saved active model");
        }

        /// <summary>
        /// Writes the assembly to disk WITHOUT the forced rebuild - a checkpoint, used
        /// between modules so a later crash costs one module instead of the whole run.
        /// Never throws: a failed checkpoint is worth a line in the log, not the end of
        /// a build that is otherwise going fine. Returns false if it did not get written.
        ///
        /// Saving as we go also keeps SOLIDWORKS' memory in check on a 1800-component
        /// master, which is where RPC_E_SERVERFAULT was coming from.
        /// </summary>
        public bool SaveWithoutRebuild(string reason)
        {
            if (ActiveModel == null)
                return false;

            try
            {
                int errors = 0;
                int warnings = 0;

                bool saved =
                    ActiveModel.Save3(
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        ref errors,
                        ref warnings);

                if (!saved)
                {
                    LoggerService.Warning("SolidWorksGenerationService",
                        $"Checkpoint save after {reason} did not take (errors={errors}, " +
                        $"warnings={warnings}). Carrying on.");
                    return false;
                }

                LoggerService.Log("SolidWorksGenerationService", $"Checkpoint saved after {reason}.");
                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Checkpoint save after {reason} threw ({ex.Message}). Carrying on - " +
                    "if SOLIDWORKS has faulted this will not be the last message.");
                return false;
            }
        }
        public void CloseActiveDocument()
        {
            if (ActiveModel == null)
                return;

            try
            {
                string title = ActiveModel.GetTitle();
                _swApp.CloseDoc(title);
                LoggerService.Log("SolidWorksGenerationService", "Closed active document");
            }
            catch (Exception ex)
            {
                // The document may already be gone - e.g. a prior close in the same flow, or a
                // SOLIDWORKS hiccup - so GetTitle()/CloseDoc() throws RPC_E_DISCONNECTED
                // (0x80010108). There is nothing left to close; do NOT let it abort the caller.
                LoggerService.Warning("SolidWorksGenerationService",
                    "CloseActiveDocument: the active document was already disconnected (" +
                    ex.Message + "); clearing references and continuing.");
            }
            finally
            {
                // Always drop our references so the next open starts clean.
                ActiveModel = null;
                ActiveAssembly = null;
            }
        }
        /// <summary>
        /// Closes EVERY document open in the SolidWorks session (discarding unsaved
        /// changes) but leaves the application running. Use this between change-part
        /// builds so a component the previous build loaded cannot be silently re-used
        /// for the next one: Pack and Go copies keep the SAME internal document name
        /// (only the file name changes), so if e.g. "SW BACK GUIDE" from the 2 ml copy
        /// is still in memory, SOLIDWORKS resolves the 10 ml assembly's reference to
        /// that stale, already-modified part instead of the fresh 10 ml file on disk -
        /// which shows up as a rebuild error on whichever vial is built second.
        /// </summary>
        public void CloseAllOpenDocuments()
        {
            if (_swApp == null) return;

            try
            {
                _swApp.CloseAllDocuments(true);
                ActiveModel = null;
                ActiveAssembly = null;
                LoggerService.Log("SolidWorksGenerationService",
                    "Closed all open documents (fresh session for next change part).");
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    "CloseAllOpenDocuments failed (continuing): " + ex.Message);
            }
        }
        public void ShowAssemblyInformation()
        {
            if (ActiveAssembly == null)
            {
                LoggerService.Warning("SolidWorksGenerationService", "ShowAssemblyInformation called when assembly not loaded");
                return;
            }

            object[] comps = (object[])ActiveAssembly.GetComponents(false);

            LoggerService.Log("SolidWorksGenerationService", "Total components: " + comps.Length);
        }
        public void CloseWithoutSave()
        {
            if (ActiveModel == null)
                return;

            _swApp.CloseDoc(
                ActiveModel.GetTitle());

            ActiveModel = null;
            ActiveAssembly = null;
            LoggerService.Log("SolidWorksGenerationService", "Closed without save");
        }
        public void CloseSolidWorks()
        {
            if (_swApp == null) return;

            try
            {
                LoggerService.Log("SolidWorksGenerationService", "Closing open documents...");
                // Closes all documents and discards unsaved changes to prevent prompt hangs
                _swApp.CloseAllDocuments(true);

                // ExitApp() is ignored while any COM reference into SolidWorks is still
                // outstanding, so drop ours before asking the process to terminate.
                ActiveModel = null;
                ActiveAssembly = null;

                LoggerService.Log("SolidWorksGenerationService", "Exiting SolidWorks application...");
                // Signals the application to shut down
                _swApp.ExitApp();
            }
            catch (Exception ex)
            {
                LoggerService.Log("SolidWorksGenerationService", $"Error during shutdown: {ex.Message}");
            }
            finally
            {
                Marshal.FinalReleaseComObject(_swApp);
                _swApp = null;

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                // ExitApp() often does NOT actually terminate SLDWORKS.exe (it hangs on the
                // hidden session or a lingering COM handle), so the old instance stays alive and a
                // new one is launched on the next Generate. Force-terminate OUR process by its PID
                // if it is still running - only ever the process THIS service started, never the
                // user's own SOLIDWORKS.
                KillOurSolidWorksProcess();

                LoggerService.Log("SolidWorksGenerationService", "SolidWorks cleanup complete.");
            }
        }

        /// <summary>
        /// Force-kills the SOLIDWORKS process this service launched (by the PID captured at start)
        /// if it is still alive after ExitApp(). Only our own process - never a foreign/user one.
        /// </summary>
        private void KillOurSolidWorksProcess()
        {
            if (_ourSwPid <= 0)
                return;

            // Give ExitApp a brief moment to shut down cleanly first.
            System.Threading.Thread.Sleep(2000);

            try
            {
                Process p = Process.GetProcessById(_ourSwPid);
                if (p != null && !p.HasExited && string.Equals(p.ProcessName, "SLDWORKS",
                        StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill();
                    p.WaitForExit(10000);
                    LoggerService.Log("SolidWorksGenerationService",
                        $"Force-terminated leftover SOLIDWORKS process (PID {_ourSwPid}) that ExitApp did not close.");
                }
                p?.Dispose();
            }
            catch (ArgumentException)
            {
                // No process with that PID - it already exited. Good.
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SolidWorksGenerationService",
                    $"Could not force-terminate SOLIDWORKS PID {_ourSwPid}: {ex.Message}");
            }
            finally
            {
                _ourSwPid = 0;
            }
        }

        /// <summary>
        /// Blocks until no other process holds <paramref name="path"/> open.
        /// PDM parses the file during check-in and reports 0x80040229
        /// ("file format is not recognized") if SOLIDWORKS still owns it.
        /// </summary>
        public static bool WaitForExclusiveAccess(string path, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;

            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        LoggerService.Log("SolidWorksGenerationService", "Exclusive access acquired: " + path);
                        return true;
                    }
                }
                catch (IOException)
                {
                    Thread.Sleep(250);
                }
            }

            LoggerService.Warning("SolidWorksGenerationService", "Timed out waiting for exclusive access: " + path);
            return false;
        }

    }
}