using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace LAFConfigurator.Services
{
    public class GenerationService
    {
        /// <summary>
        /// SolidWorks custom property that carries a generated file's own number. Every file
        /// this run creates - a non-standard change part and its inner parts, a ceiling-height
        /// variant and every assembly level above it - is stamped with the number it was saved
        /// as, whether that number came from the PDM vault or the offline series.
        ///
        /// Spelled exactly as the templates spell it: "PartNo", NO trailing dot. A mismatch
        /// writes a second property beside the real one and leaves the template's own field
        /// empty, which looks exactly like nothing happened.
        /// </summary>
        private const string PartNumberProperty = "PartNo";

        private readonly IPdmService _pdmService = PdmServiceFactory.Create();

        private readonly SolidWorksGenerationService _solidWorksService =
            new SolidWorksGenerationService();

        private MateService _mateService;

        private ComponentService _componentService;

        private void LoginToPdm(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Attempting to login to PDM");

                if (!_pdmService.Login(context.Settings))
                {
                    var ex = new Exception("Unable to login to PDM.");
                    LoggerService.Error("GenerationService", ex);
                    throw ex;
                }

                context.VaultName = _pdmService.VaultName;

                LoggerService.Log("GenerationService", "Logged into PDM. Vault=" + context.VaultName);

                // List the vault's serial-number schemes once, so a wrong scheme name in
                // Settings.json (PartNumbering) is obvious from the log.
                _pdmService.LogAvailableSerialSchemes();
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        private void CreateCustomerFolder(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Creating customer folder for assembly " + context.AssemblyNumber);

                LoggerService.Log("GenerationService",
                    "Output ROOT folder (operator's picked folder, else settings.json 'OutputFolder'): " +
                    (string.IsNullOrWhiteSpace(context.Settings?.OutputFolder) ? "(NOT SET)" : context.Settings.OutputFolder));

                string woFolderName = SanitizeFolderName(context.Configuration?.WorkOrderNumber);
                LoggerService.Log("GenerationService",
                    "Work-Order run folder (all this run's files go here): " +
                    (string.IsNullOrWhiteSpace(woFolderName)
                        ? "(Work Order blank -> falling back to assembly number '" + context.AssemblyNumber + "')"
                        : woFolderName));

                context.CustomerFolder =
                    _pdmService.CreateCustomerFolder(
                        context.Settings,
                        context.AssemblyNumber);

                LoggerService.Log("GenerationService", "Customer folder created: " + context.CustomerFolder);
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        /// <summary>
        /// PDM is enabled unless Settings.json sets "UsePdm": false.
        /// Absent key = enabled, so the PDM machine needs no change.
        /// </summary>
        private static bool PdmEnabled(GenerationContext context)
        {
#if PDM
            // PDM compiled in: honour the runtime switch (absent/true = on).
            return context.Settings?.PDM?.UsePdm != false;
#else
            // PDM not compiled in this build: always offline.
            return false;
#endif
        }

        // The vault/library root (configurator.json StandardRoot), cached for the run. Used to
        // repoint any out-of-vault (e.g. D:) change-part reference to the same file in the vault.
        private string _vaultRootCache;

        private string VaultRoot()
        {
            if (_vaultRootCache == null)
            {
                try { _vaultRootCache = new Configurator.ConfiguratorConfigLoader().Load().StandardRoot ?? string.Empty; }
                catch { _vaultRootCache = string.Empty; }
            }
            return _vaultRootCache;
        }

        /// <summary>
        /// After a change-part Pack and Go, repoint any reference still pointing OUTSIDE the vault
        /// (a bought-out / rename-skip part left on, e.g., D:) to the same file in the vault, so the
        /// checked-in change part is C:-only. No-op offline (only meaningful against the PDM vault).
        /// </summary>
        /// <summary>Repoint on unless PDM is off or Settings.json sets PDM.RepointToVault=false
        /// (set false once the source CADs no longer reference D:, to skip the slow ReplaceComponents).</summary>
        private bool RepointEnabled(GenerationContext context)
        {
            return PdmEnabled(context) && context.Settings?.PDM?.RepointToVault != false;
        }

        /// <summary>The master repoint is the slow one (ReplaceComponents over every out-of-vault
        /// reference on the 1700+ component master, ~30 min). It runs only when the general repoint
        /// is on AND PDM.RepointMasterToVault is not explicitly false - set that false once the
        /// master template references only the C: vault, to drop the master pass while keeping the
        /// cheap change-part repoint as a safety net.</summary>
        private bool RepointMasterEnabled(GenerationContext context)
        {
            return RepointEnabled(context) && context.Settings?.PDM?.RepointMasterToVault != false;
        }

        private void RepointChangePartIntoVault(GenerationContext context, string packedTopPath)
        {
            if (!RepointEnabled(context) || string.IsNullOrWhiteSpace(packedTopPath))
                return;

            string vaultViewRoot = _pdmService.VaultRootPath;   // e.g. C:\NKP - library AND output are under it
            string libraryRoot = VaultRoot();                   // StandardRoot - where replacements are searched
            if (string.IsNullOrWhiteSpace(vaultViewRoot))
                return;

            _solidWorksService.RepointPackedCopyIntoVault(packedTopPath, vaultViewRoot, libraryRoot);
        }

        /// <summary>
        /// Repoints any out-of-vault (e.g. D:) reference on the ALREADY-OPEN master assembly to
        /// its vault-library twin, before the master is saved and checked in. The master carries
        /// references from its template; if any point at a D: library, check-in fails just as the
        /// change parts did. No-op offline.
        /// </summary>
        private void RepointMasterIntoVault(GenerationContext context)
        {
            if (!RepointMasterEnabled(context))
            {
                // Only worth a line when the general repoint is on but the master lever turned it
                // off (the deliberate speedup); stay quiet when PDM/repoint is simply off.
                if (RepointEnabled(context))
                    LoggerService.Log("GenerationService",
                        "Master vault repoint skipped (PDM.RepointMasterToVault=false): the master template " +
                        "is expected to reference only the C: vault.");
                return;
            }

            string vaultViewRoot = _pdmService.VaultRootPath;
            string libraryRoot = VaultRoot();
            if (string.IsNullOrWhiteSpace(vaultViewRoot))
                return;

            _solidWorksService.RepointActiveAssemblyIntoVault(vaultViewRoot, libraryRoot);
        }

        private void GenerateAssemblyNumber(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Generating assembly number");

                if (string.Equals(context.Configuration?.Model, "VLAF", StringComparison.OrdinalIgnoreCase))
                {
                    if (PdmEnabled(context))
                        throw new InvalidOperationException("VLAF demonstration requires PDM disabled.");
                    var register = new LafNumberRegister(context.Settings.NumberingRegisterExcel);
                    context.AssemblyNumber = register.Reserve(true, 1, 4, context.Configuration.WorkOrderNumber);
                }
                else if (PdmEnabled(context))
                {
                    // The top machine assembly is itself a generated custom variant, so it uses
                    // the same composed number as the change parts (assembly serial scheme).
                    context.AssemblyNumber = ComposeGeneratedNumber(context, isAssembly: true, "DBG");
                }
                else
                {
                    // Offline debug: no vault serial generator available.
                    context.AssemblyNumber = "DBG" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    LoggerService.Warning("GenerationService",
                        "PDM disabled; using local assembly number " + context.AssemblyNumber);
                }

                LoggerService.Log("GenerationService", "Generated assembly number: " + context.AssemblyNumber);

                if (string.IsNullOrWhiteSpace(context.AssemblyNumber))
                {
                    var ex = new Exception("Unable to generate assembly number.");
                    LoggerService.Error("GenerationService", ex);
                    throw ex;
                }
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        /// <summary>
        /// Adds a file to the vault and puts SOLIDWORKS back into the state settings.json asked
        /// for (hidden, by default).
        ///
        /// The PDM add-in RAISES the SOLIDWORKS window every time it touches a file, and a run
        /// that builds six change parts touches dozens - which is why the window kept appearing
        /// mid-run even with ShowSolidWorks=false. Re-asserting it here keeps the run batch.
        /// </summary>
        private void AddToVaultAndReHide(string path)
        {
            _pdmService.AssertAddedToVault(path);
            _solidWorksService.ApplyVisibility();
        }

        private void StartSolidWorks(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Starting SolidWorks");

                // Run SOLIDWORKS hidden unless settings.json asks to show it.
                _solidWorksService.ShowSolidWorks = context.Settings?.ShowSolidWorks ?? false;

                // Load the PDM add-in only when PDM is in use AND Settings.json opts in
                // (PDM.LoadAddIn = true). Default OFF: the add-in raises modal "not checked
                // out" / "add to vault" dialogs on the driven-variant / change-part SaveAs that
                // hang an unattended run. Numbers still come from PDM (GenerateSerNo needs no add-in).
                _solidWorksService.LoadPdmAddIn =
                    PdmEnabled(context) && (context.Settings?.PDM?.LoadAddIn == true);

                bool started = _solidWorksService.StartSolidWorks();

                if (!started)
                {
                    var ex = new Exception("Unable to start SolidWorks.");
                    LoggerService.Error("GenerationService", ex);
                    throw ex;
                }

                _mateService = new MateService(_solidWorksService.Application);

                _componentService = new ComponentService(_solidWorksService.Application);

                // Fresh session: reset the change-part-since-restart counter.
                _changePartsSinceSwRestart = 0;

                LoggerService.Log("GenerationService", "SolidWorks started");
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        /// <summary>
        /// Closes the current SOLIDWORKS and starts a FRESH one before the master build. The
        /// change-part phase (especially with many vials - e.g. 20 std + 20 non-standard) leaves
        /// a large session; loading the heavy master on top of it crashes SOLIDWORKS (RPC
        /// 0x800706BE / 0x800706BA). Every change part is already saved to disk and the master
        /// mounts them from there, so a clean restart here is safe and re-creates the mate /
        /// component services on the new instance.
        /// </summary>
        private void RestartSolidWorksForMaster(GenerationContext context)
        {
            LoggerService.Log("GenerationService",
                "Restarting SOLIDWORKS with a FRESH process before the master build (the change-part " +
                "phase leaves a heavy session that can crash when the big master loads). Change parts " +
                "are on disk; the master mounts them from there.");

            try
            {
                _solidWorksService.CloseSolidWorks();
            }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Restart: closing the old SOLIDWORKS threw (" + ex.Message + "); starting fresh anyway.");
            }

            StartSolidWorks(context);   // fresh instance + re-creates _mateService / _componentService
        }

        // How many change parts have been built since the last SOLIDWORKS restart in Phase 3b.
        private int _changePartsSinceSwRestart;

        /// <summary>
        /// Call after each change part is built in Phase 3b. Every N parts (Settings.json
        /// ChangePartsPerSolidWorksRestart, default 6) it restarts SOLIDWORKS with a fresh process
        /// so the session never grows large enough to crash mid-phase on a big (e.g. 20-vial) run
        /// - the scale crash (RPC 0x800706BE / 0x800706BA). Each change part is already saved and
        /// closed before this runs, so the restart is safe; the next part starts from a Pack-and-Go.
        /// No-op when the run is small enough not to reach N.
        /// </summary>
        private void MaybeRestartSolidWorksDuringChangeParts(GenerationContext context)
        {
            int n = context.Settings?.ChangePartsPerSolidWorksRestart ?? 0;
            if (n <= 0)
                n = 6;   // default cadence

            _changePartsSinceSwRestart++;
            if (_changePartsSinceSwRestart < n)
                return;

            _changePartsSinceSwRestart = 0;

            LoggerService.Log("GenerationService",
                $"Periodic SOLIDWORKS restart after {n} change part(s) (prevents the large-run scale " +
                "crash; parts are saved to disk, so this is safe).");

            try { _solidWorksService.CloseSolidWorks(); }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Periodic restart: closing the old SOLIDWORKS threw (" + ex.Message + "); starting fresh anyway.");
            }

            StartSolidWorks(context);   // fresh instance + re-creates _mateService / _componentService
        }


        private void OpenAssembly(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Opening working assembly: " + context.WorkingAssemblyPath);

                bool opened = _solidWorksService.OpenAssembly(context.WorkingAssemblyPath);

                context.ActiveModel = _solidWorksService.ActiveModel;
                context.ActiveAssembly = _solidWorksService.ActiveAssembly;

                if (!opened)
                {
                    var ex = new Exception("Unable to open assembly.");
                    LoggerService.Error("GenerationService", ex);
                    throw ex;
                }

                LoggerService.Log("GenerationService", "Working assembly opened");
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        /// <summary>
        /// Logs a boxed header at the very start of a run: the model, direction and mode the
        /// operator chose, and the exact master assembly, configurator workbook and output
        /// folder this run resolves to (including any per-model variant such as 400H). One
        /// glance tells you what a run was built from.
        /// </summary>
        private void LogRunHeader(GenerationContext context)
        {
            string bar = new string('#', 63);

            string model = NullIfBlank(context.Configuration?.Model) ?? "(none)";
            string dir = NullIfBlank(context.Configuration?.ProductionDirection) ?? "(none)";
            string mode = context.GenerationType.ToString();
            string master = NullIfBlank(SourceAssemblyFor(context)) ?? "(not set)";
            string excel = NullIfBlank(ConfiguratorExcelFor(context)) ?? "(not set)";
            string output = NullIfBlank(context.Settings?.OutputFolder) ?? "(not set)";

            LoggerService.Log("GenerationService", bar);
            LoggerService.Log("GenerationService", bar);
            LoggerService.Log("GenerationService", "   RUN CONFIGURATION");
            LoggerService.Log("GenerationService", $"     Model            : {model}");
            LoggerService.Log("GenerationService", $"     Direction        : {dir}");
            LoggerService.Log("GenerationService", $"     Generation mode  : {mode}");
            LoggerService.Log("GenerationService", $"     Master assembly  : {master}");
            LoggerService.Log("GenerationService", $"     Excel workbook   : {excel}");
            LoggerService.Log("GenerationService", $"     Output folder    : {output}");
            LoggerService.Log("GenerationService", bar);
            LoggerService.Log("GenerationService", bar);
        }

        private static string NullIfBlank(string s)
        {
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }

        /// <summary>
        /// The master TEMPLATE assembly for this run's production direction: the RH-to-LH path
        /// from settings.json when building "RH to LH" (and it is set), otherwise the default
        /// SourceAssemblyPath (LH to RH).
        /// </summary>
        private static string SourceAssemblyFor(GenerationContext context)
        {
            var s = context.Settings;

            // A per-model variant (e.g. 400H) wins over the default direction fields (250H).
            MachineVariant variant = MatchVariant(context);
            if (variant != null && !string.IsNullOrWhiteSpace(variant.SourceAssemblyPath))
                return variant.SourceAssemblyPath;

            bool rhToLh = string.Equals(
                (context.Configuration?.ProductionDirection ?? string.Empty).Trim(),
                "RH to LH", StringComparison.OrdinalIgnoreCase);

            if (rhToLh && !string.IsNullOrWhiteSpace(s.SourceAssemblyPathRHtoLH))
                return s.SourceAssemblyPathRHtoLH;

            return s.SourceAssemblyPath;
        }

        /// <summary>
        /// The model-specific machine variant matching this run, or null. Matches on Model; a
        /// variant that also pins ProductionDirection must match it and WINS over a
        /// direction-agnostic (blank-direction) variant for the same model.
        /// </summary>
        private static MachineVariant MatchVariant(GenerationContext context)
        {
            var s = context.Settings;
            if (s?.MachineVariants == null || s.MachineVariants.Count == 0)
                return null;

            string model = (context.Configuration?.Model ?? string.Empty).Trim();
            if (model.Length == 0)
                return null;

            string dir = (context.Configuration?.ProductionDirection ?? string.Empty).Trim();

            MachineVariant dirless = null;
            foreach (MachineVariant v in s.MachineVariants)
            {
                if (v == null ||
                    !string.Equals((v.Model ?? string.Empty).Trim(), model, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrWhiteSpace(v.ProductionDirection))
                {
                    if (dirless == null)
                        dirless = v;   // model matches, direction unspecified: fallback
                    continue;
                }

                if (string.Equals(v.ProductionDirection.Trim(), dir, StringComparison.OrdinalIgnoreCase))
                    return v;          // model + direction: best match
            }

            return dirless;
        }

        /// <summary>
        /// The configurator workbook for this run's production direction: the RH-to-LH workbook
        /// from settings.json when building "RH to LH" (and it is set), otherwise the default
        /// ConfiguratorExcel (LH to RH).
        /// </summary>
        private static string ConfiguratorExcelFor(GenerationContext context)
        {
            var s = context.Settings;
            if (s == null)
                return null;

            // A per-model variant (e.g. 400H) wins over the default direction fields (250H).
            MachineVariant variant = MatchVariant(context);
            if (variant != null && !string.IsNullOrWhiteSpace(variant.ConfiguratorExcel))
                return variant.ConfiguratorExcel;

            bool rhToLh = string.Equals(
                (context.Configuration?.ProductionDirection ?? string.Empty).Trim(),
                "RH to LH", StringComparison.OrdinalIgnoreCase);

            if (rhToLh && !string.IsNullOrWhiteSpace(s.ConfiguratorExcelRHtoLH))
                return s.ConfiguratorExcelRHtoLH;

            return s.ConfiguratorExcel;
        }

        private void OpenMasterAssembly(GenerationContext context)
        {
            try
            {
                context.TemplateAssemblyPath = SourceAssemblyFor(context);

                string dir = (context.Configuration?.ProductionDirection ?? "LH to RH").Trim();
                string model = (context.Configuration?.Model ?? string.Empty).Trim();
                MachineVariant variant = MatchVariant(context);

                string source;
                if (variant != null && string.Equals(context.TemplateAssemblyPath, variant.SourceAssemblyPath,
                        StringComparison.OrdinalIgnoreCase))
                    source = $"MachineVariants[Model={model}]";
                else if (!string.Equals(context.TemplateAssemblyPath, context.Settings?.SourceAssemblyPath,
                             StringComparison.OrdinalIgnoreCase))
                    source = "SourceAssemblyPathRHtoLH";
                else
                    source = "SourceAssemblyPath";

                LoggerService.Log("GenerationService",
                    $"Model '{model}', direction '{dir}' -> master template ({source}): " +
                    context.TemplateAssemblyPath);

                LoggerService.Log("GenerationService", "Opening template assembly: " + context.TemplateAssemblyPath);

                bool opened = _solidWorksService.OpenAssembly(context.TemplateAssemblyPath);

                //_solidWorksService.DumpFeatures(context.ActiveModel);

                if (!opened)
                {
                    var ex = new Exception("Unable to open template assembly.");
                    LoggerService.Error("GenerationService", ex);
                    throw ex;
                }

                context.ActiveAssembly = _solidWorksService.ActiveAssembly;
                context.ActiveModel = _solidWorksService.ActiveModel;

                LoggerService.Log("GenerationService", "Template assembly opened");
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        private void SaveAsNewAssembly(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Saving new assembly as " + context.AssemblyNumber);

                // Each generated assembly gets its own folder, named after its number:
                //   <OutputFolder>\<AssemblyNumber>\<AssemblyNumber>.sldasm
                //   <OutputFolder>\<AssemblyNumber>\changeparts\...
                context.WorkingAssemblyPath =
                    _solidWorksService.SaveAssemblyAs(AssemblyFolder(context), context.AssemblyNumber);

                LoggerService.Log("GenerationService", "Saved working assembly: " + context.WorkingAssemblyPath);

                // Fails here, loudly, if the PDM add-in never registered the file.
                if (PdmEnabled(context))
                    AddToVaultAndReHide(context.WorkingAssemblyPath);
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        private void EnsureCheckedOut(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Ensuring checked out: " + context.WorkingAssemblyPath);

                bool result = _pdmService.EnsureCheckedOut(context.WorkingAssemblyPath);

                LoggerService.Log("GenerationService", "EnsureCheckedOut result: " + result);
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        private void ReopenWorkingAssembly(GenerationContext context)
        {
            _solidWorksService.CloseActiveDocument();

            bool opened =
                _solidWorksService.OpenAssembly(
                    context.WorkingAssemblyPath);

            if (!opened)
                throw new Exception("Unable to reopen new assembly.");

            context.ActiveAssembly =
                _solidWorksService.ActiveAssembly;

            context.ActiveModel =
                _solidWorksService.ActiveModel;

            //object[] comps = (object[])context.ActiveAssembly.GetComponents(false);

            //MessageBox.Show(
            //    $"Total Components : {comps.Length}");

        }

        private void SaveAssembly(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Saving assembly");
                _solidWorksService.Save();

                LoggerService.Log("GenerationService", "Assembly saved");
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }
        }

        private void InsertInfeedAssembly(GenerationContext context)
        {
            try
            {
                LoggerService.Log("GenerationService", "Inserting infeed assembly for mechanism: " + context.Configuration.InfeedMechanism);



                if (context.Configuration.InfeedMechanism == "Turntable")
                {
                    context.InfeedAssemblyPath =
                        context.Settings.TurntableAssemblyPath;

                    context.InfeedCoordinateSystem =
                        "MRC-TT";
                }
                else
                {
                    context.InfeedAssemblyPath =
                        context.Settings.ConveyorAssemblyPath;

                    context.InfeedCoordinateSystem =
                        "MRC-CON";
                }

                //-------------------------------------------------------
                // Parent coordinate system
                //-------------------------------------------------------

                context.ParentCoordinateSystem =
                    "MRC-MEA";

                //-------------------------------------------------------

                context.InfeedAssembly =
                    _solidWorksService.InsertAssembly(
                        context.InfeedAssemblyPath);

                if (context.InfeedAssembly == null)
                {
                    var ex = new Exception("Failed to insert infeed assembly.");
                    LoggerService.Error("GenerationService", ex);
                    throw ex;
                }

                LoggerService.Log("GenerationService", "Inserted infeed assembly: " + context.InfeedAssemblyPath);
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
                throw;
            }

        }

        private void MateInfeedAssembly(GenerationContext context)
        {
            try
            {
                LoggerService.Log(
                    "GenerationService",
                    "Creating Infeed Mate");

                _mateService.CreateCoordinateSystemMate(
                            context.ActiveAssembly,
                            context.InfeedAssembly,
                            context.ParentCoordinateSystem,
                            context.InfeedCoordinateSystem);

                LoggerService.Log(
                    "GenerationService",
                    "Infeed Mate Created");
            }
            catch (Exception ex)
            {
                LoggerService.Error(
                    "GenerationService",
                    ex);

                throw;
            }
        }
        private void FloatInfeedAssembly(GenerationContext context)
        {
            try
            {
                LoggerService.Log(
                    "GenerationService",
                    "Floating Infeed Assembly");

                _componentService.FloatComponent(
                    context.ActiveAssembly,
                    context.InfeedAssembly);

                LoggerService.Log(
                    "GenerationService",
                    "Infeed Assembly Floated");
            }
            catch (Exception ex)
            {
                LoggerService.Error(
                    "GenerationService",
                    ex);

                throw;
            }
        }

        /// <summary>
        /// SOLIDWORKS is an out-of-process COM server: ExitApp() is a no-op while any
        /// RCW into it survives. GenerationContext holds the same ModelDoc2/AssemblyDoc
        /// pointers that CloseActiveDocument nulls on the service, so they must be
        /// dropped here or the process stays alive holding the assembly open.
        /// </summary>
        private void ReleaseSolidWorksReferences(GenerationContext context)
        {
            if (context.InfeedAssembly != null)
            {
                Marshal.ReleaseComObject(context.InfeedAssembly);
                context.InfeedAssembly = null;
            }

            context.ActiveAssembly = null;
            context.ActiveModel = null;
            context.SolidWorks = null;

            _mateService = null;
            _componentService = null;

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            LoggerService.Log("GenerationService", "Released SOLIDWORKS COM references");
        }

        private void CheckIn(GenerationContext context)
        {
            try
            {
                LoggerService.Log(
                    "GenerationService",
                    "Checking in assembly");



                _pdmService.CheckIn(
                    context.WorkingAssemblyPath,
                    "Generated by INN Configurator");

                LoggerService.Log(
                    "GenerationService",
                    "Assembly checked in successfully");
            }
            catch (Exception ex)
            {
                LoggerService.Error(
                    "GenerationService",
                    ex);

                throw;
            }
        }

        /// <summary>
        /// Adds EVERY file this run generated - the master AND its generated dependencies (the
        /// ceiling-height driven variant, change parts, their components and drawings) - to the
        /// vault and checks them in, all through the EPDM API (no SolidWorks add-in, no data-card
        /// dialog). Dependencies go in BEFORE the assemblies that reference them (parts first,
        /// deepest folders first) and the master LAST, so each assembly's check-in reference tree
        /// finds its children already in the vault. Vault-LIBRARY parts the files reference are
        /// already checked in and are left alone. Replaces the old single-master CheckIn, which
        /// failed at AddSelection because the referenced generated files were not cleanly in the
        /// vault (see the NKPPDMDemo branch: add-in off + API BatchAdd is the dialog-free path).
        /// </summary>
        private void AddRunOutputToVaultAndCheckIn(GenerationContext context)
        {
            string masterPath = context.WorkingAssemblyPath;
            AddTreeToVaultAndCheckIn(Path.GetDirectoryName(masterPath), masterPath);
        }

        /// <summary>
        /// Adds every generated SolidWorks document under <paramref name="root"/> to the vault and
        /// checks it in, via the EPDM API, dependencies BEFORE the assemblies that reference them
        /// (parts -> sub-assemblies -> drawings), and <paramref name="masterPath"/> LAST when given.
        /// A failure on the master (the gate) fails the run; any other file's failure is logged and
        /// the rest continue. Shared by the machine run (master = the top assembly) and the
        /// 'Only change parts' run (masterPath = null: every change-part top is independent).
        /// </summary>
        private void AddTreeToVaultAndCheckIn(string root, string masterPath)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                // Nothing organised on disk; fall back to just the master if there is one.
                if (!string.IsNullOrWhiteSpace(masterPath))
                    _pdmService.AddFileToVault(masterPath, "Generated by INN Configurator");
                return;
            }

            List<string> ordered = Directory
                .GetFiles(root, "*.*", SearchOption.AllDirectories)
                .Where(f =>
                {
                    string e = (Path.GetExtension(f) ?? string.Empty).ToLowerInvariant();
                    return e == ".sldprt" || e == ".sldasm" || e == ".slddrw";
                })
                // Parts (rank 1) -> sub-assemblies (2) -> drawings (3) -> master (4), and within
                // each rank the deeper folders first, so children precede their parents.
                .OrderBy(f => RankForVaultAdd(f, masterPath))
                .ThenByDescending(f => (f ?? string.Empty).Count(c => c == Path.DirectorySeparatorChar))
                .ToList();

            // Remove SolidWorks' stale "~$" owner files so PDM does not think a file is still open.
            foreach (string f in ordered)
                SolidWorksGenerationService.DeleteStaleOwnerFile(f);

            LoggerService.Log("GenerationService",
                $"Adding {ordered.Count} generated file(s) under '{root}' to the vault in a single batch.");

            // One batch ADD + one batch CHECK-IN for the whole set (instead of per-file), so PDM
            // builds the reference tree once. A failure throws and fails the run.
            _pdmService.AddFilesToVaultBatch(ordered, "Generated by INN Configurator");

            LoggerService.Success("GenerationService", "Output added to the vault and checked in: " + root);
        }

        /// <summary>
        /// Adds the run's NON-CAD deliverables that sit beside the machine - the configuration
        /// JSON, the Work Order Summary PDF, the BOM workbook, and this run's .log - to the vault
        /// via the EPDM API, and checks them in. Best-effort per file: a deliverable that will not
        /// add is logged and the rest continue. No-op offline. The central Work Order Database
        /// workbook is NOT added (it lives at a fixed path outside the output folder).
        /// </summary>
        private void AddDeliverablesToVault(GenerationContext context)
        {
            if (!PdmEnabled(context))
                return;

            string folder = AssemblyFolder(context);
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return;

            var wanted = new[] { ".json", ".pdf", ".log", ".xlsx" };
            List<string> files = Directory
                .GetFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(f => wanted.Contains((Path.GetExtension(f) ?? string.Empty).ToLowerInvariant()))
                .ToList();

            if (files.Count == 0)
                return;

            LoggerService.Log("GenerationService",
                $"Adding {files.Count} work-order deliverable(s) (JSON / summary / BOM / log) to the vault in a single batch.");

            // Best-effort: deliverables are not worth failing a finished, checked-in build over.
            try
            {
                _pdmService.AddFilesToVaultBatch(files, "Work order deliverable generated by INN Configurator");
            }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Could not add one or more work-order deliverables to the vault (continuing): " + ex.Message);
            }
        }

        /// <summary>Add order rank: parts=1, sub-assemblies=2, drawings=3, the master=4 (last).</summary>
        private static int RankForVaultAdd(string path, string masterPath)
        {
            if (string.Equals(path, masterPath, StringComparison.OrdinalIgnoreCase))
                return 4;

            string e = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
            if (e == ".slddrw") return 3;
            if (e == ".sldasm") return 2;
            return 1;   // .sldprt
        }

        /// <summary>
        /// 'Only change parts' mode: there is no master assembly to check in, so check in the
        /// change-part TOP documents (the size-tagged "_std" / "_nonstd" assemblies/parts) - the
        /// vault carries their inner components in as dependencies. Best-effort per file so one
        /// bad check-in does not abort the rest. The parts were already added to the vault when
        /// they were built (AssertAddedToVault); this commits them.
        /// </summary>
        private void CheckInChangeParts(GenerationContext context)
        {
            string root = ChangePartsFolder(context);
            if (!Directory.Exists(root))
            {
                LoggerService.Warning("GenerationService",
                    "Only change parts: no 'changeparts' folder found to check in: " + root);
                return;
            }

            // Add-in-off, API-only path (same as the machine run): add EVERY change-part file to
            // the vault - components first, then the _std/_nonstd assemblies - and check in. The old
            // path called CheckIn only, which needed the add-in to have added the files first; with
            // the add-in off they are private on disk, so they must be ADDED via the API here.
            AddTreeToVaultAndCheckIn(root, null);
        }


        /// <summary>
        /// Stops the run with a clear message if the configurator workbook is currently
        /// open in Excel. Reading an open workbook can return stale or locked data, so we
        /// ask the user to close it and run again.
        /// </summary>
        private void NotifyIfExcelOpen(GenerationContext context)
        {
            string excel = ConfiguratorExcelFor(context);

            if (string.IsNullOrWhiteSpace(excel) || !System.IO.File.Exists(excel))
                return;

            if (IsFileLocked(excel))
            {
                LoggerService.Warning("GenerationService",
                    "Configurator Excel is open/locked: " + excel);

                throw new Exception(
                    "The configurator Excel file is currently OPEN:\n\n" + excel +
                    "\n\nPlease CLOSE it in Excel, then run the generation again.");
            }

            LoggerService.Log("GenerationService",
                "Configurator Excel is available (not open): " + excel);
        }

        /// <summary>True if another process (e.g. Excel) has the file open.</summary>
        private static bool IsFileLocked(string path)
        {
            try
            {
                using (new System.IO.FileStream(
                    path,
                    System.IO.FileMode.Open,
                    System.IO.FileAccess.Read,
                    System.IO.FileShare.None))
                {
                    return false;
                }
            }
            catch (System.IO.IOException)
            {
                return true;
            }
        }

        /// <summary>
        /// Says WHICH BUILD is running - the exe's path and its build time. Several
        /// test runs have been spent analysing logs produced by a stale binary; this
        /// line makes that visible in one glance instead of by inference.
        /// </summary>
        private static void LogBuildStamp()
        {
            try
            {
                var asm = System.Reflection.Assembly.GetExecutingAssembly();
                var info = new FileInfo(asm.Location);

                LoggerService.Section("GenerationService",
                    $"BUILD {info.LastWriteTime:yyyy-MM-dd HH:mm:ss}",
                    info.FullName);
            }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Could not read the build stamp: " + ex.Message);
            }
        }

        /// <summary>
        /// States plainly which workbook this run is reading, with its timestamp and
        /// size, then lists the sheets in it. Without this it is easy to spend a run
        /// wondering why a newly added sheet is "missing" when an older copy of the
        /// file was actually loaded. Guarded: never blocks the run.
        /// </summary>
        private static void LogExcelSource(string excel)
        {
            try
            {
                var info = new System.IO.FileInfo(excel);

                LoggerService.Log("GenerationService",
                    "EXCEL SOURCE: " + info.FullName);
                LoggerService.Log("GenerationService",
                    $"EXCEL last modified {info.LastWriteTime:yyyy-MM-dd HH:mm:ss}, {info.Length / 1024.0:F1} KB");

                using (var wb = new ClosedXML.Excel.XLWorkbook(excel))
                {
                    var names = wb.Worksheets.Select(w => w.Name).ToList();

                    LoggerService.Log("GenerationService",
                        $"EXCEL sheets ({names.Count}): " + string.Join(" | ", names));
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Could not report the Excel source: " + ex.Message);
            }
        }

        /// <summary>
        /// Reads Excel + configurator.json and logs exactly what would be inserted and
        /// mated. Pure dry run: no SolidWorks, no PDM. Wrapped so a planning error never
        /// stops a real generation run.
        /// </summary>
        private void BuildModulePlan(GenerationContext context)
        {
            try
            {
                string excel = ConfiguratorExcelFor(context);

                if (string.IsNullOrWhiteSpace(excel))
                {
                    LoggerService.Warning("GenerationService",
                        "ConfiguratorExcel not set in Settings.json; skipping module plan.");
                    return;
                }

                string planDir = (context.Configuration?.ProductionDirection ?? "LH to RH").Trim();
                bool planRh = !string.Equals(excel, context.Settings?.ConfiguratorExcel, StringComparison.OrdinalIgnoreCase);
                LoggerService.Log("GenerationService",
                    $"Production direction '{planDir}' -> configurator workbook " +
                    $"({(planRh ? "ConfiguratorExcelRHtoLH" : "ConfiguratorExcel")}): {excel}");

                if (!System.IO.File.Exists(excel))
                {
                    LoggerService.Warning("GenerationService",
                        "ConfiguratorExcel file not found: " + excel);
                    return;
                }

                LogExcelSource(excel);

                context.ModulePlans =
                    new Configurator.GenerationPlanner()
                        .BuildPlan(context.Configuration, excel);
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
            }
        }

        /// <summary>
        /// Runs the data-driven module engine against the open working assembly:
        /// inserts and mates every module from the plan built during BuildModulePlan.
        /// Replaces the old hardcoded single-infeed insert/float/mate.
        /// </summary>
        private void RunModuleEngine(GenerationContext context)
        {
            if (context.ModulePlans == null || context.ModulePlans.Count == 0)
            {
                LoggerService.Warning("GenerationService",
                    "No module plan available; nothing for the engine to do.");
                return;
            }

            // The Excel refers to the master by a part code (MasterPartCode in
            // configurator.json) that may differ from the master file's name.
            string masterCode = null;
            try
            {
                masterCode = new Configurator.ConfiguratorConfigLoader().Load().MasterPartCode;
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
            }

            if (string.IsNullOrWhiteSpace(masterCode))
                masterCode = System.IO.Path.GetFileNameWithoutExtension(SourceAssemblyFor(context));

            var engine = new Configurator.ModuleEngineService(
                _solidWorksService,
                _mateService,
                _componentService,
                masterCode);

            engine.Run(context.ModulePlans);
        }

        /// <summary>
        /// Every change part is built in Phase 3b, BEFORE anything is inserted.
        /// This is only a safety net: it reports any driven variable that was not
        /// prepared, so a machine can never quietly ship carrying the standard
        /// value. It deliberately does NOT modify anything - editing a standard
        /// part inside the finished master is what produced orphan change files
        /// and a machine that still had the old geometry.
        /// </summary>
        private void ReportUnpreparedVariants(GenerationContext context)
        {
            try
            {
                if (context.ModulePlans == null)
                    return;

                foreach (ModulePlan plan in context.ModulePlans)
                {
                    if (plan.DrivenVariables == null)
                        continue;

                    foreach (DrivenVariable dv in plan.DrivenVariables)
                    {
                        if (dv.Handled)
                        {
                            LoggerService.Log("GenerationService",
                                $"Change part OK: '{dv.VariableName}' was applied to the variant of " +
                                $"'{dv.AssemblyCode}' before it was inserted.");
                            continue;
                        }

                        LoggerService.Warning("GenerationService",
                            $">>> NOT APPLIED: '{dv.VariableName}' on part '{dv.PartCode}' " +
                            $"(assembly '{dv.AssemblyCode}'). The change part could not be prepared " +
                            "in Phase 3b - see the warnings there - so the machine carries the " +
                            "STANDARD value for this feature.");
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
            }
        }

        /// <summary>
        /// Creates the driven variants up front, BEFORE the master is opened:
        /// for each "Parameterise the part inside this assembly" row, opens the
        /// STANDARD assembly on its own, saves its variable-carrying part and then
        /// the assembly itself under NEW numbers into the output folder, and only
        /// then changes the value on the new part. The standard library files are
        /// never edited. The module plan is repointed at the new assembly so the
        /// engine inserts and mates the variant. Continues on error: a variant that
        /// cannot be prepared falls back to the old post-insert path.
        /// </summary>
        private void PrepareDrivenVariants(GenerationContext context)
        {
            try
            {
                if (context.ModulePlans == null || context.ModulePlans.Count == 0)
                    return;

                foreach (ModulePlan plan in context.ModulePlans)
                {
                    if (plan.DrivenVariables.Count == 0)
                        continue;

                    double value;
                    if (!TryFirstNumber(plan.Value, out value))
                    {
                        LoggerService.Warning("GenerationService",
                            $"Driven variant: module '{plan.Field}={plan.Value}' has no numeric value; skipping.");
                        continue;
                    }

                    foreach (DrivenVariable dv in plan.DrivenVariables)
                    {
                        // Outside the try: it swallows per-variant failures by design.
                        GenerationCancellation.ThrowIfCancelled(
                            "driven variant " + dv.AssemblyCode);

                        try
                        {
                            PrepareDrivenVariant(context, plan, dv, value);
                        }
                        catch (Exception ex)
                        {
                            LoggerService.Error("GenerationService", ex);
                            LoggerService.Warning("GenerationService",
                                $"Driven variant for '{dv.AssemblyCode}' could not be prepared; " +
                                "the standard assembly will be used and the value applied after insert.");
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
            }
        }

        private void PrepareDrivenVariant(
            GenerationContext context, ModulePlan plan, DrivenVariable dv, double value)
        {
            LoggerService.Section("GenerationService",
                "DRIVEN VARIANT - copy first, then change",
                $"assembly '{dv.AssemblyCode}' | part '{dv.PartCode}' | {dv.VariableName} = {value}");

            if (string.IsNullOrWhiteSpace(dv.AssemblyCode) ||
                string.IsNullOrWhiteSpace(dv.PartCode) ||
                string.IsNullOrWhiteSpace(dv.VariableName))
            {
                LoggerService.Warning("GenerationService",
                    "Driven variant row is incomplete (assembly / part / variable); skipping.");
                return;
            }

            // The standard assembly file, as resolved by the Phase-1 planner.
            InsertItem asmItem = plan.Inserts.FirstOrDefault(i =>
                !i.Skipped &&
                string.Equals(i.PartCode, dv.AssemblyCode, StringComparison.OrdinalIgnoreCase));

            if (asmItem == null || !asmItem.FileFound || string.IsNullOrEmpty(asmItem.ResolvedPath))
            {
                LoggerService.Warning("GenerationService",
                    $"Driven variant: standard assembly '{dv.AssemblyCode}' has no resolved file; skipping.");
                return;
            }

            string targetFolder = DrivenVariantFolder(context, plan);

            // 1) Open the STANDARD assembly on its own (the master is not open yet).
            if (!_solidWorksService.OpenAssembly(asmItem.ResolvedPath))
            {
                LoggerService.Warning("GenerationService",
                    "Driven variant: could not open " + asmItem.ResolvedPath);
                return;
            }

            try
            {
                // 2) Locate the variable-carrying part inside the standard assembly
                //    and note the file it points at.
                Component2 part =
                    _componentService.FindComponentByCode(_solidWorksService.ActiveAssembly, dv.PartCode);

                if (part == null)
                {
                    LoggerService.Warning("GenerationService",
                        $"Driven variant: part '{dv.PartCode}' not found inside '{dv.AssemblyCode}'; skipping.");
                    return;
                }

                string standardPartPath = _solidWorksService.GetComponentPath(part);

                if (string.IsNullOrWhiteSpace(standardPartPath) || !File.Exists(standardPartPath))
                {
                    LoggerService.Warning("GenerationService",
                        $"Driven variant: could not resolve the file for part '{dv.PartCode}'; skipping.");
                    return;
                }

                // How deep is the part? If it sits inside a sub-assembly, EVERY level
                // from the part up to the blower has to be re-saved under a new
                // number - otherwise the replacement edits a standard library
                // sub-assembly that we never save, and the change is silently lost.
                List<string> chain = _solidWorksService.GetAncestorChain(part);

                LoggerService.Log("GenerationService",
                    $"Part ancestry ({chain.Count} level(s)) - innermost first:");
                for (int i = 0; i < chain.Count; i++)
                    LoggerService.Log("GenerationService", $"    [{i}] {chain[i]}");

                // EVERY level from the part up to the module's top assembly gets a new
                // number. That is not optional: the reference "use this part" is stored
                // INSIDE the parent, so an intermediate assembly that still carries its
                // standard number would have to be written to in the standard library -
                // which would change that sub-assembly for every other machine using it.
                //
                // Number count is therefore: 1 (part) + however many assembly levels
                // sit above it. A part directly under the module assembly costs two.
                int levels = chain.Count;

                if (levels > 2)
                {
                    LoggerService.Log("GenerationService",
                        $"'{dv.PartCode}' sits {levels - 2} level(s) below '{dv.AssemblyCode}'. " +
                        $"All {levels} file(s) in that chain get a new number, so the change is " +
                        "carried up to the top without writing into the standard library.");
                }
                else
                {
                    LoggerService.Log("GenerationService",
                        $"'{dv.PartCode}' is a direct child of '{dv.AssemblyCode}': " +
                        "two new numbers (the part and the assembly).");
                }

                string newPartNumber = NextChangeNumber(context, "DBGPART");

                if (string.IsNullOrWhiteSpace(newPartNumber))
                {
                    LoggerService.Warning("GenerationService",
                        "Driven variant: could not obtain a new part number; skipping.");
                    return;
                }

                // 3) SAVE-AS every level of the chain, INNERMOST FIRST, in this one
                //    open session. SaveAs on a component makes its parent point at
                //    the new file automatically - so saving the part first, then its
                //    sub-assembly, then the top, carries the new reference all the
                //    way up. Doing it in this order is what makes a NESTED part work:
                //    each parent is re-saved after its child was renamed, so no
                //    standard file is left holding the change.
                string newPartPath = null;
                string newAsmPath = null;
                string newAsmNumber = null;

                // Old code -> new number for EVERY level of the chain, not just the top
                // assembly: the part whose geometry changed and any sub-assembly above it are
                // new files with new numbers too, and the BOM has to list those numbers and
                // mark those rows CUSTOM. Held locally and only published to the context once
                // the variant is proven (below), so an abandoned variant leaves the BOM
                // listing the standard parts it will actually use.
                var chainSwaps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                for (int level = 0; level < chain.Count; level++)
                {
                    bool isTop = level == chain.Count - 1;
                    bool isPart = level == 0;

                    string number = isPart
                        ? newPartNumber
                        : NextChangeNumber(context, "DBGASM");

                    if (string.IsNullOrWhiteSpace(number))
                    {
                        LoggerService.Warning("GenerationService",
                            "Driven variant: could not obtain a new number; skipping this variant.");
                        return;
                    }

                    if (isTop)
                    {
                        // The top of the chain is the active document.
                        newAsmPath = _solidWorksService.SaveAssemblyAs(targetFolder, number);
                        newAsmNumber = number;

                        LoggerService.Log("GenerationService",
                            $"Level {level} (top): '{Path.GetFileNameWithoutExtension(chain[level])}' " +
                            $"-> '{number}'");
                    }
                    else
                    {
                        Component2 comp = isPart
                            ? part
                            : _solidWorksService.FindComponentByPathAnyLevel(chain[level]);

                        if (comp == null)
                        {
                            LoggerService.Warning("GenerationService",
                                $"Driven variant: level {level} " +
                                $"('{Path.GetFileName(chain[level])}') not found; skipping this variant.");
                            return;
                        }

                        string saved =
                            _solidWorksService.SaveComponentAs(comp, targetFolder, number);

                        if (isPart)
                            newPartPath = saved;

                        LoggerService.Log("GenerationService",
                            $"Level {level}: '{Path.GetFileNameWithoutExtension(chain[level])}' " +
                            $"-> '{number}' (its parent now points here)");
                    }

                    // What this level used to be called is what the BOM lists it as today.
                    // The number came from PDM when the vault is available and from the
                    // offline series when it is not - either way it is the number of the file
                    // that now exists, so that is what the BOM must show.
                    string supersededCode = Path.GetFileNameWithoutExtension(chain[level]);

                    if (!string.IsNullOrWhiteSpace(supersededCode))
                        chainSwaps[supersededCode] = number;

                    // Copy the drawing that sits beside THIS standard file (if any) into the
                    // output under the SAME new number, so the part and every assembly level in
                    // the chain ship with their drawing named to match. Simple copy (per request):
                    // the drawing keeps its standard model reference, so it carries the standard
                    // geometry and the ceiling-height dimension is updated by hand. No-op when
                    // there is no .slddrw beside the source (e.g. the extension pipe part).
                    _solidWorksService.CopyDrawingForModel(chain[level], targetFolder, number);
                }

                if (string.IsNullOrWhiteSpace(newAsmPath) || string.IsNullOrWhiteSpace(newPartPath))
                {
                    LoggerService.Warning("GenerationService",
                        "Driven variant: the chain did not produce both a part and a top assembly; skipping.");
                    return;
                }

                // 4) Save the new top assembly and CLOSE the whole chain. The
                //    variable is then set on the part as its OWN document: editing
                //    it through a parent whose sub-assembly was just re-saved makes
                //    SOLIDWORKS refuse the change ("setter did not take").
                _solidWorksService.Save();
                _solidWorksService.CloseActiveDocument();

                // 5) Open the part alone, set the value, save, close.
                if (!_solidWorksService.SetGlobalVariableInPartFile(
                        newPartPath, dv.VariableName, value))
                {
                    LoggerService.Warning("GenerationService",
                        $"Driven variant: '{dv.VariableName}' was not applied on '{newPartNumber}' " +
                        "(see errors above); the variant assembly keeps the standard value.");
                    return;
                }

                // 6) Reopen the variant so it rebuilds against the changed part and
                //    is stored with the new geometry, then prove the reference.
                if (!_solidWorksService.OpenAssembly(newAsmPath))
                {
                    LoggerService.Warning("GenerationService",
                        "Driven variant: could not reopen " + newAsmPath);
                    return;
                }

                _solidWorksService.RebuildActiveModel();

                // Stamp the new number onto every file this variant created (the changed part,
                // each assembly level above it), scoped to the variant folder so the standard
                // components inside the blower assembly are never written to.
                _solidWorksService.StampNumberPropertyOnGeneratedFiles(PartNumberProperty, targetFolder);

                _solidWorksService.Save();

                _solidWorksService.VerifyAssemblyReferences(newPartPath);

                if (PdmEnabled(context))
                {
                    AddToVaultAndReHide(newPartPath);
                    AddToVaultAndReHide(newAsmPath);
                }

                // 6) Point the plan at the variant so the engine inserts and mates IT.
                asmItem.PartCode = newAsmNumber;
                asmItem.ResolvedPath = newAsmPath;
                asmItem.ExcelFolder = targetFolder;
                asmItem.FileFound = true;

                // The master may already contain the STANDARD assembly. Remember
                // what this variant supersedes so the engine replaces it instead
                // of adding a second blower next to the unchanged original.
                asmItem.ReplacesCode = dv.AssemblyCode;

                RemapCodeEverywhere(context, dv.AssemblyCode, newAsmNumber);

                // The BOM lists the STANDARD assembly and its STANDARD children; record every
                // swap this variant made so the generated BOM names the files that were
                // actually built for this machine - the changed part and each assembly level,
                // not only the top - and marks each of those rows CUSTOM.
                context.GeneratedCodeSubstitutions[dv.AssemblyCode] = newAsmNumber;

                foreach (var swap in chainSwaps)
                    context.GeneratedCodeSubstitutions[swap.Key] = swap.Value;

                LoggerService.Log("GenerationService",
                    $"Driven variant: {chainSwaps.Count} code(s) recorded for the BOM - " +
                    string.Join(", ", chainSwaps.Select(s => s.Key + " -> " + s.Value)) + ".");

                dv.Handled = true;

                // Clear per-step SUCCESS: the per-variable 'PERSISTED OK' line is now Debug, so
                // this is the visible confirmation that the ceiling-height variable took.
                LoggerService.Success("GenerationService",
                    $">>> DRIVEN VARIANT OK: assembly '{newAsmNumber}' references part '{newPartNumber}' " +
                    $"with {dv.VariableName}={value}; it will be inserted in place of the standard assembly.");
            }
            finally
            {
                // Leave no document open: the master is opened next.
                _solidWorksService.CloseActiveDocument();
            }
        }

        //======================================================
        // Non-standard vial change parts: BUILD from the skeleton.
        // Runs in Phase 3b, BEFORE the master is opened - same as
        // the driven variants. Each ChangePartBuild (produced by
        // the planner from the changeparts sheet's two appended
        // blocks) becomes a real file: copy the skeleton to a new
        // number, write bd/nd/th/sh + the sheet variables, then
        // insert and mate the bolts into that copy. The finished,
        // bolted change part is added to the vault and (for the
        // visible one) queued as a mate so the engine mounts it on
        // the guide plate in Phase 4.
        //======================================================

        private void BuildNonStandardChangeParts(GenerationContext context)
        {
            // Build marker: prints the restart cadence so a run's log confirms this code is live.
            int restartEvery = context.Settings?.ChangePartsPerSolidWorksRestart ?? 0;
            if (restartEvery <= 0) restartEvery = 6;
            LoggerService.Log("GenerationService",
                $"Phase 3b change-part build: SolidWorks will restart every {restartEvery} change part(s) " +
                "(Settings.json ChangePartsPerSolidWorksRestart).");

            try
            {
                if (context.ModulePlans == null || context.ModulePlans.Count == 0)
                    return;

                foreach (ModulePlan plan in context.ModulePlans)
                {
                    if (plan.ChangePartBuilds.Count == 0)
                        continue;

                    foreach (ChangePartBuild build in plan.ChangePartBuilds)
                    {
                        // Outside the try: it swallows per-vial failures by design, cancellation included.
                        GenerationCancellation.ThrowIfCancelled(
                            "non-standard change part " + build.VialSize);

                        try
                        {
                            BuildOneNonStandardChangePart(context, plan, build);
                        }
                        catch (Exception ex)
                        {
                            LoggerService.Error("GenerationService", ex);
                            LoggerService.Warning("GenerationService",
                                $"Non-standard change part for vial '{build.VialSize}' ({build.Direction}) " +
                                "could not be built; the machine ships without it (see errors above).");
                        }

                        // Periodically restart SOLIDWORKS so a big run does not accumulate enough
                        // session state to crash mid-phase (the 20-vial scale crash).
                        MaybeRestartSolidWorksDuringChangeParts(context);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
            }
        }

        /// <summary>
        /// The two starwheel component base names for a non-standard change part, derived from the
        /// skeleton so they match whichever LR/RL x TT/CON configuration is running:
        /// 'IF SW-&lt;dir&gt;-&lt;mech&gt;' and 'OF SW-&lt;dir&gt;-&lt;mech&gt;' (skeleton 'SW-SKELETON-LR-TT'
        /// -&gt; 'IF SW-LR-TT', 'OF SW-LR-TT'; 'SW-SKELETON-RL-CON' -&gt; 'IF SW-RL-CON', 'OF SW-RL-CON').
        /// Falls back to the bare 'IF SW' / 'OF SW' if the skeleton has no recognisable suffix. These
        /// two carry the groove pattern that must Ctrl+Shift+Q (all configs) per vial.
        /// </summary>
        private static string[] StarwheelComponentNames(string skeletonCode)
        {
            string suffix = skeletonCode ?? string.Empty;

            int i = suffix.IndexOf("SW-SKELETON", StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
                suffix = suffix.Substring(i + "SW-SKELETON".Length);

            suffix = suffix.Trim().Trim('-', ' ').Trim();   // e.g. "LR-TT" / "RL-CON"

            return string.IsNullOrEmpty(suffix)
                ? new[] { "IF SW", "OF SW" }
                : new[] { "IF SW-" + suffix, "OF SW-" + suffix };
        }

        private void BuildOneNonStandardChangePart(
            GenerationContext context, ModulePlan plan, ChangePartBuild build)
        {
            LoggerService.Section("GenerationService",
                "NON-STANDARD CHANGE PART - build from skeleton",
                $"vial '{build.VialSize}' ({build.Direction}) | skeleton '{build.SkeletonCode}' | " +
                $"{build.Variables.Count} variables | {build.Bolts.Count} bolts");

            // Start from a clean SolidWorks session. Pack and Go copies keep the same
            // INTERNAL document name (only the file name changes), so a component the
            // PREVIOUS vial left loaded (e.g. "SW BACK GUIDE" from the 2 ml copy) would
            // otherwise be re-used to resolve THIS assembly's reference instead of the
            // fresh copy on disk - which surfaces as a rebuild error on whichever vial
            // is built second. Closing everything first guarantees each vial resolves
            // its OWN components.
            _solidWorksService.CloseAllOpenDocuments();

            if (!build.SkeletonFound || string.IsNullOrWhiteSpace(build.SkeletonPath))
            {
                LoggerService.Warning("GenerationService",
                    $"Non-standard {build.VialSize} ({build.Direction}): skeleton file " +
                    $"'{build.SkeletonCode}' was not found on disk; cannot build this change part.");
                return;
            }

            string newNumber = NextChangeNumber(context, "DBGCP");
            if (string.IsNullOrWhiteSpace(newNumber))
            {
                LoggerService.Warning("GenerationService",
                    $"Non-standard {build.VialSize}: could not obtain a new number; skipping.");
                return;
            }

            string folder = NonStandardChangePartsFolder(context, build.VialSize);

            // The main assembly (and its drawing) carry the size-tagged name; the PDM
            // number stays the file's stem so the vault serial is still traceable.
            string assemblyName = VialAssemblyName(newNumber, build.VialSize, isStandard: false);

            // 1) Pack and Go the skeleton: EVERY component gets its own new PDM number,
            //    every reference is repointed to the copies (this BREAKS the skeleton link -
            //    the reason SW BACK GUIDE etc. carried an unresolved reference), and the
            //    template drawing placed beside the skeleton is carried across and renamed
            //    to the assembly. The inner parts keep plain numbers; only the top assembly
            //    and drawing get the size-tagged name.
            string newPath;
            string newDrawingPath;
            if (!_solidWorksService.RunPackAndGo(
                    build.SkeletonPath, folder, assemblyName,
                    () => NextChangeNumber(context, "DBGPART"),
                    out newPath, out newDrawingPath))
            {
                LoggerService.Warning("GenerationService",
                    $"Non-standard {build.VialSize}: Pack and Go of the skeleton failed; skipping this change part.");
                return;
            }

            build.GeneratedNumber = assemblyName;
            build.GeneratedPath = newPath;

            // Repoint any bought-out / rename-skip part Pack and Go left pointing OUTSIDE the
            // vault (e.g. a D: library) to the same file in the vault, so the change part is
            // C:-only and can be checked in. Missing-in-vault parts are logged, never taken from D:.
            RepointChangePartIntoVault(context, newPath);

            if (string.IsNullOrEmpty(newDrawingPath))
            {
                LoggerService.Warning("GenerationService",
                    $"Non-standard {build.VialSize}: no template drawing was carried across. Place your " +
                    $"template change-part drawing beside the skeleton as " +
                    $"'{Path.GetFileNameWithoutExtension(build.SkeletonPath)}.slddrw' (referencing the " +
                    "skeleton) and Pack and Go will copy + rename + re-point it automatically.");
            }

            // 2) Write the vial dimensions + sheet variables onto the packed assembly. The
            //    components are now copies referencing the copied parent, so this no longer
            //    depends on the skeleton. If a feature (e.g. SW BACK GUIDE) still errors on
            //    the final rebuild below, that is a GEOMETRY problem at these dimensions, not
            //    a reference one - the scan names it either way.
            if (build.Variables.Count > 0 &&
                !_solidWorksService.SetGlobalVariablesInPartFile(newPath, build.Variables))
            {
                LoggerService.Warning("GenerationService",
                    $"Non-standard {build.VialSize}: not all variables applied to '{assemblyName}' " +
                    "(see errors above); continuing to fit bolts, but check this change part.");
            }

            // 3) Open the copy and insert + mate the bolts into it. The skeleton is the
            //    top assembly here, so its coordinates (MRC-MT1 ... MRC-SW8) are selected
            //    with a null parent component.
            if (!_solidWorksService.OpenAssembly(newPath))
            {
                LoggerService.Warning("GenerationService",
                    $"Non-standard {build.VialSize}: could not reopen the copy to fit bolts: {newPath}");
                return;
            }

            int fitted = 0;

            try
            {
                // Names anything Pack and Go could not carry across. Batch mode dismisses the
                // browse dialog SOLIDWORKS used to raise for these, so the log is where they show.
                _solidWorksService.LogMissingComponentFiles(
                    $"Non-standard {build.VialSize} ({assemblyName})");

                foreach (ChangePartBolt bolt in build.Bolts)
                {
                    if (!bolt.ChildFileFound || string.IsNullOrEmpty(bolt.ResolvedChildPath))
                    {
                        LoggerService.Warning("GenerationService",
                            $"   Bolt {bolt.ParentCoordinate}: file '{bolt.ChildCode}' not found; " +
                            "skipping this bolt, continuing.");
                        continue;
                    }

                    try
                    {
                        Component2 boltComp = _solidWorksService.InsertAssembly(bolt.ResolvedChildPath);
                        _componentService.FloatComponent(_solidWorksService.ActiveAssembly, boltComp);

                        _mateService.CreateCoordinateMate(
                            _solidWorksService.ActiveAssembly,
                            null,                        // MRC-MT.. is on the skeleton (top) itself
                            bolt.ParentCoordinate,
                            boltComp,
                            bolt.ChildCoordinate);

                        fitted++;

                        LoggerService.Log("GenerationService",
                            $"   Bolt mated: {bolt.ParentCoordinate} <-> {bolt.ChildCoordinate} " +
                            $"[{bolt.ChildCode}]");
                    }
                    catch (Exception ex)
                    {
                        LoggerService.Error("GenerationService",
                            new Exception($"Bolt {bolt.ParentCoordinate} on '{newNumber}' failed: {ex.Message}", ex));
                    }
                }

                // Push the operator's vial category onto the change part's "Vial category"
                // custom property, so SolidWorks shows the UI value instead of the literal
                // ("TUBULAR") baked into the skeleton. Done while the copy is open, before save.
                if (!string.IsNullOrWhiteSpace(build.VialCategory))
                    _solidWorksService.SetCustomPropertyOnActiveModel("Vial category", build.VialCategory);

                // Short form of the same UI vial type: Tubular -> "(T)", Moulded -> "(M)".
                // Written as its own "Vial category short" custom property (non-std parts only).
                string vialCategoryShort = VialCategoryShort(build.VialCategory);
                if (!string.IsNullOrWhiteSpace(vialCategoryShort))
                {
                    _solidWorksService.SetCustomPropertyOnActiveModel("Vial category short", vialCategoryShort);
                    LoggerService.Log("GenerationService",
                        $"Non-standard {build.VialSize}: 'Vial category short' = '{vialCategoryShort}' " +
                        $"(from vial type '{build.VialCategory}').");
                }

                // Every file Pack and Go just created - the assembly and each renumbered inner
                // part - carries its own new number in the "PartNo" property. Scoped to this
                // size's output folder, so the bolts and other standard library components
                // mated in above are left untouched.
                _solidWorksService.StampNumberPropertyOnGeneratedFiles(PartNumberProperty, folder);

                _solidWorksService.RebuildActiveModel();
                _solidWorksService.Save();
            }
            finally
            {
                _solidWorksService.CloseActiveDocument();
            }

            // NOTE (2026-07-29, per user): DO NOT strip the component-driving equations anymore.
            // The "Equation N not evaluated because dimension is read-only" error comes from the
            // equations still holding a reference to the SW SKELETON (the source the vial is built
            // from), not from the equations themselves - so keeping the equations preserves the
            // parametric link (needed for IF SW's groove) and the read-only issue is addressed by
            // fixing the skeleton reference, not by deleting the drivers. The strip call is
            // intentionally left OUT. StripComponentDrivingEquations() remains defined but unused
            // in case we need to re-enable it.
            // _solidWorksService.StripComponentDrivingEquations(newPath);

            // PERF (2026-08-27): a preliminary active-config RebuildAndSaveAssembly(newPath) used
            // to run HERE to settle the assembly-level "IF SW GROOVE" (swgc-driven) groove. It was
            // REDUNDANT: it ran BEFORE the starwheel parts are rebuilt below, so its result is
            // overwritten by ForceRebuildComponentsAllConfigs opening those parts standalone, and
            // that method already does a full ForceRebuildAll on the ASSEMBLY at its end (all
            // configs - a superset of the active-config rebuild here) which is the pass that
            // actually makes the groove stick. Removing it drops one full assembly open+rebuild+
            // save per vial without changing the geometry-critical order (parts -> assembly ->
            // driven parts -> fresh-reopen settle). If the groove ever regresses, restore:
            //     _solidWorksService.RebuildAndSaveAssembly(newPath);

            // The groove pattern's instance count is driven by a REFERENCE dimension
            // (RD#@Annotations): the count VALUE updates per vial, but a normal (active-config)
            // rebuild does not re-generate the pattern GEOMETRY - only a Force Rebuild ALL
            // CONFIGURATIONS does. Replicates the manual fix (open the two starwheels in the
            // assembly, press Ctrl+Shift+Q): ForceRebuildAll on each starwheel part, in context.
            //
            // The starwheels are named PER CONFIGURATION - 'IF SW-<dir>-<mech>' and
            // 'OF SW-<dir>-<mech>' (e.g. IF SW-LR-TT / OF SW-LR-CON), matching the skeleton's own
            // '<dir>-<mech>' suffix (SW-SKELETON-LR-TT -> 'LR-TT'). The old hardcoded 'IF SW' /
            // 'OW SW' matched none of them, so the groove never regenerated. Derive them from the
            // skeleton so every LR/RL x TT/CON combination works. Best-effort.
            _solidWorksService.ForceRebuildComponentsAllConfigs(
                newPath, StarwheelComponentNames(build.SkeletonCode));

            // Settle the geometry of the components driven by the assembly's "@..Part"
            // equations (the guide boss-extrudes: ifwth/ofbgt/ofbg1t...). Those equations
            // push the correct VALUE into each component, but the feature geometry can lag
            // (value new, part unchanged - same class as the groove). This finds the driven
            // components DYNAMICALLY from the equation list (no hardcoded names) and
            // Ctrl+Shift+Q each one so the geometry catches up to the value.
            _solidWorksService.ForceRebuildDrivenComponents(newPath);

            // FINAL settle: close everything, reopen the change part FRESH, apply the feature
            // suppression on the resolved parts, Ctrl+Shift+Q + save - exactly the manual step.
            // The mount coordinate (MRC-SWNS) depends on the freshly rebuilt component geometry;
            // without this last fresh rebuild it is saved STALE, so the master mates the part
            // offset/rotated until the operator rebuilds it by hand.
            //
            // 'top coupling cut' rule (IF SW / OF SW parts): SUPPRESS this feature ONLY on the
            // 2 ml change part. Every other non-standard vial (5/10/... ml) is left EXACTLY as
            // the skeleton has it - we do not touch it (no unsuppress). We only ever build a
            // 2 ml change part when 2 ml is in the table, so no extra condition is needed.
            bool is2ml = VialSizeIs2ml(build.VialSize);
            _solidWorksService.SettleChangePartAssembly(
                newPath,
                is2ml ? "top coupling cut" : null,   // null on non-2ml -> feature left untouched
                true);                               // suppress (used only when a feature name is passed)

            // The bolts belong in the MODEL (the change part is not complete without them) but
            // must NOT appear on its DRAWING. Hide them in every view of the drawing that came
            // across with the Pack and Go, on every non-standard change part. Best-effort: a
            // drawing that will not cooperate is logged and the built part still stands.
            if (!string.IsNullOrEmpty(newDrawingPath))
            {
                // Prefer the FILE NAME actually inserted over the sheet's code: the sheet says
                // '504614800002031' but the file on disk is '504614800002031_INN.SLDPRT', and the
                // drawing knows it by its file name. The code is kept as a fallback for a bolt
                // whose file never resolved.
                var boltCodes = build.Bolts
                    .Select(b => !string.IsNullOrWhiteSpace(b.ResolvedChildPath)
                        ? Path.GetFileNameWithoutExtension(b.ResolvedChildPath)
                        : b.ChildCode)
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                int hiddenInDrawing =
                    _solidWorksService.HideComponentsInDrawing(newDrawingPath, boltCodes);

                LoggerService.Log("GenerationService",
                    $"Non-standard {build.VialSize}: drawing '{Path.GetFileName(newDrawingPath)}' - " +
                    $"{hiddenInDrawing} bolt instance(s) hidden ({boltCodes.Count} distinct bolt code(s) " +
                    "on this change part).");
            }

            if (PdmEnabled(context))
                AddToVaultAndReHide(newPath);

            LoggerService.Log("GenerationService",
                $"Non-standard change part '{assemblyName}' built for vial '{build.VialSize}' " +
                $"({build.Direction}): {fitted}/{build.Bolts.Count} bolts fitted.");

            // 3) Mount EVERY non-standard change part on the guide plate (MRC-SWMT <->
            //    MRC-SWNS). Only one physically fits, so they mate to the same coordinate
            //    and overlap; the FIRST stays visible and the rest are hidden in place
            //    (HideAfterMount) so the operator swaps vials by show/hide. The engine
            //    inserts + mates each vial-driven row itself.
            plan.Mates.Add(new MateRow
            {
                ParentSr = "P2.8",
                ParentCode = build.ParentCode,           // guide plate
                ParentCoordinate = build.ParentCoordinate, // MRC-SWMT
                ChildCode = assemblyName,
                ChildCoordinate = build.ChildCoordinate,   // MRC-SWNS
                ChildFolder = folder,
                SelectorM = "non-standard",
                SelectorN = build.VialSize,
                VialDrivenRow = true,                     // engine inserts + mates this row itself
                ResolvedChildPath = newPath,
                ChildFileFound = true,
                ExcelRow = build.ExcelRow,
                HideAfterMount = build.Hide               // all but the first are hidden in place
            });

            if (!build.Hide)
                LoggerService.Log("GenerationService",
                    $"Non-standard '{assemblyName}' will be mounted VISIBLE on the guide plate " +
                    $"({build.ParentCoordinate} <-> {build.ChildCoordinate}) in the module engine.");
            else
                LoggerService.Log("GenerationService",
                    $"Non-standard '{assemblyName}' will be mounted then HIDDEN on the guide plate " +
                    $"({build.ParentCoordinate} <-> {build.ChildCoordinate}) as a SWAP-IN change part " +
                    "(only one change part is shown at a time; operator swaps by show/hide).");
        }

        //======================================================
        // Standard vial change parts: COPY the catalogue file to
        // a new number (no parameterising - the dimensions are
        // fixed by the catalogue) into changeparts\standard, tag
        // the assembly + drawing with the size, and MOUNT THE COPY
        // in place of the standard-library file. Runs in Phase 3b,
        // before the master is opened - same slot as the driven
        // variants and the non-standard builds.
        //======================================================

        private void BuildStandardChangeParts(GenerationContext context)
        {
            try
            {
                if (context.ModulePlans == null || context.ModulePlans.Count == 0)
                    return;

                var vials = context.Configuration?.SelectedVials ?? new List<VialSelectionModel>();

                var standardVials = vials
                    .Where(v => v != null && v.IsStandardVial && !string.IsNullOrWhiteSpace(v.Size))
                    .ToList();

                if (standardVials.Count == 0)
                    return;

                foreach (ModulePlan plan in context.ModulePlans)
                {
                    if (!string.Equals(plan.VialDriven, "Changeparts", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // One change part per distinct size - the machine needs one, not one
                    // per vial row that shares that size.
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (VialSelectionModel vial in standardVials)
                    {
                        string size = vial.Size.Trim();
                        if (!seen.Add(NormalizeSize(size)))
                            continue;

                        // The planner already selected the standard change-part mate row for
                        // this size (SelectorM='standard', SelectorN=size) and resolved its
                        // library file. Copy that file and re-point the row at the copy.
                        MateRow row = plan.Mates.FirstOrDefault(m =>
                            m.VialDrivenRow && !m.Skipped &&
                            string.Equals((m.SelectorM ?? string.Empty).Trim(), "standard",
                                StringComparison.OrdinalIgnoreCase) &&
                            SizeEquals(m.SelectorN, size) &&
                            !string.IsNullOrWhiteSpace(m.ChildCode));

                        if (row == null)
                        {
                            LoggerService.Warning("GenerationService",
                                $"STANDARD vial '{size}': no standard change-part row was selected on " +
                                $"sheet '{plan.SheetName}' (nothing to copy/mount for it). Skipping.");
                            continue;
                        }

                        // OUTSIDE the try below: that catch swallows per-vial failures so one bad
                        // change part cannot stop the rest, and it would swallow the cancellation too.
                        GenerationCancellation.ThrowIfCancelled("standard change part " + size);

                        try
                        {
                            BuildOneStandardChangePart(context, row, size);
                        }
                        catch (Exception ex)
                        {
                            LoggerService.Error("GenerationService", ex);
                            LoggerService.Warning("GenerationService",
                                $"Standard change part for vial '{size}' could not be built; the " +
                                "standard-library file will be mounted instead (see errors above).");
                        }

                        // Periodically restart SOLIDWORKS so a big run does not accumulate enough
                        // session state to crash mid-phase (the 20-vial scale crash).
                        MaybeRestartSolidWorksDuringChangeParts(context);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;   // a terminate request must reach Execute, not be logged as a failure
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
            }
        }

        private void BuildOneStandardChangePart(GenerationContext context, MateRow row, string size)
        {
            LoggerService.Section("GenerationService",
                "STANDARD CHANGE PART - Pack and Go catalogue file",
                $"vial '{size}' | source '{row.ChildCode}'");

            // Start from a clean SolidWorks session, same as the non-standard flow. Each
            // standard change part Pack-and-Go's a catalogue assembly (15-25 components) and
            // then opens + ForceRebuild3's the copy. Without closing between parts, every
            // component of every previous copy stays loaded in the session; by the 3rd/4th
            // part the bloat makes ForceRebuild3 fault with RPC_E_SERVERFAULT (SOLIDWORKS-side
            // crash). Closing everything first keeps each part building in a fresh session.
            _solidWorksService.CloseAllOpenDocuments();

            string sourcePath = row.ResolvedChildPath;

            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                LoggerService.Warning("GenerationService",
                    $"Standard {size}: the standard change part '{row.ChildCode}' has no resolved file " +
                    "on disk; cannot copy it. The row is left pointing at the library file.");
                return;
            }

            string newNumber = NextChangeNumber(context, "DBGSTD");
            if (string.IsNullOrWhiteSpace(newNumber))
            {
                LoggerService.Warning("GenerationService",
                    $"Standard {size}: could not obtain a new number; skipping.");
                return;
            }

            string assemblyName = VialAssemblyName(newNumber, size, isStandard: true);
            string folder = StandardChangePartsFolder(context, size);

            // Pack and Go the catalogue file: EVERY component inside it gets its own new PDM
            // number, references repoint to the copies, and the drawing beside it is carried
            // across and renamed to the assembly. Nothing is parameterised - a standard
            // vial's dimensions are fixed by the catalogue. The inner parts keep plain
            // numbers; only the assembly and drawing carry the size-tagged name.
            string newPath;
            string newDrawingPath;
            if (!_solidWorksService.RunPackAndGo(
                    sourcePath, folder, assemblyName,
                    () => NextChangeNumber(context, "DBGSTDPART"),
                    out newPath, out newDrawingPath))
            {
                LoggerService.Warning("GenerationService",
                    $"Standard {size}: Pack and Go failed; the library file will be mounted instead.");
                return;
            }

            if (string.IsNullOrEmpty(newDrawingPath))
            {
                LoggerService.Warning("GenerationService",
                    $"Standard {size}: no drawing was found beside '{Path.GetFileName(sourcePath)}' to carry across.");
            }

            // Repoint any bought-out / rename-skip reference Pack and Go left OUTSIDE the vault
            // (e.g. a D: library) to the same file in the vault, so the change part is C:-only.
            RepointChangePartIntoVault(context, newPath);

            // Open + rebuild + save the packed copy once, so its in-context/component
            // references SETTLE before it is mounted. The non-standard flow gets this for
            // free during variable-setting; the standard flow has no variables to set, so
            // without this the copy can carry a stale '(Reference) code=1' into the master.
            // Same open also stamps every file this copy created with its own new number:
            // a standard change part is renumbered too, so it is 'custom' by the same rule.
            _solidWorksService.RebuildAndSaveAssembly(newPath, PartNumberProperty, folder);

            if (PdmEnabled(context))
                AddToVaultAndReHide(newPath);

            // Mount the COPY instead of the standard-library file: re-point the planner's
            // mate row so the engine inserts and mates the new file in Phase 4.
            row.ChildCode = assemblyName;
            row.ChildFolder = folder;
            row.ResolvedChildPath = newPath;
            row.ChildFileFound = true;

            LoggerService.Log("GenerationService",
                $"Standard change part '{assemblyName}' built for vial '{size}' and mounted in " +
                "place of the standard-library file.");
        }



        /// <summary>
        /// Writes the complete LAF configuration and generation metadata
        /// to a versioned JSON file in the assembly output folder.
        /// Best-effort: an export failure is logged as a warning.
        /// </summary>
        private void WriteConfigurationJson(GenerationContext context)
        {
            try
            {
                if (context == null || context.Configuration == null)
                    return;

                string folder = AssemblyFolder(context);

                string user =
                    (context.Settings != null &&
                     context.Settings.PDM != null)
                        ? context.Settings.PDM.UserName
                        : null;

                if (string.IsNullOrWhiteSpace(user))
                    user = System.Environment.UserName;

                string path = new ConfigurationExporter().Export(
                    context.Configuration,
                    folder,
                    context.GenerationType.ToString(),
                    context.AssemblyNumber,
                    user);

                LoggerService.Log(
                    "GenerationService",
                    "Configuration JSON written to the output folder: " + path);
            }
            catch (Exception ex)
            {
                LoggerService.Warning(
                    "GenerationService",
                    "Could not write the configuration JSON (continuing): "
                    + ex.Message);
            }
        }


        /// <summary>
        /// The Windows / PDM user this run is attributed to, for the JSON, the summary and the
        /// work order database.
        /// </summary>
        private static string GeneratedBy(GenerationContext context)
        {
            string user = context?.Settings?.PDM?.UserName;

            // Fully qualified: SolidWorks.Interop.sldworks also defines an Environment type.
            return string.IsNullOrWhiteSpace(user) ? System.Environment.UserName : user;
        }

        /// <summary>
        /// Writes the Work Order Summary PDF into the run's output folder, next to the
        /// configuration JSON and the run log. Best-effort - a report is never worth failing a
        /// finished build over.
        /// </summary>
        private void WriteWorkOrderSummary(GenerationContext context)
        {
            try
            {
                if (context == null || context.Configuration == null)
                    return;

                string path = Path.Combine(
                    AssemblyFolder(context),
                    RunFileBaseName(context) + " - Work Order Summary.pdf");

                new Reporting.WorkOrderSummaryPdf().Write(
                    path,
                    context.Configuration,
                    context.Vials,
                    GeneratedBy(context));

                LoggerService.Success("GenerationService",
                    "Work order summary written to the output folder: " + path);
            }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Could not write the work order summary PDF (continuing): " + ex.Message);
            }
        }

        /// <summary>
        /// Writes this run's BOM as a NEW workbook in the output folder, assembled from the BOM
        /// skeleton database (Settings.json -> BomSkeletonExcel): the skeleton sheet plus one
        /// block per selected option. Best-effort, like every other reporting step.
        /// </summary>
        private void WriteBom(GenerationContext context)
        {
            try
            {
                if (context == null || context.Configuration == null)
                    return;

                string path = Path.Combine(
                    AssemblyFolder(context),
                    RunFileBaseName(context) + " - BOM.xlsx");

                new Reporting.BomGenerator().Write(
                    context.Settings?.BomSkeletonExcel,
                    path,
                    context.ModulePlans,
                    context.GeneratedCodeSubstitutions);
            }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Could not generate the BOM (continuing): " + ex.Message);
            }
        }

        /// <summary>
        /// Records this run in the central Work Order Database workbook - one row per vial.
        /// The workbook path is fixed in Settings.json and is NOT the run's output folder.
        /// Best-effort, like every other reporting step.
        /// </summary>
        private void WriteWorkOrderDatabaseRow(GenerationContext context)
        {
            try
            {
                if (context == null || context.Configuration == null)
                    return;

                new Reporting.WorkOrderDatabaseWriter().Append(
                    context.Settings?.WorkOrderDatabaseExcel,
                    context.Configuration,
                    context.Vials,
                    GeneratedBy(context));
            }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Could not update the work order database (continuing): " + ex.Message);
            }
        }

        /// <summary>Current length of the shared daily log file (0 if none yet), to slice out one run.</summary>
        private static long CurrentDailyLogLength()
        {
            try
            {
                string lf = LoggerService.CurrentLogFile;
                return (!string.IsNullOrEmpty(lf) && File.Exists(lf)) ? new FileInfo(lf).Length : 0L;
            }
            catch { return 0L; }
        }

        /// <summary>
        /// Logs the source path of each of the three config JSONs the app reads from the exe
        /// folder (Settings.json + configurator.json are required; vials.json falls back to a
        /// built-in list) and whether each is present - so a wrong or stale deployment shows up
        /// in the run's own log instead of as a mysterious downstream failure.
        /// </summary>
        private static void LogConfigSources()
        {
            // The ACTUAL resolved paths each loader uses (currently a project-relative
            // GetParent(BaseDirectory).Parent.Parent - see SettingsService/ConfiguratorConfigLoader/
            // VialCatalogLoader), so the log shows exactly where each file was taken from.
            string settings = SettingsService.SettingsFilePath;
            string configurator = Configurator.ConfiguratorConfigLoader.ConfigPath;
            string vials = VialCatalogLoader.CatalogPath;

            LoggerService.Log("GenerationService", "Config sources (actual resolved paths):");
            LoggerService.Log("GenerationService",
                "   Settings.json     -> " + settings + Tag(settings, required: true));
            LoggerService.Log("GenerationService",
                "   configurator.json -> " + configurator + Tag(configurator, required: true));
            LoggerService.Log("GenerationService",
                "   vials.json        -> " + vials +
                (System.IO.File.Exists(vials) ? " [found]" : " *** MISSING - the built-in vial list will be used ***"));
        }

        private static string Tag(string path, bool required)
        {
            if (System.IO.File.Exists(path)) return " [found]";
            return required ? " *** MISSING - the run will fail ***" : " *** MISSING ***";
        }

        /// <summary>
        /// The base file name shared by this run's JSON and log: the assembly number, else the
        /// work order, else "configuration". So the pair is &lt;name&gt;.json and &lt;name&gt;.log.
        /// </summary>
        private static string RunFileBaseName(GenerationContext context)
        {
            if (!string.IsNullOrWhiteSpace(context?.AssemblyNumber))
                return context.AssemblyNumber;
            if (!string.IsNullOrWhiteSpace(context?.Configuration?.WorkOrderNumber))
                return context.Configuration.WorkOrderNumber;
            return "configuration";
        }

        /// <summary>
        /// Writes THIS run's slice of the shared daily log into the output folder as
        /// &lt;name&gt;.log (same base name as the configuration JSON), from the offset captured at
        /// the start of the run to the current end. Best-effort - never fails the run.
        /// </summary>
        private void WriteRunLog(GenerationContext context, long startOffset)
        {
            try
            {
                string src = LoggerService.CurrentLogFile;
                if (string.IsNullOrEmpty(src) || !File.Exists(src))
                    return;

                string folder = AssemblyFolder(context);
                Directory.CreateDirectory(folder);
                string dest = Path.Combine(folder, RunFileBaseName(context) + ".log");

                string slice;
                using (var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (startOffset > 0 && startOffset <= fs.Length)
                        fs.Seek(startOffset, SeekOrigin.Begin);
                    using (var reader = new StreamReader(fs))
                        slice = reader.ReadToEnd();
                }

                File.WriteAllText(dest, slice);
                LoggerService.Log("GenerationService", "Run log written to the output folder: " + dest);
            }
            catch (Exception ex)
            {
                LoggerService.Warning("GenerationService",
                    "Could not write the run log to the output folder: " + ex.Message);
            }
        }

        /// <summary>
        /// This run's own folder: &lt;OutputFolder&gt;\&lt;Work Order&gt;. The output root is the
        /// folder the operator picked for this run (settings.OutputFolder is overwritten with it
        /// before generation) or, if they picked none, the settings.json OutputFolder. The
        /// subfolder is named by the UI Work Order field so a machine is found by its WO; it
        /// falls back to the assembly number, then the root, so a file is never lost. Every file
        /// the run produces lives under here, one machine = one self-contained folder.
        /// </summary>
        private static string AssemblyFolder(GenerationContext context)
        {
            string root = context.Settings.OutputFolder ?? string.Empty;

            string name = SanitizeFolderName(context.Configuration?.WorkOrderNumber);
            if (string.IsNullOrWhiteSpace(name))
                name = context.AssemblyNumber;

            string folder =
                string.IsNullOrWhiteSpace(name)
                    ? root
                    : Path.Combine(root, name);

            Directory.CreateDirectory(folder);

            return folder;
        }

        /// <summary>
        /// Makes a string safe to use as a folder name: trims it and replaces any character
        /// that is illegal in a file name with '_'. Returns null for blank input.
        /// </summary>
        private static string SanitizeFolderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            string cleaned = name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                cleaned = cleaned.Replace(c, '_');

            return cleaned;
        }

        /// <summary>
        /// Where this run's change parts and change assemblies are written:
        /// &lt;OutputFolder&gt;\&lt;AssemblyNumber&gt;\changeparts - beside the assembly
        /// they belong to, not mixed in with it.
        /// </summary>
        private static string ChangePartsFolder(GenerationContext context)
        {
            string folder = Path.Combine(AssemblyFolder(context), "changeparts");

            Directory.CreateDirectory(folder);

            return folder;
        }

        /// <summary>
        /// A filesystem-safe per-size subfolder name so each vial size gets its own folder,
        /// e.g. "2 ml" -&gt; "2ml", "2.5 ml" -&gt; "2.5ml". Blank falls back to "unsized".
        /// </summary>
        private static string SizeFolderName(string vialSize)
        {
            string s = (vialSize ?? string.Empty).Trim().Replace(" ", string.Empty);

            foreach (char c in Path.GetInvalidFileNameChars())
                s = s.Replace(c.ToString(), string.Empty);

            return s.Length == 0 ? "unsized" : s;
        }

        /// <summary>
        /// Change parts for a STANDARD vial, in a per-SIZE subfolder:
        /// &lt;OutputFolder&gt;\&lt;AssemblyNumber&gt;\changeparts\standard\&lt;size&gt; (e.g. ...\standard\2ml).
        /// </summary>
        private static string StandardChangePartsFolder(GenerationContext context, string vialSize)
        {
            string folder = Path.Combine(ChangePartsFolder(context), "standard", SizeFolderName(vialSize));

            Directory.CreateDirectory(folder);

            return folder;
        }

        /// <summary>
        /// Change parts for a NON-STANDARD vial, in a per-SIZE subfolder:
        /// &lt;OutputFolder&gt;\&lt;AssemblyNumber&gt;\changeparts\non standard\&lt;size&gt; (e.g. ...\non standard\10ml).
        /// </summary>
        private static string NonStandardChangePartsFolder(GenerationContext context, string vialSize)
        {
            string folder = Path.Combine(ChangePartsFolder(context), "non standard", SizeFolderName(vialSize));

            Directory.CreateDirectory(folder);

            return folder;
        }

        /// <summary>
        /// 'Only machine' mode: mark every CHANGE PART as skipped so the module engine mounts
        /// none of them into the master - and therefore none reaches the packed output folder.
        /// Excludes (1) the starwheel change-part sheets (SW turntable/conveyor changeparts,
        /// VialDriven="Changeparts"), and (2) the turntable GUIDE change parts (band-driven
        /// rows that mate onto MRC-TTSA or carry a TTGUIDE child coordinate) plus the guide
        /// files auto-inserted for them. Grippers and spray nozzles are NOT change parts and
        /// stay. Both directions. Phase 3B already skipped BUILDING change parts; this stops
        /// the engine MOUNTING the ones that come straight from the library.
        /// </summary>
        private void ExcludeChangePartsFromMachine(GenerationContext context)
        {
            foreach (ModulePlan plan in context.ModulePlans)
            {
                // 1) A whole starwheel change-part sheet.
                if (string.Equals(plan.VialDriven, "Changeparts", StringComparison.OrdinalIgnoreCase))
                {
                    int m = 0, ins = 0;
                    foreach (MateRow mate in plan.Mates)
                        if (!mate.Skipped) { mate.Skipped = true; m++; }
                    foreach (InsertItem it in plan.Inserts)
                        if (!it.Skipped) { it.Skipped = true; ins++; }
                    plan.ChangePartBuilds.Clear();

                    LoggerService.Log("GenerationService",
                        $"ONLY MACHINE: excluding change-part sheet '{plan.SheetName}' " +
                        $"({m} mate(s) + {ins} insert(s) skipped) - not mounted, not in output.");
                    continue;
                }

                // 2) Turntable GUIDE change parts inside an otherwise-kept sheet (e.g. Turntable).
                var guideCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (MateRow mate in plan.Mates)
                {
                    if (mate.Skipped)
                        continue;

                    bool isGuide =
                        string.Equals(mate.ParentCoordinate, "MRC-TTSA", StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(mate.ChildCoordinate) &&
                         mate.ChildCoordinate.IndexOf("TTGUIDE", StringComparison.OrdinalIgnoreCase) >= 0);

                    if (!isGuide)
                        continue;

                    mate.Skipped = true;
                    if (!string.IsNullOrWhiteSpace(mate.ChildCode))
                        guideCodes.Add(mate.ChildCode);
                }

                if (guideCodes.Count == 0)
                    continue;

                int gi = 0;
                foreach (InsertItem it in plan.Inserts)
                    if (!it.Skipped && it.PartCode != null && guideCodes.Contains(it.PartCode))
                    { it.Skipped = true; gi++; }

                plan.GuideBandVialSizes.Clear();

                LoggerService.Log("GenerationService",
                    $"ONLY MACHINE: excluding {guideCodes.Count} turntable guide change part(s) from " +
                    $"'{plan.SheetName}' ({gi} insert(s) skipped) - not mounted, not in output.");
            }
        }

        /// <summary>
        /// True when a vial-size label denotes 2 ml ("2 ml", "2ml", "2.0 ml"). Reads the leading
        /// number so trailing text / spacing does not matter. Used to suppress the 2-ml-only
        /// change-part feature.
        /// </summary>
        private static bool VialSizeIs2ml(string vialSize)
        {
            if (string.IsNullOrWhiteSpace(vialSize))
                return false;

            var m = System.Text.RegularExpressions.Regex.Match(vialSize, @"-?\d+(\.\d+)?");
            double v;
            return m.Success && double.TryParse(m.Value, out v) && Math.Abs(v - 2.0) < 0.001;
        }

        /// <summary>
        /// Finds a guide's file in the folder the sheet gives for it (Excel col L) by its part
        /// code (col I). Tries .SLDASM first (a guide is normally an assembly) then .SLDPRT.
        /// Returns null if the folder is missing or holds no such file.
        /// </summary>
        private static string ResolveGuideFile(string sheetFolder, string partCode)
        {
            if (string.IsNullOrWhiteSpace(sheetFolder) ||
                string.IsNullOrWhiteSpace(partCode) ||
                !Directory.Exists(sheetFolder))
                return null;

            foreach (string ext in new[] { ".SLDASM", ".sldasm", ".SLDPRT", ".sldprt" })
            {
                string candidate = Path.Combine(sheetFolder, partCode + ext);
                if (File.Exists(candidate))
                    return candidate;
            }

            return null;
        }

        /// <summary>
        /// Per-vial folder for the turntable GUIDE change parts, under changeparts:
        /// &lt;OutputFolder&gt;\&lt;AssemblyNumber&gt;\changeparts\Turntable guide change parts\&lt;size&gt;
        /// (e.g. ...\changeparts\Turntable guide change parts\2ml). A deliverable holding each
        /// fitted guide's assembly + parts + drawings with their ORIGINAL numbers.
        /// </summary>
        private static string GuideChangePartsFolder(GenerationContext context, string vialSize)
        {
            string folder = Path.Combine(
                ChangePartsFolder(context), "Turntable guide change parts", SizeFolderName(vialSize));

            Directory.CreateDirectory(folder);

            return folder;
        }

        /// <summary>
        /// Copies every fitted turntable guide into a per-selected-vial folder, numbers
        /// UNCHANGED (no rename), including its parts and drawings. Driven by the per-vial map
        /// the resolver captured (<see cref="ModulePlan.GuideBandVialSizes"/>): one copy per
        /// selected vial, so two vials that share a guide range each get their own copy. The
        /// guide's own library file (resolved when its band was auto-inserted) is the source.
        /// Best-effort: a failed copy is logged and never stops the run.
        /// </summary>
        private void CopyGuideChangePartsToVialFolders(GenerationContext context)
        {
            foreach (ModulePlan plan in context.ModulePlans)
            {
                if (plan.GuideBandVialSizes == null || plan.GuideBandVialSizes.Count == 0)
                    continue;

                foreach (KeyValuePair<string, List<string>> bandVials in plan.GuideBandVialSizes)
                {
                    GenerationCancellation.ThrowIfCancelled("guide change-part copy");

                    string sr = bandVials.Key;

                    // One copy per DISTINCT selected vial (the UI can list a size twice).
                    List<string> vialSizes = (bandVials.Value ?? new List<string>())
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    // The GUIDE mate row for this band. CRITICAL: match on the guide identity
                    // (mates onto MRC-TTSA / has a TTGUIDE child coordinate), NOT on ParentSr
                    // alone - the RH sheet reuses P1.2/P1.3/P1.4 for STRUCTURAL mates too, and
                    // those come first, so a bare Sr match would copy the top plate / whole 36"
                    // TT assembly instead of the guide.
                    MateRow guideRow = plan.Mates.FirstOrDefault(m =>
                        string.Equals(m.ParentSr, sr, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(m.ChildCode) &&
                        (string.Equals(m.ParentCoordinate, "MRC-TTSA", StringComparison.OrdinalIgnoreCase) ||
                         (!string.IsNullOrEmpty(m.ChildCoordinate) &&
                          m.ChildCoordinate.IndexOf("TTGUIDE", StringComparison.OrdinalIgnoreCase) >= 0)));

                    if (guideRow == null)
                        continue;

                    // The guide's source file comes from the guide row's OWN folder column
                    // (Excel col L, rows 28-31) + its part code (col I) - the guide's real
                    // library folder (…\Add-on parts\Turntable guide change parts\<range>). Fall
                    // back to the insert's resolved path only if the sheet folder doesn't hold it.
                    string guidePath = ResolveGuideFile(guideRow.ChildFolder, guideRow.ChildCode);

                    if (string.IsNullOrEmpty(guidePath))
                    {
                        InsertItem ins = plan.Inserts.FirstOrDefault(i =>
                            string.Equals(i.PartCode, guideRow.ChildCode, StringComparison.OrdinalIgnoreCase));
                        guidePath = (ins != null && ins.FileFound) ? ins.ResolvedPath : null;
                    }

                    if (string.IsNullOrEmpty(guidePath) || !File.Exists(guidePath))
                    {
                        LoggerService.Warning("GenerationService",
                            $"Guide change part {sr} '{guideRow.ChildCode}': not found in its sheet folder " +
                            $"(col L '{guideRow.ChildFolder}') or anywhere resolved; skipping the per-vial copy " +
                            "(the master still mounts it).");
                        continue;
                    }

                    LoggerService.Log("GenerationService",
                        $"Guide change part {sr} source: '{guidePath}' (from sheet col L folder).");

                    foreach (string size in vialSizes)
                    {
                        string folder = GuideChangePartsFolder(context, size);

                        string newTop, newDrw;
                        if (_solidWorksService.RunPackAndGoKeepNames(guidePath, folder, out newTop, out newDrw))
                        {
                            LoggerService.Log("GenerationService",
                                $"Guide change part '{guideRow.ChildCode}' ({sr}) copied for vial '{size}' -> " +
                                $"'{folder}' (numbers preserved" +
                                (string.IsNullOrEmpty(newDrw) ? ", NO drawing found beside it)." : " + drawing)."));

                            if (PdmEnabled(context))
                                AddToVaultAndReHide(newTop);
                        }
                        else
                        {
                            LoggerService.Warning("GenerationService",
                                $"Guide change part '{guideRow.ChildCode}' ({sr}) could not be copied for vial " +
                                $"'{size}' into '{folder}'.");
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Where a DRIVEN VARIANT (e.g. the ceiling-height blower) and its renumbered chain are
        /// written: &lt;...&gt;\changeparts\driven variants\&lt;field&gt; (e.g. ...\driven variants\CeilingHeight),
        /// so they sit in their own folder instead of loose in the changeparts root. The insert
        /// later uses the stored absolute path, so grouping them here does not affect mounting.
        /// </summary>
        private static string DrivenVariantFolder(GenerationContext context, ModulePlan plan)
        {
            // Deliverable folder placed DIRECTLY in the WO folder (not under
            // changeparts\driven variants), named for the PART the variant is - the
            // ceiling-height driven variant IS the exhaust blower assembly.
            string name = DrivenVariantFolderName(plan != null ? plan.Field : null);

            string folder = Path.Combine(AssemblyFolder(context), name);

            Directory.CreateDirectory(folder);

            return folder;
        }

        /// <summary>
        /// The deliverable folder name for a driven variant. The only driven variant today is
        /// the ceiling-height exhaust blower, which is filed as 'Exhaust blower assembly'
        /// rather than by the driving field ('CeilingHeight'). Any other field falls back to
        /// its size-folder name.
        /// </summary>
        private static string DrivenVariantFolderName(string field)
        {
            if (string.Equals(field, "CeilingHeight", StringComparison.OrdinalIgnoreCase))
                return "Exhaust blower assembly";

            string f = SizeFolderName(field);
            return string.IsNullOrEmpty(f) || f == "unsized" ? "misc" : f;
        }

        /// <summary>
        /// The short vial-category tag written to the 'Vial category short' custom property of a
        /// non-standard change part, from the UI vial type: Tubular -&gt; "(T)", Moulded -&gt; "(M)".
        /// Matches on a substring so it works whether the value arrives as "Tubular"/"TUBULAR" etc.
        /// (accepts the US spelling "molded" too). Returns null for anything else, so no property
        /// is written when the type is unknown.
        /// </summary>
        private static string VialCategoryShort(string vialType)
        {
            string t = (vialType ?? string.Empty).Trim();

            if (t.IndexOf("TUBULAR", StringComparison.OrdinalIgnoreCase) >= 0)
                return "(T)";

            if (t.IndexOf("MOULDED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t.IndexOf("MOLDED", StringComparison.OrdinalIgnoreCase) >= 0)
                return "(M)";

            return null;
        }

        /// <summary>
        /// The MAIN-ASSEMBLY (and drawing) name for a vial change part.
        ///
        /// NON-STANDARD change parts now carry ONLY their PDM number as the file name
        /// (2026-08-27, per user): the number is authoritative and unique from PDM, so the
        /// old "_&lt;size&gt;(ml)_nonstd" suffix is no longer wanted.
        ///
        /// STANDARD change parts keep the size-tagged name
        /// (&lt;newNumber&gt;_&lt;size&gt;(ml)_std, e.g. "101017100000567_2(ml)_std"). The inner
        /// PART always keeps the plain PDM number; the size is reduced to its numeric part
        /// ("2 ml" -> "2", "2.5 ml" -> "2.5").
        /// </summary>
        private static string VialAssemblyName(string newNumber, string vialSize, bool isStandard)
        {
            if (!isStandard)
                return newNumber;   // non-standard: plain PDM number, no suffix

            string token = SizeToken(vialSize);
            return $"{newNumber}_{token}(ml)_std";
        }

        /// <summary>The numeric part of a vial size cell ("2 ml" -> "2", "2.5 ml" -> "2.5").</summary>
        private static string SizeToken(string vialSize)
        {
            if (string.IsNullOrWhiteSpace(vialSize))
                return "0";

            var sb = new System.Text.StringBuilder();
            foreach (char c in vialSize)
            {
                if (char.IsDigit(c) || c == '.')
                    sb.Append(c);
            }

            string token = sb.ToString().Trim('.');
            return token.Length == 0 ? vialSize.Replace(" ", string.Empty).Trim() : token;
        }

        /// <summary>Spaceless, case-folded size for matching ("2 ml" == "2ml").</summary>
        private static string NormalizeSize(string size)
        {
            return (size ?? string.Empty).Replace(" ", string.Empty).Trim().ToLowerInvariant();
        }

        /// <summary>
        /// ROOT CAUSE + FIX for "Equation N not evaluated because dimension is read-only"
        /// when opening a generated change part.
        ///
        /// Pack and Go leaves its output WRITABLE (the log shows "read-only cleared on 0
        /// file(s)"), and the mid-build CHANGE PART verdict also sees the components
        /// writable - yet by the END of the run the component files are READ-ONLY on disk.
        /// That means SOLIDWORKS (the PDM add-in is loaded even when our PDM logic is off)
        /// RE-APPLIES the read-only attribute when the change parts are saved and closed. A
        /// read-only component has read-only dimensions, so the assembly's driving equations
        /// ("D1@..@&lt;part&gt;.Part = ...") cannot evaluate on the next open.
        ///
        /// Now that every document is closed, clear read-only on every generated change-part
        /// file (recursively: the driven-variant, standard and non-standard folders) so they
        /// open cleanly, and LOG which files had been re-marked - that list is the evidence.
        /// Offline path only; on a real PDM vault the files are legitimately read-only until
        /// checked out.
        /// </summary>
        private void EnsureChangePartsWritable(GenerationContext context)
        {
            try
            {
                string root = ChangePartsFolder(context);
                if (!Directory.Exists(root))
                    return;

                var reMarked = new List<string>();

                foreach (string file in Directory.GetFiles(root, "*.*", SearchOption.AllDirectories))
                {
                    string ext = (Path.GetExtension(file) ?? string.Empty).ToLowerInvariant();
                    if (ext != ".sldprt" && ext != ".sldasm" && ext != ".slddrw")
                        continue;

                    try
                    {
                        FileAttributes attrs = File.GetAttributes(file);
                        if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                        {
                            File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                            reMarked.Add(Path.GetFileName(file));
                        }
                    }
                    catch (Exception attrEx)
                    {
                        LoggerService.Warning("GenerationService",
                            "Could not clear read-only on " + file + ": " + attrEx.Message);
                    }
                }

                if (reMarked.Count > 0)
                {
                    LoggerService.Warning("GenerationService",
                        $">>> READ-ONLY ROOT CAUSE: {reMarked.Count} generated change-part file(s) were READ-ONLY " +
                        "on disk at the END of the run, even though Pack and Go left them writable and the mid-build " +
                        "CHANGE PART verdict saw them writable. So SOLIDWORKS / the loaded PDM add-in RE-APPLIED " +
                        "read-only when the change parts were saved & closed - that is what makes 'Equation N not " +
                        "evaluated because dimension is read-only' appear on open. Cleared them now so they open " +
                        "cleanly: " + string.Join(", ", reMarked) + ".");
                }
                else
                {
                    LoggerService.Log("GenerationService",
                        "Read-only final check: all generated change-part files are writable; nothing to clear.");
                }
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);
            }
        }

        private static bool SizeEquals(string a, string b)
        {
            return string.Equals(NormalizeSize(a), NormalizeSize(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Replaces a part code with its variant number across every module plan -
        /// inserts and BOTH sides of every mate row. Other modules mate to this
        /// assembly as a parent (e.g. the exhaust valve), so a child-only rename
        /// would break them.
        /// </summary>
        private static void RemapCodeEverywhere(GenerationContext context, string oldCode, string newCode)
        {
            int hits = 0;

            foreach (ModulePlan plan in context.ModulePlans)
            {
                foreach (InsertItem item in plan.Inserts)
                {
                    if (string.Equals(item.PartCode, oldCode, StringComparison.OrdinalIgnoreCase))
                    {
                        item.PartCode = newCode;
                        hits++;
                    }
                }

                foreach (MateRow mate in plan.Mates)
                {
                    if (string.Equals(mate.ParentCode, oldCode, StringComparison.OrdinalIgnoreCase))
                    {
                        mate.ParentCode = newCode;
                        hits++;
                    }

                    if (string.Equals(mate.ChildCode, oldCode, StringComparison.OrdinalIgnoreCase))
                    {
                        mate.ChildCode = newCode;
                        hits++;
                    }
                }
            }

            LoggerService.Log("GenerationService",
                $"Variant remap: '{oldCode}' -> '{newCode}' applied to {hits} plan reference(s).");
        }


        /// <summary>
        /// A new number for a change part/assembly: from PDM when enabled, otherwise a
        /// unique offline debug number (millisecond precision keeps successive calls apart).
        /// </summary>
        // Monotonic tie-breaker for offline numbers. Pack and Go asks for a number PER
        // COMPONENT in a tight loop - faster than the millisecond clock resolves - so a
        // bare timestamp handed the SAME string to every component and they overwrote each
        // other. The counter guarantees each offline number is unique regardless of timing.
        private static int _offlineChangeCounter;

        private string NextChangeNumber(GenerationContext context, string offlinePrefix)
        {
            // File type is encoded in the offline prefix: anything with "PART" is a part
            // (DBGPART / DBGSTDPART), everything else is an assembly (DBGASM / DBGCP / DBGSTD).
            bool isAssembly = offlinePrefix.IndexOf("PART", StringComparison.OrdinalIgnoreCase) < 0;

            return ComposeGeneratedNumber(context, isAssembly, offlinePrefix);
        }

        /// <summary>
        /// The number for a file this run GENERATES.
        ///   PDM on : the composed vault number [CustomCategory][ItemGroup][ModelSubGroup][serial]
        ///            e.g. 2 + 01 + 019 + 100002974 -> "201019100002974" for a custom 250H part.
        ///            Assemblies draw from the assembly serial scheme, parts from the part scheme.
        ///   PDM off: a unique local DBG debug number (unchanged offline behaviour).
        /// </summary>
        private string ComposeGeneratedNumber(GenerationContext context, bool isAssembly, string offlinePrefix)
        {
            if (!PdmEnabled(context))
            {
                int seq = System.Threading.Interlocked.Increment(ref _offlineChangeCounter);
                return offlinePrefix + DateTime.Now.ToString("yyyyMMddHHmmssfff") + seq.ToString("D4");
            }

            PartNumberingSettings pn = context.Settings?.PartNumbering ?? new PartNumberingSettings();
            string scheme = isAssembly ? pn.AssemblySerialScheme : pn.PartSerialScheme;

            string serial = _pdmService.GetNextSerial(scheme);
            if (string.IsNullOrWhiteSpace(serial))
                throw new Exception(
                    $"PDM returned an empty serial for scheme '{scheme}'. Check the scheme name against " +
                    "the 'Available PDM serial schemes' log line and fix Settings.json PartNumbering.");

            string model = context.Configuration?.Model;
            string subGroup = pn.SubGroupFor(model);

            if (string.IsNullOrWhiteSpace(subGroup))
                LoggerService.Warning("GenerationService",
                    $"No item sub group mapped for model '{model}' in Settings.json " +
                    "PartNumbering.ModelSubGroup; the composed number will OMIT it. Add the model to keep the format correct.");

            string number = pn.CustomCategory + pn.ItemGroup + subGroup + serial;

            LoggerService.Log("GenerationService",
                $"PDM number composed [{(isAssembly ? "assembly" : "part")}]: category '{pn.CustomCategory}' + " +
                $"group '{pn.ItemGroup}' + subgroup '{subGroup}' (model {model}) + serial '{serial}' " +
                $"[scheme '{scheme}'] = {number}");

            return number;
        }

        /// <summary>Extracts the first number from text like "3100 mm" or "3100".</summary>
        private static bool TryFirstNumber(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var m = System.Text.RegularExpressions.Regex.Match(text, @"-?\d+(\.\d+)?");
            return m.Success &&
                   double.TryParse(m.Value,
                       System.Globalization.NumberStyles.Any,
                       System.Globalization.CultureInfo.InvariantCulture,
                       out value);
        }

        /// <summary>
        /// Logs a boxed ###...### banner so each phase is obvious when scrolling - the same
        /// frame as the RUN CONFIGURATION header, so the whole log reads as clearly separated
        /// blocks.
        /// </summary>
        private static void Phase(string name)
        {
            // Every phase banner is a cancellation checkpoint, so a terminate request never has
            // to wait longer than the phase that is running.
            GenerationCancellation.ThrowIfCancelled(name);

            string bar = new string('#', 63);
            LoggerService.Log("GenerationService", bar);
            LoggerService.Log("GenerationService", bar);
            LoggerService.Log("GenerationService", "   " + name);
            LoggerService.Log("GenerationService", bar);
            LoggerService.Log("GenerationService", bar);
        }

        private GenerationResult ExecuteLafSkeletonDemo(GenerationContext context)
        {
            string reports = null;
            bool started = false;
            using (SystemSleep.KeepAwake("VLAF skeleton demo"))
            try
            {
                var settings = context.Settings;
                var cfg = context.Configuration;
                string wo = cfg.WorkOrderNumber;
                if (string.IsNullOrWhiteSpace(wo) || wo != wo.Trim() ||
                    wo.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || wo == "." || wo == ".." || wo.EndsWith("."))
                    throw new IOException("Invalid work order folder name.");
                if (string.IsNullOrWhiteSpace(settings.OutputFolder) || !File.Exists(settings.SourceAssemblyPath))
                    throw new IOException("Check output folder and master skeleton path in Settings.json.");
                if (PdmEnabled(context)) throw new InvalidOperationException("Disable PDM for the skeleton demo.");
                ProgressService.Report(5, "PHASE 1/15 - Calculating engineering parameters");
                var engineering = LafEngineeringService.Calculate(cfg);
                if (ConfigurationValidator.IsCfmOutsideLimits(engineering.AirflowCfm))
                {
                    if (ConfigurationValidator.EnforceCfmLimits)
                        throw new InvalidOperationException("Calculated airflow must be 200–2000 CFM.");
                    LoggerService.Warning("GenerationService", "CFM limits bypassed for demo: " + engineering.AirflowCfm);
                }
                if (!engineering.FilterSufficient)
                    LoggerService.Warning("GenerationService", "Insufficient filter area; generation allowed. Available / required (ft²): " +
                        engineering.AvailableFilterArea.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " / " +
                        engineering.RequiredFilterArea.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                LoggerService.Warning("GenerationService", "NUMBERED CAD DEMO: material and component options are not applied.");
                GenerationCancellation.ThrowIfCancelled("before number reservation");
                GenerateAssemblyNumber(context);
                string folder = Path.Combine(settings.OutputFolder, wo, context.AssemblyNumber);
                if (Directory.Exists(folder) || File.Exists(folder))
                    throw new IOException("Output already exists: " + folder);
                string finalCad = Path.Combine(folder, "Assemblies");
                string cad = Path.Combine(folder, "_Working");
                foreach (string name in new[] {"Assemblies","Drawings","PDF","STEP","DXF","Reports"})
                    Directory.CreateDirectory(Path.Combine(folder,name));
                reports = Path.Combine(folder,"Reports");
                ProgressService.Report(20, "PHASE 2/15 - Reserved assembly " + context.AssemblyNumber);
                GenerationCancellation.ThrowIfCancelled("before SolidWorks");
                ProgressService.Report(25, "PHASE 3/15 - Starting SolidWorks");
                StartSolidWorks(context);
                started = true;
                ProgressService.Report(35, "PHASE 4/15 - Copying master skeleton");
                string top, drawing;
                if (!_solidWorksService.RunPackAndGoKeepNames(settings.SourceAssemblyPath,cad,out top,out drawing,context.AssemblyNumber))
                    throw new IOException("Skeleton Pack and Go failed; see run log.");
                ProgressService.Report(50, "PHASE 5/15 - Verifying and rebuilding copied skeleton");
                GenerationCancellation.ThrowIfCancelled("after Pack and Go");
                _solidWorksService.VerifyAndRebuildLafCopy(top,cad);
                _solidWorksService.AuditLafDependencies(top,cad);
                GenerationCancellation.ThrowIfCancelled("before primary equations");
                var originalFilterDimensions = _solidWorksService.ReadLafFilterDimensions();
                var originalGeometry = _solidWorksService.CaptureLafGeometrySignatures();
                string iso = cfg.AirCleanlinessClass.Split(' ')[1];
                var primary = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase)
                {
                    {"workingwidth",engineering.WidthMm},
                    {"workingdepth",engineering.DepthMm},
                    {"workingheight",engineering.HeightMm},
                    {"workingsurfaceheight",engineering.SurfaceHeightMm},
                    {"aircleanlinessclass",double.Parse(iso,System.Globalization.CultureInfo.InvariantCulture)},
                    {"airflowvelocity",engineering.VelocityFpm},
                    {"airflowvolume",engineering.AirflowCfm}
                };
                ProgressService.Report(60,"PHASE 6/15 - Applying primary equations and rebuilding");
                // Each run starts from the original skeleton, retaining its original
                // count formulas for dimensions above the small-size threshold.
                bool smallWidth = engineering.WidthMm <= 609.6;
                bool smallDepth = engineering.DepthMm <= 609.6;
                primary.Add("fmhxspacing", smallWidth ? 50 : 150);
                primary.Add("fmhyspacing", smallDepth ? 50 : 110);
                if (smallWidth)
                {
                    primary.Add("mtholexcount", 2);
                    primary.Add("mtholebackxcount", 2);
                }
                if (smallDepth) primary.Add("mtholeycount", 2);
                LoggerService.Log("GenerationService", "Conditional hole rules: small width=" + smallWidth + ", small depth=" + smallDepth);
                _solidWorksService.ApplyLafPrimaryEquations(primary);
                _solidWorksService.AuditLafDependencies(top,cad);
                GenerationCancellation.ThrowIfCancelled("after rebuild");
                ProgressService.Report(70, "PHASE 7/15 - Inspecting components and reserving part numbers");
                var manufactured = _solidWorksService.ReadLafManufacturedParts();
                var updatedFilterDimensions = _solidWorksService.ReadLafFilterDimensions();
                var updatedGeometry = _solidWorksService.CaptureLafGeometrySignatures();
                var register = new LafNumberRegister(settings.NumberingRegisterExcel);
                int floor = 113; // Existing VLAF master BOM occupies 10104101–10104113.
                foreach (var number in manufactured.Values)
                    if (number.StartsWith("10104", StringComparison.Ordinal))
                        floor = Math.Max(floor, int.Parse(number.Substring(5), System.Globalization.CultureInfo.InvariantCulture));
                var rename = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                var finalNumbers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                string catalogFilterNumber = null;
                string catalogFilterPath = null;
                foreach (var part in manufactured.OrderBy(p => p.Value).ThenBy(p => p.Key))
                {
                    GenerationCancellation.ThrowIfCancelled("reserving part numbers");
                    // Master HEPA has a manufactured number, but is a custom bought-out filter.
                    bool filter = part.Value == "10104113";
                    string before, after;
                    bool measured = originalGeometry.TryGetValue(part.Key, out before) && updatedGeometry.TryGetValue(part.Key, out after);
                    if (measured)
                        LoggerService.Log("GenerationService", "Bounding-box comparison: " + part.Key + " -> " +
                            (originalGeometry[part.Key] == updatedGeometry[part.Key] ? "same bounds; identity unproven" : "changed bounds"));
                    else
                        LoggerService.Warning("GenerationService", "Geometry comparison unavailable: " + part.Key);
                    bool unchangedFilter = filter && originalFilterDimensions != null && updatedFilterDimensions != null &&
                        originalFilterDimensions.Zip(updatedFilterDimensions, (oldValue, newValue) => Math.Abs(oldValue-newValue) <= 1.0).All(match => match);
                    if (unchangedFilter)
                    {
                        LoggerService.Log("GenerationService", "Filter dimensions unchanged within 1 mm; retaining master number " + part.Value);
                        continue;
                    }
                    string number = filter ? register.FindFilter(updatedFilterDimensions) : null;
                    bool reusedFilter = number != null;
                    if (!reusedFilter)
                        number = register.Reserve(false, filter ? 12 : 1, 4, wo, filter ? 99 : floor);
                    if (filter)
                    {
                        catalogFilterNumber = number;
                        catalogFilterPath = Path.Combine(finalCad, number + Path.GetExtension(part.Key));
                        if (reusedFilter)
                            LoggerService.Log("GenerationService", "Reusing filter number " + number + " from catalog; keeping isolated CAD copy.");
                    }
                    rename.Add(part.Key, number);
                    finalNumbers.Add(Path.Combine(finalCad, number + Path.GetExtension(part.Key)), number);
                    LoggerService.Log("GenerationService", "Renumber: " + part.Key + " -> " + number);
                }
                ProgressService.Report(78, "PHASE 8/15 - Saving modified working CAD");
                _solidWorksService.SaveLafDocuments(top,cad);
                _solidWorksService.CloseLafWorkingDocuments();
                GenerationCancellation.ThrowIfCancelled("before final Pack and Go");
                ProgressService.Report(82,"PHASE 9/15 - Packing numbered CAD");
                string finalTop, finalDrawing;
                if (!_solidWorksService.RunPackAndGoKeepNames(top,finalCad,out finalTop,out finalDrawing,context.AssemblyNumber,rename,Path.Combine(folder,"Drawings")))
                    throw new IOException("Final numbered Pack and Go failed.");
                _solidWorksService.VerifyAndRebuildLafCopy(finalTop,finalCad);
                foreach (var part in rename)
                    if (File.Exists(Path.Combine(finalCad,Path.GetFileName(part.Key))))
                        throw new IOException("Original manufactured filename remains in final pack: " + part.Key);
                finalNumbers.Add(finalTop,context.AssemblyNumber);
                GenerationCancellation.ThrowIfCancelled("before final CAD save");
                ProgressService.Report(86, "PHASE 10/15 - Saving and verifying final numbered CAD");
                _solidWorksService.SaveLafDocuments(finalTop,finalCad,finalNumbers);
                _solidWorksService.AuditLafDependencies(finalTop,finalCad);
                if (catalogFilterNumber != null)
                {
                    var savedFilterDimensions = _solidWorksService.ReadLafFilterDimensions(catalogFilterNumber);
                    if (savedFilterDimensions != null && updatedFilterDimensions != null &&
                        savedFilterDimensions.Zip(updatedFilterDimensions, (x,y) => Math.Abs(x-y) <= 0.01).All(match => match))
                        register.RecordFilter(catalogFilterNumber, savedFilterDimensions, catalogFilterPath);
                    else
                        LoggerService.Log("GenerationService", "WARNING: Final filter dimensions could not be verified; catalog not updated.");
                }
                top = finalTop;
                GenerationCancellation.ThrowIfCancelled("before drawing preparation");
                ProgressService.Report(90,"PHASE 11/15 - Preparing assembly drawing");
                double scaleDenominator = 10.0 + (20.0 / 3.0) * (
                    Math.Max(0, Math.Min(1, (engineering.WidthMm / 25.4 - 12) / 84)) +
                    Math.Max(0, Math.Min(1, (engineering.DepthMm / 25.4 - 12) / 48)) +
                    Math.Max(0, Math.Min(1, (engineering.HeightMm / 25.4 - 12) / 48)));
                scaleDenominator = Math.Round(scaleDenominator, 2, MidpointRounding.AwayFromZero);
                bool drawingReady = _solidWorksService.PrepareLafDrawing(finalDrawing, finalTop, wo, context.AssemblyNumber, cfg.CustomerName, scaleDenominator);
                string drawings = Path.Combine(folder,"Drawings");
                bool exportsReady = drawingReady;
                ProgressService.Report(92, "PHASE 12/15 - Exporting assembly PDF");
                if (drawingReady)
                    exportsReady = _solidWorksService.ExportLafFile(finalDrawing, Path.Combine(folder,"PDF",context.AssemblyNumber+".pdf"));
                // Inspect document-level properties on every generated part, independently of drawing availability.
                foreach (string partPath in Directory.GetFiles(finalCad,"*.sldprt")
                    .Where(path => !Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal)))
                {
                    GenerationCancellation.ThrowIfCancelled("part drawings and exports");
                    string number;
                    bool numbered = finalNumbers.TryGetValue(partPath,out number);
                    string baseName = Path.GetFileNameWithoutExtension(partPath);
                    ProgressService.Report(94, "PHASE 13/15 - Preparing part drawings and exports: " + baseName);
                    string partDrawing = Path.Combine(drawings,baseName+".slddrw");
                    bool ready = false;
                    try
                    {
                        bool step = _solidWorksService.LafPartExportRequested(partPath,"STEP GENERATION");
                        bool dxf = _solidWorksService.LafPartExportRequested(partPath,"DXF GENERATION");
                        if ((numbered || dxf) && File.Exists(partDrawing))
                        {
                            ready = _solidWorksService.PrepareLafDrawing(partDrawing,partPath,wo,baseName,cfg.CustomerName,1,false);
                            exportsReady &= ready;
                            if (ready && numbered)
                                exportsReady &= _solidWorksService.ExportLafFile(partDrawing,Path.Combine(folder,"PDF",baseName+".pdf"));
                        }
                        if (step)
                            exportsReady &= _solidWorksService.ExportLafFile(partPath,Path.Combine(folder,"STEP",baseName+".step"));
                        if (dxf)
                        {
                            if (ready)
                                exportsReady &= _solidWorksService.ExportLafFile(partDrawing,Path.Combine(folder,"DXF",baseName+".dxf"),true);
                            else
                            {
                                exportsReady = false;
                                LoggerService.Warning("GenerationService","DXF requested but drawing unavailable or unverified: "+partPath);
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        exportsReady = false;
                        LoggerService.Warning("GenerationService","Part export review: "+partPath+": "+ex.Message);
                    }
                }
                ProgressService.Report(96, "PHASE 14/15 - Saving configuration report");
                new ConfigurationExporter().Export(cfg,reports,"NumberedCadDemo_OptionsUnapplied",context.AssemblyNumber,System.Environment.UserName);
                ProgressService.Report(98, "PHASE 15/15 - Verifying references and cleaning temporary CAD");
                GenerationCancellation.ThrowIfCancelled("before temporary CAD cleanup");
                _solidWorksService.CloseLafWorkingDocuments();
                _solidWorksService.VerifyAndRebuildLafCopy(finalTop,finalCad);
                _solidWorksService.AuditLafDependencies(finalTop,finalCad);
                _solidWorksService.AuditLafDrawingFiles(drawings,finalCad);
                GenerationCancellation.ThrowIfCancelled("before deleting temporary CAD");
                if (exportsReady)
                {
                    if (Directory.Exists(cad)) Directory.Delete(cad,true);
                    LoggerService.Log("GenerationService","Temporary working CAD removed: "+cad);
                }
                else LoggerService.Warning("GenerationService","Drawing/export review required; temporary CAD retained.");
                LoggerService.Log("GenerationService","Numbered CAD saved: " + top);
                ProgressService.Report(100,"Numbered CAD saved; review SolidWorks");
                context.Result.Success = true;
                context.Result.Message = "Equations applied, manufactured parts renumbered and CAD saved. " + (exportsReady ? "Drawing/export processing complete. " : "Drawing/export warnings; review log. ") + "Material and component options NOT applied. SolidWorks left open for inspection: " + top;
                return context.Result;
            }
            catch (OperationCanceledException)
            {
                if (started) _solidWorksService.CloseSolidWorks();
                return new GenerationResult { Success = false, Message = "Skeleton demo cancelled; reserved number retained." };
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService",ex);
                return new GenerationResult { Success = false, Message = ex.Message, Exception = ex };
            }
            finally
            {
                if (reports != null)
                {
                    try { File.Copy(LoggerService.CurrentLogFile,Path.Combine(reports, "Generation report- " + context.Configuration.WorkOrderNumber + ".log"),false); }
                    catch (Exception ex) { LoggerService.Warning("GenerationService","Could not copy run log: " + ex.Message); }
                }
            }
        }

        public GenerationResult Execute(
    AppSettings settings,
    MachineConfiguration configuration,
    List<VialSelectionModel> vials,
    GenerationType generationType)
        {
            // Each run gets its OWN timestamped log file (Logs\yyyy-MM-dd_HH-mm-ss.log next to the
            // exe) instead of appending to a shared per-day file, so one run's log is easy to find.
            LoggerService.BeginRunLog();

            // Clear any terminate request left over from a previous run, or this one would stop
            // the moment it reached its first checkpoint.
            GenerationCancellation.Reset();

            var context = new GenerationContext
            {
                Settings = settings,
                Configuration = configuration,
                Vials = vials,
                GenerationType = generationType
            };

            if (string.Equals(configuration?.Model, "VLAF", StringComparison.OrdinalIgnoreCase))
                return ExecuteLafSkeletonDemo(context);

            // Remember where THIS run starts in the shared daily log, so at the end we can copy
            // just this run's slice into the output folder as <name>.log (next to <name>.json).
            long runLogStartOffset = CurrentDailyLogLength();

            // Record WHERE the three config JSONs are read from (all next to the exe) and whether
            // each is present - so a wrong/old deployment is obvious from the run's own log.
            LogConfigSources();

            // A clear header block up top: which model/direction/mode, and the exact master
            // assembly + workbook + output folder this run will use (resolved the same way the
            // run itself resolves them, so it reflects any per-model variant like 400H).
            LogRunHeader(context);

            // Make the vial selection visible to the module rules in
            // configurator.json (jacking assembly, and later the turntable
            // guides / grippers). The rules read it via ModuleResolver.
            if (configuration != null)
            {
                configuration.SelectedVials =
                    (vials ?? new List<VialSelectionModel>())
                        .Where(v => v != null && !string.IsNullOrWhiteSpace(v.Size))
                        .ToList();

                configuration.VialSizes =
                    configuration.SelectedVials
                        .Select(v => v.Size)
                        .ToList();

                LoggerService.Log("GenerationService",
                    "Vial sizes selected: " +
                    (configuration.VialSizes.Count == 0
                        ? "(none)"
                        : string.Join(", ", configuration.VialSizes)));

                foreach (VialSelectionModel v in configuration.SelectedVials)
                {
                    LoggerService.Log("GenerationService",
                        $"   VIAL {v.Size} | category '{v.Category}' | " +
                        $"{(v.IsStandardVial ? "standard" : "NON-STANDARD")} | " +
                        $"type={v.Type} body={v.BodyDia} neck={v.NeckDia} " +
                        $"total-h={v.TotalHeight} shoulder-h={v.ShoulderHeight}");
                }
            }


            // Keep Windows awake for the whole run: a sleep mid-build can drop a live
            // SolidWorks/PDM COM operation and corrupt/abort the run. Released on every exit path
            // (success, terminate, failure) because the using wraps the entire try/catch below.
            using (SystemSleep.KeepAwake("INN generation run"))
            try
            {

                LogBuildStamp();

                LoggerService.Log("GenerationService", "Generation Started");

                //====================================================
                Phase("PHASE 1/5  -  READ EXCEL & BUILD PLAN  (business logic)");
                //====================================================

                // Stop early with a clear message if the workbook is open in Excel.
                NotifyIfExcelOpen(context);

                // Dry run first: log the full module plan (folders, files, mates) from
                // Excel before touching SolidWorks or PDM. Never blocks generation.
                BuildModulePlan(context);

                //====================================================
                Phase("PHASE 2/5  -  PDM LOGIN & ASSEMBLY NUMBER  (PDM)");
                //====================================================

                if (PdmEnabled(context))
                {
                    LoggerService.Log("GenerationService", "Logging into PDM...");

                    LoginToPdm(context);

                    LoggerService.Log("GenerationService", "PDM Login Successful");
                }
                else
                {
                    LoggerService.Warning("GenerationService",
                        "PDM disabled (UsePdm=false). Running offline: no login, no check-in.");
                }

                ProgressService.Report(5, "Logged into PDM");

                GenerateAssemblyNumber(context);

                LoggerService.Log("GenerationService", "Assembly Number : " + context.AssemblyNumber);

                ProgressService.Report(
                    10,
                    "Assembly Number Generated");

                CreateCustomerFolder(context);

                LoggerService.Log("GenerationService", $"Customer Folder = {context.CustomerFolder}");

                ProgressService.Report(
                    20,
                    "Customer Folder Created");

                //====================================================
                Phase("PHASE 3/5  -  SOLIDWORKS: OPEN MASTER & SAVE-AS  (SolidWorks)");
                //====================================================

                StartSolidWorks(context);

                LoggerService.Log(
                    "GenerationService",
                    "SOLIDWORKS Started");

                ProgressService.Report(
                    30,
                    "Starting SOLIDWORKS");

                //====================================================
                Phase("PHASE 3b/5  -  PREPARE CHANGE PARTS  (SolidWorks)");
                //====================================================

                // "Select items to generate" (GeneratePopup): OnlyMachine skips the change-part
                // build and mounts the standard/library parts the sheets point to; OnlyChangeParts
                // builds the change parts then stops before the master; MachineWithChangeParts
                // does both (the original full flow).
                bool doChangeParts = context.GenerationType != GenerationType.OnlyMachine;
                bool doMachine = context.GenerationType != GenerationType.OnlyChangeParts;

                LoggerService.Log("GenerationService",
                    $">>> GENERATION MODE: {context.GenerationType} - change parts: " +
                    $"{(doChangeParts ? "BUILD" : "SKIP")}, master machine: {(doMachine ? "BUILD" : "SKIP")}.");

                // The "Rename skip" list is used by both the ceiling-height driven-variant renumber
                // and the change-part Pack and Go: bought-out parts (number starts '5') plus any
                // EXACT numbers on the sheet are never renamed/copied - they stay referenced from
                // the library (first-char '5' applies even when the sheet is absent). Load it once
                // for whatever Phase 3B runs below.
                string renameSkipExcel = ConfiguratorExcelFor(context);
                _solidWorksService.RenameSkipExactNumbers =
                    (!string.IsNullOrWhiteSpace(renameSkipExcel) && File.Exists(renameSkipExcel))
                        ? LAFConfigurator.Services.Configurator.SheetReader.ReadRenameSkip(renameSkipExcel,
                              LAFConfigurator.Services.Configurator.ModuleResolver.DirectionTagOf(context.Configuration?.ProductionDirection))
                        : new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

                // Ceiling-height DRIVEN VARIANT (the blower): a MACHINE feature, so run it whenever
                // the MASTER is built - 'Only machine' AND 'Machine with change parts'. Skipped only
                // for 'Only change parts' (there is no master to apply it to).
                if (doMachine)
                {
                    PrepareDrivenVariants(context);
                }
                else
                {
                    LoggerService.Log("GenerationService",
                        "GENERATION MODE 'Only change parts': skipping the ceiling-height driven " +
                        "variant (a machine feature, not a vial change part; no master to apply it to).");
                }

                // Vial CHANGE PARTS (non-standard + standard + per-vial guide folders): built for
                // the two change-part modes, skipped for 'Only machine'.
                if (doChangeParts)
                {
                    // Non-standard vials have no ready-made change part: build one from the
                    // skeleton (copy + parameterise + fit bolts), before the master is opened.
                    BuildNonStandardChangeParts(context);

                    // Standard vials: copy the catalogue change part to a new number under
                    // changeparts\standard\<size>, and re-point its mate row so the engine mounts
                    // the COPY instead of the standard-library file.
                    BuildStandardChangeParts(context);

                    // Turntable GUIDE change parts: copy each fitted guide (assembly + parts +
                    // drawings) into a per-vial folder, numbers UNCHANGED. A deliverable; the master
                    // still mounts the guide itself in Phase 4. Both directions.
                    CopyGuideChangePartsToVialFolders(context);
                }
                else
                {
                    LoggerService.Warning("GenerationService",
                        "GENERATION MODE 'Only machine': skipping vial change-part generation " +
                        "(non-standard + standard + guide folders); the module engine mounts the " +
                        "standard/library parts the sheets point to. The ceiling-height driven variant " +
                        "DID run above, so the master gets the correct ceiling height.");
                }

                if (doMachine)
                {
                    // Building many change parts (e.g. 20 std + 20 non-standard) leaves a large,
                    // resource-heavy SOLIDWORKS session; loading the big master on top of it then
                    // crashes SOLIDWORKS (RPC 0x800706BE 'call failed' / 0x800706BA 'server
                    // unavailable') mid-insert. Change parts are already saved to disk and the
                    // master mounts them from there, so restart SOLIDWORKS with a FRESH process
                    // before the master build to clear that accumulated memory. Only needed when
                    // change parts were actually built.
                    if (doChangeParts)
                        RestartSolidWorksForMaster(context);

                    OpenMasterAssembly(context);

                    SaveAsNewAssembly(context);

                    ReopenWorkingAssembly(context);

                    // 'Only machine' = the bare machine, NO change parts of any kind. Phase 3B
                    // already skipped BUILDING them; this also stops the module engine MOUNTING
                    // them, so no turntable guide and no SW turntable/conveyor change part reaches
                    // the master (and therefore none reaches the packed output folder). Both
                    // directions. 'Machine with change parts' leaves everything in.
                    if (!doChangeParts)
                        ExcludeChangePartsFromMachine(context);

                    //====================================================
                    Phase("PHASE 4/5  -  MODULE ENGINE: INSERT & MATE  (SolidWorks)");
                    //====================================================

                    RunModuleEngine(context);

                    // NOTE: driven variables are NOT applied here. Every change part is
                    // built in Phase 3b, before insert. The old post-insert path edited
                    // the STANDARD part inside the master and then saved copies that
                    // nothing referenced - it produced orphan files and a machine that
                    // still carried the standard value. Insert-and-mate is now the last
                    // step, exactly as intended.
                    ReportUnpreparedVariants(context);

                    // Repoint any out-of-vault (e.g. D:) reference the master carries from its
                    // template to the vault-library twin, so the master is C:-only before check-in.
                    RepointMasterIntoVault(context);

                    SaveAssembly(context);

                    _solidWorksService.CloseActiveDocument();
                }
                else
                {
                    LoggerService.Log("GenerationService",
                        "GENERATION MODE 'Only change parts': change parts built; skipping the master " +
                        "assembly (Phase 4 insert & mate).");
                }

                ReleaseSolidWorksReferences(context);

                _solidWorksService.CloseSolidWorks();

                //====================================================
                Phase("PHASE 5/5  -  SAVE & CHECK-IN  (PDM)");
                //====================================================

                if (doMachine)
                {
                    // Check in the master assembly - its change-part dependencies go in with it.
                    if (PdmEnabled(context))
                    {
                        if (!SolidWorksGenerationService.WaitForExclusiveAccess(
                                context.WorkingAssemblyPath,
                                TimeSpan.FromSeconds(60)))
                        {
                            throw new Exception(
                                "SOLIDWORKS did not release the assembly, so PDM cannot read it. " +
                                "Check-in aborted for " + context.WorkingAssemblyPath);
                        }

                        // Add-in-off, API-only path: add the master AND its generated dependencies
                        // (driven variant + change parts) to the vault, dependencies first, then
                        // check in. Replaces the single-master CheckIn that failed at AddSelection.
                        AddRunOutputToVaultAndCheckIn(context);
                    }
                    else
                    {
                        LoggerService.Warning("GenerationService",
                            "PDM disabled; skipping check-in. File left on disk: " + context.WorkingAssemblyPath);

                        // SOLIDWORKS (with the PDM add-in loaded) re-applies read-only to the
                        // packed change parts when they are saved/closed, which breaks their
                        // driving equations on the next open. Now that every document is closed,
                        // clear it so the change parts open cleanly.
                        EnsureChangePartsWritable(context);
                    }
                }
                else
                {
                    // 'Only change parts': there is no master - check in the change parts themselves.
                    if (PdmEnabled(context))
                    {
                        CheckInChangeParts(context);
                    }
                    else
                    {
                        LoggerService.Warning("GenerationService",
                            "PDM disabled; skipping change-part check-in. Files left on disk under the " +
                            "'changeparts' folder.");

                        EnsureChangePartsWritable(context);
                    }
                }

                // Write the chosen configuration (every UI field, the vials, the mode, when/who/
                // which number) as a JSON beside the generated machine in the output folder, the
                // Work Order Summary PDF next to it, and this run's log slice as <name>.log
                // (same base name). The work order database is a central register, so that one
                // goes to its own fixed path from Settings.json rather than the output folder.
                WriteConfigurationJson(context);
                WriteWorkOrderSummary(context);
                WriteBom(context);
                WriteWorkOrderDatabaseRow(context);
                WriteRunLog(context, runLogStartOffset);

                // Add the non-CAD work-order deliverables (config JSON, Work Order Summary PDF,
                // BOM, and this run's log) to the vault too. The CAD files went in during check-in;
                // the central WO database lives outside the output folder and is NOT added here.
                AddDeliverablesToVault(context);

                context.Result.Success = true;
                context.Result.Message =
                    doMachine
                        ? (doChangeParts
                            ? "Generation completed: machine + change parts."
                            : "Generation completed: machine only (change-part build skipped).")
                        : "Generation completed: change parts only (master assembly skipped).";

                return context.Result;
            }
            catch (OperationCanceledException cancelled)
            {
                // The message carries WHICH checkpoint stopped the run ("... (at <where>)").
                // Losing it would leave the log saying only that the run ended.
                LoggerService.Section("GenerationService",
                    "GENERATION TERMINATED BY THE OPERATOR",
                    cancelled.Message);

                LoggerService.Warning("GenerationService",
                    "Stopped at the first checkpoint after the request. Whatever was already " +
                    "written to the output folder is left on disk, but nothing was checked in, " +
                    "and NO work order summary or work order database row was written - a " +
                    "terminated run is incomplete and must not enter the register. Only this " +
                    "run's log is saved.");

                // Same cleanup as a failure: an abandoned run must not leave SOLIDWORKS alive,
                // or the next Generate collides with it.
                try { _solidWorksService.CloseSolidWorks(); }
                catch (Exception closeEx)
                {
                    LoggerService.Warning("GenerationService",
                        "Cleanup after terminate: closing SOLIDWORKS threw: " + closeEx.Message);
                }

                WriteRunLog(context, runLogStartOffset);

                return new GenerationResult
                {
                    Success = false,
                    Message = "Generation terminated by the operator."
                };
            }
            catch (Exception ex)
            {
                LoggerService.Error(
                    "GenerationService",
                    ex);

                // A FAILED run must NOT leave its SOLIDWORKS process alive - otherwise it piles up
                // and the next Generate collides with it. Close it (which force-kills our PID).
                try { _solidWorksService.CloseSolidWorks(); }
                catch (Exception closeEx)
                {
                    LoggerService.Warning("GenerationService",
                        "Cleanup after failure: closing SOLIDWORKS threw: " + closeEx.Message);
                }

                // A FAILED run's log is the most useful one - still drop it into the output
                // folder (best-effort) so it sits next to whatever partial output exists.
                WriteRunLog(context, runLogStartOffset);

                return new GenerationResult
                {
                    Success = false,
                    Message = ex.Message,
                    Exception = ex
                };
            }
        }

    }
}



