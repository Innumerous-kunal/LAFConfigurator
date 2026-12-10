using System;
using System.Collections.Generic;

namespace LAFConfigurator.Models
{
    //==========================================================
    // Neutral, machine-independent representation of ONE sheet.
    // Produced by SheetReader, consumed by the module engine.
    // Nothing in here knows about NKRVW or any specific machine.
    //==========================================================

    /// <summary>
    /// One row of the top "Parts to be inserted (in order)" block.
    /// </summary>
    public class InsertItem
    {
        public int Order { get; set; }              // Sr number (1, 2, 3 ...)
        public string PartCode { get; set; }        // file name without extension
        public int ExcelRow { get; set; }           // for logging

        // Folder path taken from the Excel mate block for this part, tried first.
        public string ExcelFolder { get; set; }

        // Filled in by the planner once the folder is resolved.
        public string ResolvedPath { get; set; }    // full path to the file, or null
        public bool FileFound { get; set; }

        // True when excluded by SkipInserts - the sheet lists several alternatives
        // and this run wants a different one (e.g. the 250ml jacking assembly).
        public bool Skipped { get; set; }

        // Set when this insert is a generated VARIANT that supersedes a standard
        // assembly (e.g. the ceiling-height blower). If the master already
        // contains that standard assembly, it must be REPLACED by this file -
        // inserting as well would leave two blowers, and the original (unchanged)
        // one is the one you would see.
        public string ReplacesCode { get; set; }
    }

    /// <summary>
    /// One row of the bottom "Parent | Child" mate block.
    /// The mate is: parent coordinate  &lt;-&gt;  child coordinate.
    /// </summary>
    public class MateRow
    {
        public string ParentSr { get; set; }        // e.g. P1.5
        public string ParentSubassembly { get; set; }
        public string ParentCode { get; set; }      // col C
        public string ParentCoordinate { get; set; }// col E
        public string ParentFolder { get; set; }    // col F

        public string ChildSr { get; set; }         // e.g. C1.5
        public string ChildSubassembly { get; set; }
        public string ChildCode { get; set; }       // col I
        public string ChildCoordinate { get; set; } // col K
        public string ChildFolder { get; set; }     // col L

        public int ExcelRow { get; set; }           // for logging
        public bool Skipped { get; set; }           // true if excluded by SkipMates

        // Columns M and N: two extra selector cells that only the vial-driven sheets
        // use, to pick ONE row out of a list of near-identical alternatives. What
        // they hold depends on the sheet, which is why the names are positional:
        //
        //   Grippers                 M = model ("120H , 250H" / "400H")   N = gripper type
        //   Spray nozzle             M = model                            N = nozzle type
        //   SW turntable/conveyor    M = vial category (standard /        N = vial size ("2ml")
        //     changeparts                non-standard)                        or "any"
        //
        // Blank on every other sheet, where they are simply ignored.
        public string SelectorM { get; set; }       // col M
        public string SelectorN { get; set; }       // col N

        // Column O ("Applies when"): a row-level condition, evaluated against the machine
        // configuration in the planner. Two accepted forms (see ModuleResolver.RowConditionMatches):
        //   "InfeedMechanism = Conveyor" / "InfeedMechanism <> Conveyor"  (explicit Field op Value)
        //   "Conveyor" / "NOT Conveyor"                                    (bare: is that value selected?)
        // Also filled from an "If \"X\" is selected. / is NOT selected." marker row above the row.
        // Blank = always applies. A row whose condition does not match is marked Skipped, not a problem.
        public string Condition { get; set; }        // col O / marker

        // Vial-driven sheets insert ONE component per kept row rather than one per
        // distinct part code: the common-wash nozzle is the same file fitted at five
        // different positions, so it needs five instances. Resolving the file here,
        // per row, lets the engine insert and mate each instance in one step instead
        // of inserting once and then looking the child up by code - which can only
        // ever find the first instance.
        public string ResolvedChildPath { get; set; }
        public bool ChildFileFound { get; set; }
        public bool VialDrivenRow { get; set; }     // selected by columns M/N

        // Non-standard "swap-in" change parts: every vial's change part is inserted and
        // mated to the single guide-plate mount (MRC-SWMT), but only the FIRST stays
        // visible. When true, the engine hides this component right after mating it, so
        // the operator swaps vials by show/hide. Hiding does not remove the mate.
        public bool HideAfterMount { get; set; }

        // "to be inserted for all instances of parent file" note under a mate row: the
        // child is fitted to EVERY instance of the parent in the tree, not just the first.
        // The transport-height delrin spacer is one of these - the machine has several
        // MACHINE LEG ASSEMBLY instances and each one needs its own spacer. The sheet's
        // insert block brings in one copy; the engine inserts the rest, one per instance.
        public bool AllParentInstances { get; set; }

        // "nested inside <code>" note under a mate row: which subassembly holds the parent.
        // Documentation only - the component search already spans the whole tree - but it is
        // logged so a parent that cannot be found can be traced to the right subassembly.
        public string ParentNestedInside { get; set; }

        // Conditional Utilities exhaust-piping rows (ONLY the "Utilities 1 tank" /
        // "Utilities 2 tank" sheets): the piping is named only as a mate child, not in the
        // "Parts to be inserted" block, so the engine must INSERT it before mating. Set by
        // the planner for the row whose conveyor/turntable condition applies, with
        // ResolvedChildPath/ChildFileFound filled in. If the child is already present
        // (e.g. embedded in the tank), the engine mates that instead of inserting a copy.
        public bool AutoInsert { get; set; }
    }

    /// <summary>
    /// The complete parsed plan for one module (one sheet + one folder).
    /// </summary>
    public class ModulePlan
    {
        public string Field { get; set; }           // UI field that selected this module
        public string Value { get; set; }           // UI value
        public string SheetName { get; set; }
        public string Folder { get; set; }

        // This run's direction tag ("LR" for LH to RH, "RL" for RH to LH). Used to pick the right
        // sheet when a workbook holds BOTH directions (e.g. "Utilities 2 tank (LR)" AND "(RL)").
        public string DirectionTag { get; set; }

        // Sheet of the BOM SKELETON workbook this module contributes, when it is not named the
        // same as Folder. Copied from the rule; see ModuleRule.BomSheet.
        public string BomSheet { get; set; }
        public string FolderPath { get; set; }      // resolved absolute path
        public int Order { get; set; }

        public bool SheetFound { get; set; }
        public bool FolderFound { get; set; }

        public List<InsertItem> Inserts { get; } = new List<InsertItem>();
        public List<MateRow> Mates { get; } = new List<MateRow>();
        public List<DrivenVariable> DrivenVariables { get; } = new List<DrivenVariable>();

        // Copied from the rule that selected this module. Held here rather than
        // looked up later, because two rules can share Folder+Field and differ
        // only by condition (e.g. the 250ml / non-250ml jacking variants).
        public List<string> SkipMates { get; } = new List<string>();
        public List<string> SkipInserts { get; } = new List<string>();

        // Parent Sr values whose CHILD must be inserted because a vial-size band
        // activated the mate. The sheet's top insert block does not list these
        // change parts, so the planner adds them from the mate row's folder.
        public List<string> AutoInsertForMates { get; } = new List<string>();

        // Parent Sr values of vial-GUIDE bands that are NOT selected for the run and
        // must be skipped. Kept SEPARATE from SkipMates because the band Sr codes
        // (P1.1..P1.4) are only meaningful on the guide rows (they mate onto the turn
        // table sub-assembly, MRC-TTSA). Some direction sheets reuse those same Sr
        // numbers for STRUCTURAL turntable mates (the RH "TurnTableRL" sheet numbers
        // its top-plate / 36" TT mates P1.2/P1.3/P1.4). Matching band skips by Sr
        // alone would then silently drop those structural mates. So these are applied
        // ONLY to genuine guide rows - see IsVialGuideRow in GenerationPlanner.
        public List<string> VialBandSkips { get; } = new List<string>();

        // Turntable GUIDE bands only: maps each ACTIVE guide's parent Sr (P1.1..P1.4) to the
        // SELECTED vial-size strings that activated it. Lets each fitted guide be copied into
        // a per-vial output folder ("Turntable guide change parts\<size>") - one copy per
        // selected vial, even when two vials share a guide range. Populated by ApplyVialBands.
        public Dictionary<string, List<string>> GuideBandVialSizes { get; }
            = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        // Swap-in change parts (standard AND non-standard) all mate to the ONE guide-plate
        // mount (MRC-SWMT) and overlap - only one vial's change part is physically fitted at
        // a time. So exactly ONE stays visible and every other is hidden in place. This flag
        // is shared between the standard rows (ApplyVialDriven) and the non-standard builds
        // (PlanNonStandardChangeParts) so the "first shown, rest hidden" rule spans BOTH -
        // otherwise a standard + a non-standard change part would each stay visible and clash.
        // False until the first change part has been marked visible.
        public bool ChangePartShown { get; set; }

        // Copied from the rule: how columns M/N pick this sheet's rows. See
        // ModuleRule.VialDriven. Null for ordinary modules.
        public string VialDriven { get; set; }

        // Change parts to BUILD rather than fetch: one per non-standard vial. Each
        // copies the sheet's skeleton to a new PDM number in the change-parts folder
        // and writes the vial's four dimensions into the copy.
        public List<ChangePartBuild> ChangePartBuilds { get; } = new List<ChangePartBuild>();

        // Raw rows read from the two appended blocks on the new changeparts sheets
        // (the "SW turntable/conveyor changeparts" sheets), before they are matched to
        // the selected non-standard vials. Empty on every other sheet.
        //   NonStandardVarRows  = the "skeleton variables (per vial + direction)" block
        //   NonStandardBoltRows = the "bolt mates (into the skeleton)" block
        public List<SkeletonVarRow> NonStandardVarRows { get; } = new List<SkeletonVarRow>();
        public List<ChangePartBolt> NonStandardBoltRows { get; } = new List<ChangePartBolt>();
    }

    /// <summary>
    /// One change part that has to be MADE because the vial is non-standard: there is
    /// no ready-made file for those dimensions. The sheet's non-standard row supplies
    /// the skeleton and the mate coordinates; the UI supplies the dimensions.
    /// </summary>
    public class ChangePartBuild
    {
        public string SkeletonCode { get; set; }        // e.g. "SW-changepart-skeleton"
        public string SkeletonPath { get; set; }        // resolved file, or null
        public bool SkeletonFound { get; set; }

        public string VialSize { get; set; }            // for logging
        public string ChildCoordinate { get; set; }     // MRC-SWNS
        public string ParentCode { get; set; }
        public string ParentCoordinate { get; set; }    // MRC-SWMT
        public int ExcelRow { get; set; }

        // The vial's SHAPE as the operator chose it on the parts page, UPPER-CASED -
        // "TUBULAR" or "MOULDED" (VialSelectionModel.Type, NOT the Standard/Non-Standard
        // Category). Written onto the built change part's "Vial category" custom property so
        // the value shown in SolidWorks comes from the UI, not a literal baked into the skeleton.
        public string VialCategory { get; set; }

        // Global variable name -> value, taken from the vial row on the parts page.
        public Dictionary<string, double> Variables { get; } =
            new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // Filled in once the part has been built.
        public string GeneratedNumber { get; set; }
        public string GeneratedPath { get; set; }

        // Only ONE change part is visible at the mounting point; the rest are hidden
        // in place. The first one built keeps its visibility.
        public bool Hide { get; set; }

        // "L to R" (LH-to-RH) or "R to L" (RH-to-LH). The sheet holds both directions;
        // the machine's ProductionDirection picks which rows apply.
        public string Direction { get; set; }

        // The bolts to insert into the skeleton copy and mate (one per MRC-MT/SW
        // coordinate). The skeleton carries only the coordinates; the engine inserts
        // and mates each bolt. Bolts whose file was MISSING IN EXCEL are dropped by the
        // planner with a log line and never reach here.
        public List<ChangePartBolt> Bolts { get; } = new List<ChangePartBolt>();
    }

    /// <summary>
    /// One row of the "skeleton variables (per vial + direction)" block on a changeparts
    /// sheet. <see cref="Values"/> maps each skeleton global name (bd, nd, nh, ifwgl,
    /// mt1x ...) to its raw cell text - which may be a number, "-", "YES"/"NO", or the
    /// literal "MISSING IN EXCEL". The planner keeps only the numeric ones (bd/nd/th/sh
    /// are overridden from the UI); everything else is logged and skipped.
    /// </summary>
    public class SkeletonVarRow
    {
        public string VialSize { get; set; }     // col Vial, e.g. "20ml"
        public string Direction { get; set; }    // col Dir, "L to R" / "R to L"
        public string Category { get; set; }     // col Cat, "Moulded" / "Tubular"
        public string Status { get; set; }       // col Status, "OK" / "PARTIAL" / ...
        public int ExcelRow { get; set; }

        // skeleton variable name -> raw cell text (may be "MISSING IN EXCEL" / "-").
        public Dictionary<string, string> Values { get; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// One row of the "bolt mates (into the skeleton)" block: a single bolt to insert
    /// into the skeleton copy and mate. Parent side is the skeleton coordinate
    /// (MRC-MT1 ... MRC-SW8); child side is the bolt file + its coordinate
    /// (MRC-M8X35 ...). Selected per vial size + direction.
    /// </summary>
    public class ChangePartBolt
    {
        public string VialSize { get; set; }         // col N
        public string Direction { get; set; }        // col O
        public string ParentCoordinate { get; set; } // col E, MRC-MT1 / MRC-SW1
        public string ChildCode { get; set; }        // col I, 15-digit file number
        public string ChildCoordinate { get; set; }  // col K, MRC-M8X35 / MRC-M6x25
        public string ChildFolder { get; set; }      // col L
        public int ExcelRow { get; set; }

        // Filled by the planner.
        public string ResolvedChildPath { get; set; }
        public bool ChildFileFound { get; set; }
    }

    /// <summary>
    /// One "Parameterise the part inside this assembly" row at the bottom of a module
    /// sheet's mate block. After the module is inserted and mated, the engine finds
    /// <see cref="PartCode"/> inside the assembly, sets its global variable
    /// <see cref="VariableName"/> to the module's UI value (e.g. the ceiling height),
    /// rebuilds, and saves the modified "change part" under a new PDM number.
    /// This is NOT a mate: no coordinates are involved.
    /// Columns reused from the mate block: parent code = assembly, child code = part,
    /// child coordinate = variable name.
    /// </summary>
    public class DrivenVariable
    {
        public string AssemblyCode { get; set; }    // the assembly that contains the part (mate parent-code col)
        public string PartCode { get; set; }        // the part that carries the variable (mate child-code col)
        public string VariableName { get; set; }    // the global variable / equation to change, e.g. "chr"
        public int ExcelRow { get; set; }           // for logging

        // Set when the variant was built up front (copy to new numbers, then change
        // the copy) so the post-insert fallback does not apply the value twice.
        public bool Handled { get; set; }
    }

    //==========================================================
    // Configuration read from configurator.json (data, not code).
    // Editing these is how a new machine is onboarded.
    //==========================================================

    public class ConfiguratorConfig
    {
        public string CommonRoot { get; set; }
        public string GeneratedRoot { get; set; }
        public string StandardRoot { get; set; }             // contains "LH to RH" / "RH to LH"
        public string StandardPartsSegment { get; set; }     // "Standard parts"
        public string LHtoRHFolder { get; set; }             // "LH to RH"
        public string RHtoLHFolder { get; set; }             // "RH to LH"

        // The part code the Excel uses for the base/master assembly (e.g.
        // 101017100000134_INN). Mates whose parent is this code target the master,
        // even when the master file on disk has a different name.
        public string MasterPartCode { get; set; }

        public List<ModuleRule> Modules { get; set; } = new List<ModuleRule>();
    }

    /// <summary>
    /// One rule: when UI [Field] satisfies the condition, run [Folder]/[Sheet].
    /// Exactly one of Equals / LessThan / AtLeast is used.
    /// </summary>
    public class ModuleRule
    {
        public string Field { get; set; }           // "InfeedMechanism", "TankCount", "CeilingHeight" ...

        public List<ModuleRule> AllOf { get; set; }
        public List<ModuleRule> AnyOf { get; set; }
        public string IsNot { get; set; }
        public double? AtMost { get; set; }

        public string Is { get; set; }              // string match (case-insensitive)
        public double? LessThan { get; set; }       // numeric: field < value
        public double? AtLeast { get; set; }        // numeric: field >= value

        // numeric: field > value (STRICTLY greater). Distinct from AtLeast because the
        // transport-height rule is "more than 920" - a standard 920 machine must NOT
        // get the module, only a taller custom one.
        public double? GreaterThan { get; set; }

        // Cross-field guard: even when the primary condition above matches, DROP this
        // module when SkipWhenField equals SkipWhenIs (case-insensitive). Used when
        // another selection SUPERSEDES this module - e.g. the default Utilities tank is
        // skipped when UtilityValveMake=Gemu, because the Gemu utilities tank comes from
        // its own 'Diaphragm valve-Gemu' sheet instead. Empty = no guard.
        public string SkipWhenField { get; set; }
        public string SkipWhenIs { get; set; }

        // Runs on every machine, whatever the UI says. Grippers, spray nozzles and
        // starwheel change parts are always fitted; what varies is WHICH row of the
        // sheet applies, and that is decided per-row by VialDriven below rather than
        // by a single Field=Value condition. Field may be omitted when this is set.
        public bool Always { get; set; }

        // How to choose among the sheet's near-identical mate rows using columns M/N:
        //   "Grippers"     M = model,          N = gripper type  (from the vial table)
        //   "SprayNozzle"  M = model,          N = nozzle type   (all 6 positions)
        //   "Changeparts"  M = vial category,  N = vial size     (one row per vial)
        // Null on every ordinary module, which ignores M and N entirely.
        public string VialDriven { get; set; }

        // Which global variable in the change-part skeleton each vial dimension
        // writes to. The skeleton uses short codes (bd/nd/th/sh), not the spelled-out
        // names the Excel column headers use, and the two are not derivable from each
        // other - so the mapping is data. Keys are the dimension names as the parts
        // page knows them; values are the equation names inside the skeleton.
        //   { "BodyDia": "bd", "NeckDia": "nd", "TotalHeight": "th", "ShoulderHeight": "sh" }
        public Dictionary<string, string> SkeletonVariables { get; set; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Folder { get; set; }          // folder under "Standard parts"
        public string Sheet { get; set; }           // Excel sheet name; defaults to Folder when null

        // Sheet of the BOM SKELETON workbook whose block this module appends to the generated
        // BOM. Defaults to Folder, which is already the sheet name for most options (Turntable,
        // Conveyor, MCU-HMI, Single exhaust blower ...). Set it where the two differ, or where
        // two rules share a Folder but need DIFFERENT BOM sheets - the jacking pair, which is
        // one folder but "Jacking assembly-standard" / "Jacking assembly- 250ml" in the BOM.
        // Sheet lookup ignores case, spaces and dashes, so "Utilities 1 tank" already finds
        // "Utilities- 1 tank" without an entry here.
        public string BomSheet { get; set; }
        public int Order { get; set; }              // run order across modules

        public List<string> SkipMates { get; set; } = new List<string>();  // parent Sr values to skip, e.g. P1.1

        // Part codes NOT to insert for this variant. Used when one sheet lists
        // several alternatives and the condition picks one, e.g. the jacking
        // sheet holds both the standard and the 250ml jacking assembly.
        public List<string> SkipInserts { get; set; } = new List<string>();

        // Mates chosen by the vial selection (turntable guides), for LH to RH (default).
        public List<VialBandMate> CumulativeMatesByVialSize { get; set; } = new List<VialBandMate>();

        // The RH-to-LH variant numbers its turntable guides DIFFERENTLY: it has a SEPARATE
        // 2 ml guide (P1.1), so the whole Sr->size mapping is shifted (P1.1=2, P1.2=5-15,
        // P1.3=20-30, P1.4=50-100) vs LH (P1.1=5-15, P1.2=20-30, P1.3=50-100, P1.4=250).
        // When this is non-empty and the run is RH to LH, it is used instead of the list
        // above; empty -> the LH list is used for both directions. See ApplyVialBands.
        public List<VialBandMate> CumulativeMatesByVialSizeRHtoLH { get; set; } = new List<VialBandMate>();

        // Set when the CAD for this option does not exist yet. The rule still
        // matches and the run continues, but the log says plainly that the
        // module was skipped by design rather than failing mysteriously.
        public string PendingNote { get; set; }
    }

    /// <summary>
    /// One band of a "changepart by vial size" mate group: mate row <see cref="Sr"/>
    /// covers vial sizes up to <see cref="UpToMl"/> millilitres. Bands are
    /// CUMULATIVE - selecting a 100 ml vial also brings in every smaller band,
    /// so the machine carries the guides for all sizes up to the largest chosen.
    /// </summary>
    public class VialBandMate
    {
        public string Sr { get; set; }       // parent Sr of the mate row, e.g. "P1.1"
        public double UpToMl { get; set; }   // largest vial size this band covers (inclusive)

        // Smallest vial size this band covers (EXCLUSIVE lower bound). When null it defaults
        // to the previous band's UpToMl. The band is active when a SELECTED vial falls in
        // (FromMl, UpToMl]. Set FromMl=0 to make a band double as the BASE for the band below
        // it (e.g. the 5-15 guide nests on the 20-30 guide, so 20-30 covers 0..30).
        public double? FromMl { get; set; }

        // When true the band is NEVER inserted/mated - it is only LOGGED if a selected vial
        // falls in its range (e.g. 250 ml: "do nothing, just log").
        public bool LogOnly { get; set; }
    }
}
