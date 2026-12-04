using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;

namespace LAFConfigurator.Services.Configurator
{
    /// <summary>
    /// Builds the complete generation plan (which folders, which files, which mates)
    /// from the UI selection + configurator.json + the Excel workbook, and logs all
    /// of it. Touches NO SolidWorks and NO PDM, so it can be run and verified on any
    /// machine. This is the dry run that must be confirmed before the COM engine runs.
    /// </summary>
    public class GenerationPlanner
    {
        private readonly SheetReader _sheetReader = new SheetReader();

        public List<ModulePlan> BuildPlan(MachineConfiguration cfg, string excelPath)
        {
            LoggerService.Section("GenerationPlanner", "DRY RUN - building generation plan");

            ConfiguratorConfig config = new ConfiguratorConfigLoader().Load();

            var resolver = new ModuleResolver(config);
            var paths = new PathResolver(config, cfg.ProductionDirection);

            List<ModulePlan> plans = resolver.Resolve(cfg);

            // Machine fields, used to evaluate row-level mate conditions (col O / 'If "X"
            // is selected' markers) the same way module rules are evaluated.
            Dictionary<string, string> fieldMap = ModuleResolver.BuildFieldMap(cfg);

            foreach (ModulePlan plan in plans)
            {
                plan.FolderPath = paths.ModuleFolder(plan.Folder);
                plan.FolderFound = System.IO.Directory.Exists(plan.FolderPath);

                LoggerService.Log("GenerationPlanner",
                    $"---- Module '{plan.Field}={plan.Value}' | folder '{plan.Folder}' ----");
                LoggerService.Log("GenerationPlanner", "   Path: " + plan.FolderPath);

                if (!plan.FolderFound)
                    LoggerService.Warning("GenerationPlanner", "   FOLDER MISSING: " + plan.FolderPath);

                // Parse the sheet.
                try
                {
                    _sheetReader.Read(excelPath, plan);
                }
                catch (Exception ex)
                {
                    LoggerService.Error("GenerationPlanner", ex);
                    continue;
                }

                // A module the operator SELECTED but whose sheet is absent from THIS workbook.
                // Each direction and model has its own workbook (MRC-LR / MRC-RL / MRC-LR-400H),
                // so a sheet added to one is not in the others - and the machine would then ship
                // without the module and only a quiet line in the log to say so.
                if (!plan.SheetFound)
                {
                    LoggerService.Warning("GenerationPlanner",
                        $"   *** '{plan.Field}={plan.Value}' IS SELECTED, but sheet '{plan.SheetName}' is " +
                        $"NOT in this workbook ({excelPath}). NOTHING will be inserted or mated for it. " +
                        "Each direction/model uses its OWN workbook - add the sheet there. ***");
                    continue;
                }

                // The sheet exists but has no instructions at all - a placeholder tab someone
                // added and never filled in. Same outcome as a missing sheet (the module does
                // nothing), and just as easy to miss, so it gets the same loud line.
                if (plan.Inserts.Count == 0 && plan.Mates.Count == 0)
                {
                    LoggerService.Warning("GenerationPlanner",
                        $"   *** '{plan.Field}={plan.Value}' IS SELECTED, but sheet '{plan.SheetName}' in " +
                        $"{excelPath} is EMPTY - no parts to insert and no mate rows. NOTHING will be " +
                        "inserted or mated for it. Fill the sheet in. ***");
                }

                // Map each part code to the folder path given for it in the mate block.
                Dictionary<string, string> folderByCode = BuildFolderByCode(plan);

                // A vial-driven sheet's top block is a CATALOGUE of every option, not a
                // list of parts to fit - the Grippers sheet lists all eight grippers.
                // Drop it here so nothing downstream mistakes it for work: the parts
                // that belong come from the rows columns M/N select, further down.
                if (!string.IsNullOrWhiteSpace(plan.VialDriven) && plan.Inserts.Count > 0)
                {
                    LoggerService.Log("GenerationPlanner",
                        $"   Sheet '{plan.SheetName}' is vial-driven: ignoring its " +
                        $"{plan.Inserts.Count}-part insert block (it lists every option). " +
                        "Parts come from the rows selected by columns M and N.");

                    plan.Inserts.Clear();
                }

                // Alternatives this variant does not want (e.g. the sheet lists both
                // the standard and the 250ml jacking assembly; only one is inserted).
                List<string> skipInserts = resolver.SkipInsertsFor(plan);

                // Resolve each insert file and mark found/missing.
                foreach (InsertItem item in plan.Inserts)
                {
                    item.Skipped = skipInserts.Any(s =>
                        string.Equals(s, item.PartCode, StringComparison.OrdinalIgnoreCase));

                    if (item.Skipped)
                    {
                        LoggerService.Debug("GenerationPlanner",
                            $"   SKIP-INSERT #{item.Order} {item.PartCode} (excluded by rule)");
                        continue;
                    }

                    // Prefer the folder path from the top block (next to the part code);
                    // fall back to the folder listed in the mate block.
                    string excelFolder = item.ExcelFolder;
                    if (string.IsNullOrWhiteSpace(excelFolder))
                    {
                        folderByCode.TryGetValue(item.PartCode, out excelFolder);
                        item.ExcelFolder = excelFolder;
                    }

                    item.ResolvedPath = paths.FindPartFile(plan.Folder, item.PartCode, excelFolder);
                    item.FileFound = item.ResolvedPath != null;

                    LoggerService.Debug("GenerationPlanner",
                        $"   INSERT #{item.Order} {item.PartCode} -> " +
                        (item.FileFound ? item.ResolvedPath : "*** FILE MISSING ***"));
                }

                // Apply skip rules to mates.
                List<string> skip = resolver.SkipMatesFor(plan);

                foreach (MateRow mate in plan.Mates)
                {
                    mate.Skipped = skip.Any(s =>
                        string.Equals(s, mate.ParentSr, StringComparison.OrdinalIgnoreCase));

                    // Vial-GUIDE band skips (P1.1..P1.4) apply ONLY to genuine guide rows.
                    // A structural mate that reuses one of those Sr numbers (the RH sheet
                    // numbers its top-plate / 36" TT mates P1.2/P1.3/P1.4) must NOT be caught
                    // by a not-selected guide band, or the turntable loses its structural mates.
                    if (!mate.Skipped && IsVialGuideRow(mate) &&
                        plan.VialBandSkips.Any(s =>
                            string.Equals(s, mate.ParentSr, StringComparison.OrdinalIgnoreCase)))
                    {
                        mate.Skipped = true;
                        LoggerService.Debug("GenerationPlanner",
                            $"   VIAL BAND SKIP {mate.ParentSr} [{mate.ChildCode}] - guide not selected for this vial.");
                    }

                    // Row-level condition (Conveyor vs Turntable etc.). A row whose condition
                    // is not met is a deliberate NON-selection, not a failure - mark it Skipped
                    // so the engine never tries it and it is not reported as an "unplaced" problem.
                    if (!mate.Skipped && !string.IsNullOrWhiteSpace(mate.Condition))
                    {
                        string reason;
                        if (!ModuleResolver.RowConditionMatches(mate.Condition, fieldMap, out reason))
                        {
                            mate.Skipped = true;
                            LoggerService.Log("GenerationPlanner",
                                $"   CONDITION SKIP {mate.ParentSr} [{mate.ChildCode}] - {reason}.");
                        }
                        else
                        {
                            LoggerService.Debug("GenerationPlanner",
                                $"   CONDITION OK {mate.ParentSr} [{mate.ChildCode}] - {reason}.");
                        }
                    }

                    string tag = mate.Skipped ? "SKIP " : "MATE ";

                    LoggerService.Debug("GenerationPlanner",
                        $"   {tag}{mate.ParentSr}->{mate.ChildSr}  " +
                        $"parent[{mate.ParentCode} / {mate.ParentCoordinate}]  <->  " +
                        $"child[{mate.ChildCode} / {mate.ChildCoordinate}]");
                }

                FlagUtilitiesConditionalAutoInserts(plan, paths);

                ResolveAllInstanceMateChildren(plan, paths);

                ApplyVialDriven(plan, cfg, paths);

                PlanNonStandardChangeParts(plan, cfg, paths);

                AddVialBandInserts(plan, paths);

                foreach (DrivenVariable dv in plan.DrivenVariables)
                {
                    LoggerService.Debug("GenerationPlanner",
                        $"   SET-VAR part[{dv.PartCode}] variable[{dv.VariableName}] " +
                        $"in assembly[{dv.AssemblyCode}] (value from UI {plan.Field}={plan.Value})");
                }

                WarnUnmatedInserts(plan, skip);
            }

            LogSummary(plans);

            LogPreflightValidation(plans);

            LoggerService.Section("GenerationPlanner", "DRY RUN complete");

            return plans;
        }

        /// <summary>
        /// Builds a part-code -> folder-path map from the mate block. A part usually
        /// appears as a child (col L folder); parents (col F) are added as a backup.
        /// </summary>
        private static Dictionary<string, string> BuildFolderByCode(ModulePlan plan)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (MateRow m in plan.Mates)
            {
                if (!string.IsNullOrWhiteSpace(m.ChildCode) &&
                    !string.IsNullOrWhiteSpace(m.ChildFolder) &&
                    !map.ContainsKey(m.ChildCode))
                    map[m.ChildCode] = m.ChildFolder;

                if (!string.IsNullOrWhiteSpace(m.ParentCode) &&
                    !string.IsNullOrWhiteSpace(m.ParentFolder) &&
                    !map.ContainsKey(m.ParentCode))
                    map[m.ParentCode] = m.ParentFolder;
            }

            return map;
        }

        /// <summary>
        /// Flags parts that will be inserted but never mated (e.g. skipped guide rows),
        /// so the operator can see them in the log and decide whether they belong.
        /// </summary>
        //======================================================
        // Vial-driven sheets: pick rows with columns M and N.
        //======================================================

        /// <summary>
        /// Narrows a vial-driven sheet down to the rows this machine actually needs.
        /// These sheets list every option side by side and use columns M/N as the
        /// selector, so almost all rows get skipped:
        ///
        ///   Grippers / Spray nozzle  M = model, N = gripper or nozzle code, both
        ///                            looked up from the vial table by size + model.
        ///   SW changeparts           M = vial category, N = vial size, one row per
        ///                            selected vial.
        ///
        /// Anything not chosen is marked Skipped so it never reaches the engine, and
        /// every reason for skipping is logged - an absent gripper is nearly always a
        /// gap in the data rather than a decision.
        /// </summary>
        private static void ApplyVialDriven(ModulePlan plan, MachineConfiguration cfg, PathResolver paths)
        {
            if (string.IsNullOrWhiteSpace(plan.VialDriven))
                return;

            string kind = plan.VialDriven.Trim();
            string model = (cfg.Model ?? string.Empty).Trim();

            var vials = cfg.SelectedVials ?? new List<VialSelectionModel>();

            LoggerService.Log("GenerationPlanner",
                $"   VIAL-DRIVEN sheet '{plan.SheetName}' ({kind}) | model {model} | " +
                $"{vials.Count} vial row(s) selected");

            // What this machine needs, as column-N values.
            HashSet<string> wantedN = string.Equals(kind, "Changeparts", StringComparison.OrdinalIgnoreCase)
                ? WantedChangepartSizes(vials, plan)
                : WantedGripperOrNozzleCodes(vials, model, kind, plan);

            if (wantedN.Count == 0)
            {
                LoggerService.Warning("GenerationPlanner",
                    $"   VIAL-DRIVEN '{plan.SheetName}': nothing to fit for this selection; " +
                    "every row on the sheet is skipped.");
            }

            bool byCategory = string.Equals(kind, "Changeparts", StringComparison.OrdinalIgnoreCase);
            int kept = 0;

            // Which of the wanted values actually found a row. A value with none is a
            // gap in the sheet, not a decision, and has to be said out loud - the
            // turntable sheet has no 5 ml starwheel even though 5 ml is a standard vial.
            var matchedN = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (MateRow mate in plan.Mates)
            {
                if (mate.Skipped)
                    continue;

                bool selectorMatches =
                    wantedN.Contains(Normalize(mate.SelectorN)) &&
                    (byCategory
                        ? string.Equals(mate.SelectorM?.Trim(), "standard", StringComparison.OrdinalIgnoreCase)
                        : ModelListContains(mate.SelectorM, model));

                if (!selectorMatches)
                {
                    mate.Skipped = true;
                    continue;
                }

                mate.VialDrivenRow = true;
                matchedN.Add(Normalize(mate.SelectorN));

                // Standard change parts are swap-in parts too: they overlap on the single
                // guide-plate mount (MRC-SWMT), so only the FIRST is shown and the rest are
                // hidden in place. Grippers / spray nozzles go to distinct positions and must
                // NOT be hidden, so this is for the "Changeparts" kind only. The plan-level
                // flag is shared with the non-standard builds so exactly ONE change part shows
                // across both kinds (previously standard parts were never hidden at all).
                if (byCategory)
                {
                    mate.HideAfterMount = plan.ChangePartShown;
                    plan.ChangePartShown = true;
                }

                mate.ResolvedChildPath =
                    paths.FindPartFile(plan.Folder, mate.ChildCode, mate.ChildFolder);

                mate.ChildFileFound = mate.ResolvedChildPath != null;
                kept++;

                LoggerService.Debug("GenerationPlanner",
                    $"   VIAL-DRIVEN {mate.ParentSr} [{mate.SelectorM} / {mate.SelectorN}] " +
                    $"{mate.ChildCode} -> " +
                    (mate.ChildFileFound ? mate.ResolvedChildPath : "*** FILE MISSING ***"));

                if (!mate.ChildFileFound)
                {
                    LoggerService.Warning("GenerationPlanner",
                        $"   VIAL-DRIVEN {mate.ParentSr}: '{mate.ChildCode}' not found on disk; " +
                        "this row will be skipped at run time.");
                }
            }

            foreach (string missing in wantedN.Where(n => !matchedN.Contains(n)))
            {
                LoggerService.Warning("GenerationPlanner",
                    $"   VIAL-DRIVEN '{plan.SheetName}': nothing on the sheet matches " +
                    $"'{missing}'" + (byCategory ? " (category 'standard')" : $" for model {model}") +
                    ". That part has not been added to the sheet yet - skipping it and " +
                    "continuing with the rest.");
            }

            LoggerService.Log("GenerationPlanner",
                $"   VIAL-DRIVEN '{plan.SheetName}': {kept} row(s) selected out of {plan.Mates.Count}.");
        }

        /// <summary>
        /// Column-N sizes for the starwheel change parts: one per selected vial.
        /// Non-standard vials are logged and skipped - building one from the skeleton
        /// is a separate mechanism that is not implemented yet. A repeated size is
        /// flagged and counted once: the machine needs one change part, not two.
        /// </summary>
        private static HashSet<string> WantedChangepartSizes(
            List<VialSelectionModel> vials, ModulePlan plan)
        {
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (VialSelectionModel vial in vials)
            {
                string size = (vial.Size ?? string.Empty).Trim();
                if (size.Length == 0)
                    continue;

                if (!vial.IsStandardVial)
                {
                    // Non-standard vials do not use a ready-made standard mate row; they
                    // are BUILT from the skeleton in PlanNonStandardChangeParts below.
                    LoggerService.Log("GenerationPlanner",
                        $"   VIAL {size}: NON-STANDARD - no standard change part; it will be " +
                        "built from the skeleton (see NON-STANDARD BUILD entries below).");
                    continue;
                }

                if (!seen.Add(size))
                {
                    LoggerService.Warning("GenerationPlanner",
                        $"   VIAL {size}: selected more than once. One change part covers it; " +
                        "the repeat is ignored.");
                    continue;
                }

                wanted.Add(Normalize(size));
            }

            return wanted;
        }

        /// <summary>
        /// Column-N codes for grippers or spray nozzles. Both are a function of vial
        /// size AND machine model, read from the tables in vials.json. A size the model
        /// does not offer yields no code ("-" in the sheet) and is logged.
        /// </summary>
        private static HashSet<string> WantedGripperOrNozzleCodes(
            List<VialSelectionModel> vials, string model, string kind, ModulePlan plan)
        {
            bool grippers = string.Equals(kind, "Grippers", StringComparison.OrdinalIgnoreCase);
            string what = grippers ? "gripper" : "spray nozzle";

            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string size in vials
                         .Select(v => (v.Size ?? string.Empty).Trim())
                         .Where(s => s.Length > 0)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string code = grippers
                    ? VialCatalogLoader.GripperFor(size, model)
                    : VialCatalogLoader.NozzleFor(size, model);

                if (string.IsNullOrWhiteSpace(code))
                {
                    LoggerService.Warning("GenerationPlanner",
                        $"   VIAL {size} on model {model}: no {what} is offered for this " +
                        "combination (the vial table has '-'). Skipping it; check the selection " +
                        "if that vial is required.");
                    continue;
                }

                if (wanted.Add(Normalize(code)))
                {
                    LoggerService.Log("GenerationPlanner",
                        $"   VIAL {size} on model {model} -> {what} '{code}'");
                }
            }

            return wanted;
        }

        /// <summary>
        /// Column M on the gripper and nozzle sheets holds a comma-separated model
        /// list ("120H , 250H"), so it cannot be compared as a single string.
        /// </summary>
        private static bool ModelListContains(string cell, string model)
        {
            if (string.IsNullOrWhiteSpace(cell) || string.IsNullOrWhiteSpace(model))
                return false;

            foreach (string part in cell.Split(','))
            {
                if (string.Equals(part.Trim(), model.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// The parts page says "2 ml", the sheets say "2ml", and codes are written
        /// with inconsistent spacing. Compare on a spaceless, case-folded form.
        /// </summary>
        private static string Normalize(string text)
        {
            return (text ?? string.Empty).Replace(" ", string.Empty).Trim().ToLowerInvariant();
        }

        //======================================================
        // Non-standard change parts: BUILD one from the skeleton
        // per selected non-standard vial, driven by the two
        // appended blocks on the changeparts sheet.
        //======================================================

        /// <summary>
        /// For every selected non-standard vial, assembles a <see cref="ChangePartBuild"/>:
        /// the P2.8 skeleton row supplies the file + mount coordinates, the UI supplies
        /// bd/nd/th/sh, the variables block supplies nh + the other numeric globals
        /// (matched by size + direction), and the bolt block supplies the bolts to fit.
        /// A vial whose size is not on the sheet (off-list custom) is logged as "not
        /// supported yet" and skipped. Missing cells / bolts are logged and skipped.
        /// Nothing here touches SolidWorks or PDM - it only builds the plan.
        /// </summary>
        private static void PlanNonStandardChangeParts(
            ModulePlan plan, MachineConfiguration cfg, PathResolver paths)
        {
            if (!string.Equals(plan.VialDriven, "Changeparts", StringComparison.OrdinalIgnoreCase))
                return;

            var vials = cfg.SelectedVials ?? new List<VialSelectionModel>();

            var nonStandard = vials
                .Where(v => !v.IsStandardVial && !string.IsNullOrWhiteSpace(v.Size))
                .ToList();

            if (nonStandard.Count == 0)
                return;

            string dir = DirectionLabel(cfg.ProductionDirection);

            // The P2.8 row (M = "non-standard") carries the skeleton file and the mount
            // coordinates MRC-SWNS <-> guide-plate MRC-SWMT.
            MateRow skeletonRow = plan.Mates.FirstOrDefault(m =>
                string.Equals((m.SelectorM ?? string.Empty).Trim(), "non-standard",
                    StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(m.ChildCode));

            if (skeletonRow == null)
            {
                LoggerService.Warning("GenerationPlanner",
                    $"   NON-STANDARD: sheet '{plan.SheetName}' has no skeleton row " +
                    "(M='non-standard'); cannot build any non-standard change part.");
                return;
            }

            string skeletonPath =
                paths.FindPartFile(plan.Folder, skeletonRow.ChildCode, skeletonRow.ChildFolder);

            foreach (VialSelectionModel vial in nonStandard)
            {
                string size = vial.Size.Trim();
                double? sizeNum = FirstNumber(size);

                // Exact size + direction row (the standard non-standard sizes: 2/5/7.5/.../250 ml).
                SkeletonVarRow varRow = plan.NonStandardVarRows.FirstOrDefault(r =>
                    SizeMatches(r.VialSize, size) && DirMatches(r.Direction, dir));

                // CUSTOM / off-list size (e.g. a typed 25 ml): no exact row. ROUND UP to the
                // smallest standard size on the sheet that is >= the custom size, same direction,
                // and use ITS Excel data (nh, mount coords, bolts, gt). The vial's OWN size is
                // still used for naming/folders and the 'vialsize' variable, and the four
                // dimensions still come from the UI - so a 25 ml uses 30 ml's data but is called
                // 25 ml everywhere.
                if (varRow == null && sizeNum.HasValue)
                {
                    SkeletonVarRow nextUp = null;
                    double nextUpMl = double.MaxValue;

                    foreach (SkeletonVarRow r in plan.NonStandardVarRows)
                    {
                        if (!DirMatches(r.Direction, dir))
                            continue;

                        double? rMl = FirstNumber(r.VialSize);
                        if (rMl.HasValue && rMl.Value >= sizeNum.Value && rMl.Value < nextUpMl)
                        {
                            nextUp = r;
                            nextUpMl = rMl.Value;
                        }
                    }

                    if (nextUp != null)
                    {
                        varRow = nextUp;
                        LoggerService.Log("GenerationPlanner",
                            $"   CUSTOM vial '{size}' ({dir}): no exact row - ROUNDING UP to the next size " +
                            $"'{nextUp.VialSize}' for all Excel data (nh, mount coords, bolts, gt), but naming " +
                            $"everything '{size}' and setting vialsize={sizeNum.Value}. The four dimensions come from the UI.");
                    }
                }

                if (varRow == null)
                {
                    // Skeleton build IS supported - the only thing missing is a variables
                    // row that matches this size AND this direction. Say which of the two
                    // real causes it is, and list what the sheet actually gave us, so the
                    // row can be fixed without guessing.
                    var sameSize = plan.NonStandardVarRows
                        .Where(r => SizeMatches(r.VialSize, size))
                        .ToList();

                    if (sameSize.Count > 0)
                    {
                        // The size is on the sheet, but only for the other direction(s).
                        LoggerService.Warning("GenerationPlanner",
                            $"   NON-STANDARD vial '{size}' ({dir}): a variables row for this size EXISTS but " +
                            $"not for this direction (found for: " +
                            $"{string.Join(", ", sameSize.Select(r => "[" + (r.Direction ?? string.Empty).Trim() + "]").Distinct())}). " +
                            $"Set Dir (col E) = '{dir}' on a '{size}' row in the non-standard variables block. Skipped.");
                    }
                    else if (plan.NonStandardVarRows.Count == 0)
                    {
                        // Nothing was read from the variables block at all.
                        LoggerService.Warning("GenerationPlanner",
                            $"   NON-STANDARD vial '{size}' ({dir}): the non-standard VARIABLES block of sheet " +
                            $"'{plan.SheetName}' was not read (0 rows). Its header row must have 'Sr' in col A and " +
                            "'Vial' in col B, and each data row must fill col A (Sr) and col B (Vial). Skipped.");
                    }
                    else
                    {
                        // The block was read, but has no row for this size in any direction.
                        LoggerService.Warning("GenerationPlanner",
                            $"   NON-STANDARD vial '{size}' ({dir}): no variables row for this size in sheet " +
                            $"'{plan.SheetName}'. Add a row (col A Sr filled, col B Vial = '{size}', col E Dir = '{dir}', " +
                            $"plus the nh + other variable columns). Rows the sheet DID give: " +
                            $"{string.Join(", ", plan.NonStandardVarRows.Select(r => (r.VialSize ?? string.Empty).Trim() + " [" + (r.Direction ?? string.Empty).Trim() + "]").Distinct())}. Skipped.");
                    }

                    continue;
                }

                var build = new ChangePartBuild
                {
                    SkeletonCode = skeletonRow.ChildCode,
                    SkeletonPath = skeletonPath,
                    SkeletonFound = skeletonPath != null,
                    VialSize = size,
                    Direction = dir,
                    ChildCoordinate = skeletonRow.ChildCoordinate,    // MRC-SWNS
                    ParentCode = skeletonRow.ParentCode,
                    ParentCoordinate = skeletonRow.ParentCoordinate,  // MRC-SWMT
                    ExcelRow = varRow.ExcelRow,
                    VialCategory = vial.Type?.Trim().ToUpperInvariant(),   // vial SHAPE UPPER-CASED (TUBULAR/MOULDED) -> "Vial category" property
                    Hide = plan.ChangePartShown   // visible only if NO change part (std or non-std) shown yet
                };

                // 1) The four dimensions are the operator's, not the sheet's.
                AddUiDimension(build.Variables, "bd", vial.BodyDia, size, dir);
                AddUiDimension(build.Variables, "nd", vial.NeckDia, size, dir);
                AddUiDimension(build.Variables, "th", vial.TotalHeight, size, dir);
                AddUiDimension(build.Variables, "sh", vial.ShoulderHeight, size, dir);

                // 1b) Three more UI/computed globals (these OVERRIDE any same-named sheet value -
                //     see IsUiDimension). 'mn' = machine model number (120H/250H/400H -> 120/250/400),
                //     'vialsize' = the vial's numeric size from the parts table, and 'gt' = the
                //     gripper-type digit (the number right after the first 'x' in the gripper code,
                //     e.g. "20x3x1320" -> 3), kept only when it is 1..4, otherwise 0.
                double? mnVal = FirstNumber(cfg.Model);
                if (mnVal.HasValue)
                    build.Variables["mn"] = mnVal.Value;

                // 'vialsize' is the vial's OWN size (the typed custom 25, not the rounded-up 30) -
                // this is one of the values that must read as the custom size everywhere.
                double? vsVal = FirstNumber(size);
                if (vsVal.HasValue)
                    build.Variables["vialsize"] = vsVal.Value;

                // gt is the gripper TYPE for the size (2nd number of the gripper code), not
                // whether THIS model mounts a gripper. Keyed on the DATA-source size (varRow.VialSize
                // = the rounded-up 30 ml for a custom 25 ml), so gt follows the same size as the rest
                // of the Excel data. Size-scoped lookup so large vials still get gt=1 from "20x1x1320"
                // even where the model shows "-"; mounting still uses GripperFor, so nothing extra fits.
                string gripper = VialCatalogLoader.GripperTypeCodeForSize(varRow.VialSize, cfg.Model);
                int gt = GripperTypeDigit(gripper);
                build.Variables["gt"] = gt;

                LoggerService.Log("GenerationPlanner",
                    $"   NON-STANDARD {size} ({dir}): gt = {gt} (from gripper type '" +
                    (string.IsNullOrWhiteSpace(gripper) ? "none" : gripper) + "').");

                // 2) nh + every other NUMERIC variable from the sheet row. The sheet's
                //    own bd/nd/th/sh are the base vial's dims and are ignored (UI wins).
                //    Non-numeric entries (gt, tcs, "-") and MISSING cells are logged and
                //    left out, so the skeleton keeps its own value / equation.
                foreach (var kv in varRow.Values)
                {
                    string name = kv.Key;
                    string raw = kv.Value;

                    if (IsUiDimension(name))
                        continue;

                    if (IsMissing(raw))
                    {
                        LoggerService.Warning("GenerationPlanner",
                            $"   NON-STANDARD {size} ({dir}) row {varRow.ExcelRow}: variable " +
                            $"'{name}' is MISSING IN EXCEL - not written to the skeleton, continuing.");
                        continue;
                    }

                    double val;
                    if (TryParseNumber(raw, out val))
                        build.Variables[name] = val;
                    else
                        LoggerService.Debug("GenerationPlanner",
                            $"   NON-STANDARD {size} ({dir}): variable '{name}'='{raw}' is not " +
                            "numeric (e.g. gt / tcs / '-'); not written to the skeleton.");
                }

                // 3) The bolts to insert into the skeleton, for this size + direction. Keyed on the
                //    DATA-source size (varRow.VialSize) so a rounded-up custom vial takes the bolts of
                //    the size it borrowed its data from (30 ml for a custom 25 ml), same as the rest.
                foreach (ChangePartBolt bolt in plan.NonStandardBoltRows.Where(b =>
                             SizeMatches(b.VialSize, varRow.VialSize) && DirMatches(b.Direction, dir)))
                {
                    if (string.IsNullOrWhiteSpace(bolt.ChildCode) || IsMissing(bolt.ChildCode))
                    {
                        LoggerService.Warning("GenerationPlanner",
                            $"   NON-STANDARD {size} ({dir}) bolt {bolt.ParentCoordinate} " +
                            $"row {bolt.ExcelRow}: no file code (MISSING IN EXCEL) - bolt skipped, continuing.");
                        continue;
                    }

                    bolt.ResolvedChildPath =
                        paths.FindPartFile(plan.Folder, bolt.ChildCode, bolt.ChildFolder);
                    bolt.ChildFileFound = bolt.ResolvedChildPath != null;

                    build.Bolts.Add(bolt);

                    LoggerService.Debug("GenerationPlanner",
                        $"   NON-STANDARD {size} ({dir}) bolt {bolt.ParentCoordinate} <-> " +
                        $"{bolt.ChildCoordinate} [{bolt.ChildCode}] -> " +
                        (bolt.ChildFileFound ? bolt.ResolvedChildPath : "*** FILE MISSING ***"));
                }

                plan.ChangePartBuilds.Add(build);
                plan.ChangePartShown = true;   // this one is now the shown-or-hidden decision maker

                LoggerService.Log("GenerationPlanner",
                    $"   NON-STANDARD BUILD {size} ({dir}) -> skeleton '{build.SkeletonCode}' " +
                    (build.SkeletonFound ? "(found)" : "(*** SKELETON FILE MISSING ***)") +
                    $" | {build.Variables.Count} variables | {build.Bolts.Count} bolts | " +
                    (build.Hide ? "hidden at mount" : "visible at mount"));
            }
        }

        /// <summary>Maps ProductionDirection ("LH to RH" / "L to R" / ...) to the sheet's Dir label.</summary>
        private static string DirectionLabel(string productionDirection)
        {
            string d = (productionDirection ?? string.Empty).ToLowerInvariant();
            if (d.Contains("r to l") || d.Contains("rh to lh") || d.Contains("rtol"))
                return "R to L";
            return "L to R";
        }

        private static bool SizeMatches(string a, string b)
        {
            return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
        }

        private static bool DirMatches(string a, string b)
        {
            return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUiDimension(string name)
        {
            return string.Equals(name, "bd", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "nd", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "th", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "sh", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "mn", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "vialsize", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "gt", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>First signed number in text ("250H" -&gt; 250, "2 ml" -&gt; 2), or null.</summary>
        private static double? FirstNumber(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var m = System.Text.RegularExpressions.Regex.Match(text, @"-?\d+(\.\d+)?");
            double v;
            if (m.Success && double.TryParse(m.Value,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out v))
                return v;

            return null;
        }

        /// <summary>
        /// The gripper-type digit: the number right after the FIRST 'x' in the gripper code
        /// ("20x3x1320" -&gt; 3). Returned only when it is 1..4; anything else (or no gripper)
        /// gives the default 0.
        /// </summary>
        private static int GripperTypeDigit(string gripperName)
        {
            if (string.IsNullOrWhiteSpace(gripperName))
                return 0;

            var m = System.Text.RegularExpressions.Regex.Match(gripperName, @"[xX](\d+)");
            int n;
            if (m.Success && int.TryParse(m.Groups[1].Value, out n) && n >= 1 && n <= 4)
                return n;

            return 0;
        }

        private static bool IsMissing(string raw)
        {
            return (raw ?? string.Empty)
                .IndexOf("MISSING IN EXCEL", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool TryParseNumber(string raw, out double value)
        {
            return double.TryParse(
                (raw ?? string.Empty).Trim(),
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture,
                out value);
        }

        private static void AddUiDimension(
            System.Collections.Generic.Dictionary<string, double> vars,
            string name, double? uiValue, string size, string dir)
        {
            if (uiValue.HasValue)
            {
                vars[name] = uiValue.Value;
            }
            else
            {
                LoggerService.Warning("GenerationPlanner",
                    $"   NON-STANDARD {size} ({dir}): UI dimension '{name}' was not entered " +
                    "on the parts page - the skeleton keeps its current value for it.");
            }
        }

        /// <summary>
        /// SCOPED to the utilities-tank sheets ONLY. Their conditional exhaust-
        /// piping rows (P7.x conveyor / P8.x turntable) name the piping only as a mate CHILD -
        /// it is not in the "Parts to be inserted" block, so the engine would have nothing to
        /// mate. For those sheets, resolve the piping file (col L folder + col I code) and
        /// flag every non-skipped mate row whose child is NOT already an insert, so the engine
        /// inserts it before mating. Only the row whose conveyor/turntable condition applies is
        /// still active here (the other was marked Skipped), so exactly the selected variant is
        /// flagged - small on conveyor, large on turntable. Nothing on any other sheet is touched.
        /// </summary>
        private static void FlagUtilitiesConditionalAutoInserts(ModulePlan plan, PathResolver paths)
        {
            if (plan == null || !plan.SheetFound)
                return;

            // Tank sheets that name the exhaust piping ONLY as a mate child (never in their
            // "Parts to be inserted" block): the Utilities 1/2/3 tanks AND the Gemu utilities tank
            // (Diaphragm valve-Gemu), which replaces the default Utilities tank when
            // UtilityValveMake=Gemu. Without this, the tank's MRC-EPAMT/MRA-EPAMT mount is
            // left empty and the row is mis-reported as a lost either/or alternative.
            bool isTankWithPipingChild =
                string.Equals(plan.SheetName, "Utilities 1 tank", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(plan.SheetName, "Utilities 2 tank", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(plan.SheetName, "Utilities 3 tank", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(plan.SheetName, "Diaphragm valve-Gemu", StringComparison.OrdinalIgnoreCase);
            if (!isTankWithPipingChild)
                return;

            // Part codes already handled by the "Parts to be inserted" block (e.g. the tank) -
            // never auto-insert those; the engine inserts them normally.
            var inserted = new HashSet<string>(
                plan.Inserts.Where(i => !string.IsNullOrWhiteSpace(i.PartCode)).Select(i => i.PartCode.Trim()),
                StringComparer.OrdinalIgnoreCase);

            foreach (MateRow mate in plan.Mates)
            {
                if (mate.Skipped)
                    continue;   // condition not met (e.g. a turntable row on a conveyor machine)
                if (string.IsNullOrWhiteSpace(mate.ChildCode))
                    continue;
                if (inserted.Contains(mate.ChildCode.Trim()))
                    continue;   // the tank etc. - already inserted by the insert block

                string path = paths.FindPartFile(plan.Folder, mate.ChildCode, mate.ChildFolder);
                mate.ResolvedChildPath = path;
                mate.ChildFileFound = path != null;
                mate.AutoInsert = true;

                LoggerService.Log("GenerationPlanner",
                    $"   AUTO-INSERT FLAG {mate.ParentSr} [{mate.ChildCode}] on '{plan.SheetName}' " +
                    (path != null
                        ? $"-> will be inserted then mated if absent (file: {path})."
                        : $"-> file NOT FOUND under folder '{mate.ChildFolder}'; the engine will report it."));
            }
        }

        /// <summary>
        /// A mate row annotated "to be inserted for all instances of parent file" fits ONE
        /// child per parent instance (the transport-height delrin spacer goes on every
        /// machine leg). The sheet's insert block brings in a single copy, so the engine
        /// needs the file path to insert the extra copies - resolve it here, from the row's
        /// own col L folder, the same way the conditional Utilities piping is resolved.
        /// Rows on any other sheet are untouched: nothing sets the flag there.
        /// </summary>
        private static void ResolveAllInstanceMateChildren(ModulePlan plan, PathResolver paths)
        {
            if (plan == null || !plan.SheetFound)
                return;

            foreach (MateRow mate in plan.Mates)
            {
                if (!mate.AllParentInstances || mate.Skipped)
                    continue;

                if (string.IsNullOrWhiteSpace(mate.ChildCode))
                    continue;

                if (!string.IsNullOrEmpty(mate.ResolvedChildPath))
                    continue;   // already resolved (auto-insert / vial-driven row)

                string path = paths.FindPartFile(plan.Folder, mate.ChildCode, mate.ChildFolder);
                mate.ResolvedChildPath = path;
                mate.ChildFileFound = path != null;

                LoggerService.Log("GenerationPlanner",
                    $"   ALL-INSTANCES {mate.ParentSr} [{mate.ChildCode}] on '{plan.SheetName}': one copy " +
                    "per instance of parent " +
                    $"'{mate.ParentCode}'" +
                    (string.IsNullOrWhiteSpace(mate.ParentNestedInside)
                        ? string.Empty
                        : $" (nested inside '{mate.ParentNestedInside}')") +
                    (path != null
                        ? $" - extra copies from: {path}."
                        : $" - file NOT FOUND under folder '{mate.ChildFolder}'; only the copy from the " +
                          "insert block can be fitted, the engine will report the rest."));
            }
        }

        // The turn table sub-assembly coordinate that every vial-GUIDE change part
        // mates onto (both LH "TurnTableLR" and RH "TurnTableRL" sheets). Structural
        // turntable mates use MRC-MEA / MRC-TTCMT / MRC-TTETP / MRC-TMT etc. - never
        // this - so it cleanly tells a guide row from a structural one even when the
        // two share an Sr number, which the RH sheet does (P1.2/P1.3/P1.4).
        private const string VialGuideParentCoordinate = "MRC-TTSA";

        /// <summary>
        /// True when this mate row is a vial-GUIDE band row (the ones driven by
        /// CumulativeMatesByVialSize), as opposed to a structural mate that happens to
        /// reuse the same Sr. Guide rows mate onto the turn table sub-assembly
        /// (parent coordinate MRC-TTSA); a guide-specific child coordinate (…TTGUIDE…)
        /// is accepted as a fallback in case a sheet omits the parent coordinate.
        /// </summary>
        private static bool IsVialGuideRow(MateRow mate)
        {
            if (mate == null)
                return false;

            if (string.Equals(mate.ParentCoordinate, VialGuideParentCoordinate,
                    StringComparison.OrdinalIgnoreCase))
                return true;

            return !string.IsNullOrEmpty(mate.ChildCoordinate) &&
                   mate.ChildCoordinate.IndexOf("TTGUIDE", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Adds the change parts that a vial-size band activated. Those parts are
        /// NOT in the sheet's top insert block - only the mate row names them - so
        /// without this the mate would fail with "child not present in assembly".
        /// The file is resolved from the mate row's own folder column.
        /// </summary>
        private static void AddVialBandInserts(ModulePlan plan, PathResolver paths)
        {
            if (plan.AutoInsertForMates.Count == 0)
                return;

            var already = new HashSet<string>(
                plan.Inserts.Select(i => i.PartCode).Where(c => !string.IsNullOrWhiteSpace(c)),
                StringComparer.OrdinalIgnoreCase);

            int nextOrder = plan.Inserts.Count == 0 ? 1 : plan.Inserts.Max(i => i.Order) + 1;

            foreach (MateRow mate in plan.Mates)
            {
                if (mate.Skipped)
                    continue;

                // Only real guide rows are vial-band driven. A structural mate reusing a
                // band Sr (RH sheet) must never be pulled into the auto-insert path.
                if (!IsVialGuideRow(mate))
                    continue;

                if (!plan.AutoInsertForMates.Any(sr =>
                        string.Equals(sr, mate.ParentSr, StringComparison.OrdinalIgnoreCase)))
                    continue;

                if (string.IsNullOrWhiteSpace(mate.ChildCode))
                {
                    // e.g. the 250 ml turntable guide has no part code in the sheet.
                    LoggerService.Warning("GenerationPlanner",
                        $"   VIAL BAND {mate.ParentSr}: no child part code in the sheet " +
                        $"(coordinate '{mate.ChildCoordinate}'); nothing to insert - skipping this band.");

                    mate.Skipped = true;
                    continue;
                }

                if (already.Contains(mate.ChildCode))
                    continue;

                string resolved =
                    paths.FindPartFile(plan.Folder, mate.ChildCode, mate.ChildFolder);

                var item = new InsertItem
                {
                    Order = nextOrder++,
                    PartCode = mate.ChildCode,
                    ExcelFolder = mate.ChildFolder,
                    ExcelRow = mate.ExcelRow,
                    ResolvedPath = resolved,
                    FileFound = resolved != null
                };

                plan.Inserts.Add(item);
                already.Add(item.PartCode);

                LoggerService.Debug("GenerationPlanner",
                    $"   VIAL BAND INSERT #{item.Order} {item.PartCode} -> " +
                    (item.FileFound ? item.ResolvedPath : "*** FILE MISSING ***"));

                if (!item.FileFound)
                {
                    // Agreed behaviour: flag it and carry on rather than stopping.
                    LoggerService.Warning("GenerationPlanner",
                        $"   VIAL BAND {mate.ParentSr}: change part '{item.PartCode}' not found on disk; " +
                        "the mate will be skipped at run time.");
                }
            }
        }

        private static void WarnUnmatedInserts(ModulePlan plan, List<string> skip)
        {
            var matedCodes = new HashSet<string>(
                plan.Mates
                    .Where(m => !m.Skipped)
                    .Select(m => m.ChildCode)
                    .Where(c => !string.IsNullOrWhiteSpace(c)),
                StringComparer.OrdinalIgnoreCase);

            foreach (InsertItem item in plan.Inserts)
            {
                if (item.Skipped)
                    continue;

                if (!matedCodes.Contains(item.PartCode))
                {
                    LoggerService.Warning("GenerationPlanner",
                        $"   Inserted part '{item.PartCode}' has no active mate row in sheet '{plan.SheetName}'.");
                }
            }
        }

        private static void LogSummary(List<ModulePlan> plans)
        {
            int folderMissing = plans.Count(p => !p.FolderFound);
            int sheetMissing = plans.Count(p => !p.SheetFound);
            int fileMissing = plans.Sum(p => p.Inserts.Count(i => !i.Skipped && !i.FileFound));
            int inserts = plans.Sum(p => p.Inserts.Count(i => !i.Skipped));
            int mates = plans.Sum(p => p.Mates.Count(m => !m.Skipped));

            LoggerService.Section("GenerationPlanner",
                "PLAN SUMMARY",
                $"{plans.Count} modules | {inserts} inserts | {mates} active mates | " +
                $"{folderMissing} folders missing | {sheetMissing} sheets missing | {fileMissing} files missing");
        }

        /// <summary>
        /// One CONSOLIDATED pre-flight report of everything that will be ABSENT from the build -
        /// missing part files, missing sheets, empty sheets - gathered across the WHOLE plan and
        /// printed as a single block at the end of the (SolidWorks-free) dry run. The point is to
        /// let the operator fix every CAD/workbook gap in ONE pass instead of discovering them one
        /// slow run at a time. Read-only: it does NOT stop the run (the engine still builds what it
        /// can), it just surfaces the gaps up front where they are easy to see.
        ///
        /// LIMIT: a part that is PRESENT but MISSING a required mate coordinate (e.g. MRC-M6x30 /
        /// MRC-DBCON) cannot be detected here - reading a part's coordinate systems needs the file
        /// open in SolidWorks - so those still surface during the COM phase, not in this report.
        /// </summary>
        private static void LogPreflightValidation(List<ModulePlan> plans)
        {
            var missingFiles = new List<string>();
            var missingSheets = new List<string>();
            var emptySheets = new List<string>();

            foreach (ModulePlan plan in plans)
            {
                if (!plan.SheetFound)
                {
                    missingSheets.Add($"'{plan.Field}={plan.Value}' -> sheet '{plan.SheetName}' not in this workbook");
                    continue;   // no sheet -> nothing else to validate for this module
                }

                if (plan.Inserts.Count == 0 && plan.Mates.Count == 0)
                    emptySheets.Add($"'{plan.Field}={plan.Value}' -> sheet '{plan.SheetName}' is empty");

                // Insert-block parts that could not be found on disk.
                foreach (InsertItem item in plan.Inserts)
                {
                    if (item.Skipped || item.FileFound)
                        continue;
                    missingFiles.Add(
                        $"{item.PartCode}  [module '{plan.Field}={plan.Value}', sheet '{plan.SheetName}', insert row {item.ExcelRow}]");
                }

                // Mate children the ENGINE itself must insert (auto-insert / vial-driven /
                // all-instance rows) but whose file did not resolve. Ordinary mates are excluded
                // on purpose: their child is inserted by another sheet, so no file is expected on
                // the mate row and a null path there is normal, not a problem.
                foreach (MateRow mate in plan.Mates)
                {
                    if (mate.Skipped)
                        continue;
                    if (!(mate.AutoInsert || mate.VialDrivenRow || mate.AllParentInstances))
                        continue;
                    if (string.IsNullOrWhiteSpace(mate.ChildCode) || mate.ChildFileFound)
                        continue;
                    missingFiles.Add(
                        $"{mate.ChildCode}  [module '{plan.Field}={plan.Value}', sheet '{plan.SheetName}', mate {mate.ParentSr} row {mate.ExcelRow}]");
                }
            }

            int total = missingFiles.Count + missingSheets.Count + emptySheets.Count;

            if (total == 0)
            {
                LoggerService.Section("GenerationPlanner",
                    "PRE-FLIGHT VALIDATION",
                    "no missing part files or sheets - every referenced part resolved on disk.");
                return;
            }

            LoggerService.Section("GenerationPlanner",
                "PRE-FLIGHT VALIDATION",
                $"{total} issue(s) - the run will PROCEED, but each item below will be ABSENT from " +
                "the build. Fix these in the vault/workbook, then re-run.");

            if (missingFiles.Count > 0)
            {
                LoggerService.Warning("GenerationPlanner",
                    $">>> MISSING PART FILES ({missingFiles.Count}) - not on disk, will NOT be inserted:");
                foreach (string s in missingFiles.Distinct())
                    LoggerService.Warning("GenerationPlanner", "        - " + s);
            }

            if (missingSheets.Count > 0)
            {
                LoggerService.Warning("GenerationPlanner",
                    $">>> SELECTED OPTIONS WITH NO SHEET ({missingSheets.Count}) - contribute nothing to the build:");
                foreach (string s in missingSheets.Distinct())
                    LoggerService.Warning("GenerationPlanner", "        - " + s);
            }

            if (emptySheets.Count > 0)
            {
                LoggerService.Warning("GenerationPlanner",
                    $">>> EMPTY SHEETS ({emptySheets.Count}) - present but no parts/mates, fill them in:");
                foreach (string s in emptySheets.Distinct())
                    LoggerService.Warning("GenerationPlanner", "        - " + s);
            }
        }
    }
}
