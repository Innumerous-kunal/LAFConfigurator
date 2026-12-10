using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LAFConfigurator.Models
{
    public class AppSettings
    {
        public PdmSettings PDM { get; set; }

        // Workbook that drives the module engine (e.g. MRC-LR.xlsx) - LH to RH (default).
        public string ConfiguratorExcel { get; set; }

        // The RH-to-LH workbook. Used when ProductionDirection is "RH to LH"; if empty,
        // ConfiguratorExcel is used for both directions.
        public string ConfiguratorExcelRHtoLH { get; set; }

        public string OutputFolder { get; set; }
        public string NumberingRegisterExcel { get; set; }
        public string EngineeringExcel { get; set; }

        // The central Work Order Database workbook. Every run appends one row per vial to its
        // "Database" sheet. This path is FIXED - the run never changes it, unlike OutputFolder.
        public string WorkOrderDatabaseExcel { get; set; }

        // The BOM SKELETON workbook - the database this run's BOM is assembled FROM. Like
        // WorkOrderDatabaseExcel this path is fixed and is never written to: its "Skeleton"
        // sheet plus one sheet per selected option are copied into a NEW workbook in the run's
        // output folder. Per model/direction, so MachineVariants can override it.
        public string BomSkeletonExcel { get; set; }

        // Master TEMPLATE assembly for LH to RH (the default direction).
        public string SourceAssemblyPath { get; set; }

        // Master TEMPLATE assembly for RH to LH. Used when ProductionDirection is "RH to LH";
        // if empty, SourceAssemblyPath is used for both directions.
        public string SourceAssemblyPathRHtoLH { get; set; }

        // Per-MODEL overrides (e.g. 400H) of the workbook AND master template. Each entry is
        // matched by Model (+ optional ProductionDirection). When one matches the run, its
        // ConfiguratorExcel/SourceAssemblyPath are used instead of the direction fields above,
        // which stay the default (250H). A 400H master already has its infeed mechanism built
        // in, so its workbook has no Turntable/Conveyor infeed sheet - the engine just skips
        // those modules. See GenerationService.SourceAssemblyFor / ConfiguratorExcelFor.
        public List<MachineVariant> MachineVariants { get; set; } = new List<MachineVariant>();

        public string TurntableAssemblyPath { get; set; }

        public string ConveyorAssemblyPath { get; set; }

        // Absent or false = short log (banners, headers, summaries, warnings, errors).
        // true = verbose: also write every per-item line (inserts, mates, bolts).
        public bool VerboseLog { get; set; }

        // Absent or false = run SOLIDWORKS HIDDEN (no window) during generation - faster and
        // no flashing UI. true = show the SOLIDWORKS window (useful for watching / debugging).
        public bool ShowSolidWorks { get; set; }

        // Restart SOLIDWORKS with a fresh process after every N change parts built in Phase 3b,
        // so a big run (e.g. 20 vials) does not accumulate enough session state to crash SOLIDWORKS
        // mid-phase (RPC 0x800706BE / 0x800706BA). Change parts are saved to disk before the next,
        // so a mid-phase restart is safe. Absent/0/negative = the built-in default (6). Set higher
        // to restart less often, or 1 to restart after every change part.
        public int? ChangePartsPerSolidWorksRestart { get; set; }

        // How the PDM number for every GENERATED file is composed. Absent = the defaults below.
        public PartNumberingSettings PartNumbering { get; set; } = new PartNumberingSettings();
    }

    /// <summary>
    /// Builds the number for a file this run generates:
    ///   [CustomCategory][ItemGroup][ModelSubGroup][PDM serial]
    /// e.g. 2 + 01 + 019 + 100002974 = "201019100002974" for a custom 250H part. The app
    /// prepends the first three segments to the bare serial PDM's GenerateSerNo returns.
    /// Everything the app generates is a custom VARIANT, so CustomCategory is used for all of
    /// them; standard library parts keep their own numbers and are never renumbered.
    /// All values live in Settings.json so a new machine/model needs no code change.
    /// </summary>
    public class PartNumberingSettings
    {
        // Category digit. "1" = standard, "2" = custom. Generated files are all custom -> "2".
        public string CustomCategory { get; set; } = "2";

        // Item group. "01" = washing machine.
        public string ItemGroup { get; set; } = "01";

        // PDM serial-number scheme names, passed to GenerateSerNo. Assemblies (.SLDASM) draw
        // from the assembly scheme, parts (.SLDPRT) from the part scheme. If a name is wrong
        // the run logs every scheme the vault actually offers (LogAvailableSerialSchemes).
        public string AssemblySerialScheme { get; set; } = "ASSEMBLY NUMBER";
        public string PartSerialScheme { get; set; } = "PART NUMBER";

        // Model -> 3-digit item sub group (e.g. 120H=017, 250H=019, 400H=018). Editable per
        // machine via Settings.json; this default keeps it working if the JSON omits the block.
        // An unmapped model is warned and the sub group is omitted from the number.
        public Dictionary<string, string> ModelSubGroup { get; set; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "120H", "017" },
                { "250H", "019" },
                { "400H", "018" },
            };

        /// <summary>The 3-digit sub group for a model, or "" (the caller warns) when unmapped.</summary>
        public string SubGroupFor(string model)
        {
            if (ModelSubGroup == null || string.IsNullOrWhiteSpace(model))
                return string.Empty;

            foreach (var kv in ModelSubGroup)
                if (string.Equals(kv.Key, model.Trim(), StringComparison.OrdinalIgnoreCase))
                    return kv.Value ?? string.Empty;

            return string.Empty;
        }
    }

    // One model-specific machine build: which workbook drives it and which master template
    // it starts from. Matched by Model, and by ProductionDirection when that is set (blank =
    // any direction). Lets a new model like 400H be added entirely from settings.json.
    public class MachineVariant
    {
        public string Model { get; set; }                // e.g. "400H"; matched case-insensitively
        public string ProductionDirection { get; set; }  // "LH to RH" / "RH to LH"; blank = any
        public string ConfiguratorExcel { get; set; }    // the workbook for this model (+ direction)
        public string SourceAssemblyPath { get; set; }   // the master template for this model (+ direction)
    }

    public class PdmSettings
    {
        public string VaultName { get; set; }

        public string UserName { get; set; }

        public string Password { get; set; }

        public bool UseAutoLogin { get; set; }

        // Master switch. Absent or true = full PDM (login, number, check-in).
        // false = offline debug: skip all PDM, use a local assembly number.
        public bool? UsePdm { get; set; }

        // Whether to load the SOLIDWORKS PDM add-in into the automation session. Absent/false =
        // do NOT load it: the add-in raises modal "not checked out" / "add to vault" dialogs on
        // the vault-file operations the copy-first driven-variant / change-part flow performs,
        // which hang an unattended run. PDM number generation (GenerateSerNo) does NOT need the
        // add-in. Set true only to reinstate the old add-in-driven vault behaviour.
        public bool? LoadAddIn { get; set; }

        // Whether to repoint out-of-vault (e.g. D:) references in generated files to the C: vault
        // twin. Absent/true = repoint (needed while the source CADs still reference a D: library).
        // ReplaceComponents on the big master is SLOW, so once the source assemblies + master
        // template are re-pathed to the C: vault (no D: references left), set this FALSE to skip
        // the repoint entirely and cut minutes off every run. This is the MASTER switch: false
        // disables BOTH the change-part and the master repoint.
        public bool? RepointToVault { get; set; }

        // Fine-grained override for JUST the master (main-assembly) repoint - by far the slowest
        // one (ReplaceComponents of every out-of-vault reference on the 1700+ component master).
        // Absent/true = repoint the master as usual. Set FALSE once the master template resolves
        // all its references from the C: vault (no D: references) to skip that ~30-min pass while
        // still leaving the cheap change-part repoint on as a safety net. Ignored when
        // RepointToVault is false (that already turns everything off).
        public bool? RepointMasterToVault { get; set; }
    }

}