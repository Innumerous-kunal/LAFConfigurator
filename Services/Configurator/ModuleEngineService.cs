using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using SolidWorks.Interop.sldworks;
using System;
using System.Collections.Generic;
using System.Linq;

namespace LAFConfigurator.Services.Configurator
{
    /// <summary>
    /// Executes a set of ModulePlans against the open working assembly: inserts each
    /// module's top-block parts (in order), then applies its mate rows. Continues on
    /// every error and logs it, so one bad part or coordinate never aborts the run.
    /// This replaces the old hardcoded single-infeed insert/float/mate.
    /// </summary>
    public class ModuleEngineService
    {
        private readonly SolidWorksGenerationService _sw;
        private readonly MateService _mate;
        private readonly ComponentService _components;
        private readonly string _masterCode;

        // One concise line per insert/mate that did NOT complete (missing child, missing
        // coordinate, an unmated either/or alternative, a copy/insert failure). Each is
        // already logged in full where it happens; this collects them so the end-of-run
        // summary can list "whichever failed" in one place instead of scattered through a
        // half-hour log. Reset at the start of every Run().
        private readonly List<string> _failures = new List<string>();

        // The components THIS module inserted fresh, keyed by part code. When a part code
        // also exists embedded in the master (conveyor end plate 050929_CON, the HMI unit),
        // the tree holds two copies with the same code; FindComponentByCode returns "the
        // first", which is non-deterministic and often the OLD embedded one. Mates must bind
        // to the copy the sheet just inserted, so RunInserts records it here and the mate
        // phase (child + parent resolution) prefers it. Cleared at the start of every module
        // so a held COM reference is never used across a checkpoint save (where it could go
        // stale) - the duplicate-code insert and its mates always live in the same sheet.
        private readonly Dictionary<string, Component2> _freshThisModule =
            new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);

        public ModuleEngineService(
            SolidWorksGenerationService sw,
            MateService mate,
            ComponentService components,
            string masterCode)
        {
            _sw = sw;
            _mate = mate;
            _components = components;
            _masterCode = masterCode;

            LoggerService.Log("ModuleEngine", "Master (top assembly) code = " + _masterCode);
        }

        public void Run(List<ModulePlan> plans)
        {
            if (plans == null || plans.Count == 0)
            {
                LoggerService.Warning("ModuleEngine", "No modules to run.");
                return;
            }

            _failures.Clear();

            // Make sure the master's components are fully resolved so their coordinate
            // systems can be selected. (DumpCoordinateSystems is available for diagnosis
            // but not called here: on a 1700+ component master it takes many minutes.)
            _sw.ResolveLightweightComponents();

            int inserted = 0;
            int mated = 0;
            int problems = 0;
            int builtIn = 0;

            foreach (ModulePlan plan in plans)
            {
                // Terminate checkpoint. Safe here: every module that changed anything has
                // already been checkpoint-saved below, so no completed work is lost.
                GenerationCancellation.ThrowIfCancelled("module " + plan.SheetName);

                LoggerService.SubSection("ModuleEngine",
                    $"MODULE  {plan.Field}={plan.Value}  |  sheet '{plan.SheetName}'");

                // Fresh-insert tracking is per-module: the copy a sheet inserts is only
                // ever mated within that same sheet, and clearing here means a held
                // Component2 is never reused after the checkpoint save between modules.
                _freshThisModule.Clear();

                if (!plan.SheetFound)
                {
                    LoggerService.Warning("ModuleEngine", "Sheet not found; skipping module: " + plan.SheetName);
                    continue;
                }

                if (plan.Inserts.Count == 0 && plan.Mates.Count == 0)
                {
                    LoggerService.Warning("ModuleEngine", "Empty sheet (no parts, no mates): " + plan.SheetName);
                    continue;
                }

                int before = inserted + mated;

                inserted += RunInserts(plan, ref problems);
                mated += RunMates(plan, ref problems, ref builtIn, ref inserted);

                // Checkpoint after every module that actually changed something. A run
                // takes half an hour and SOLIDWORKS has faulted at the very end before
                // now, taking the whole assembly with it - written work survives that,
                // unwritten work does not. Modules that did nothing are not worth the
                // write. (Skipped when nothing changed, so an empty sheet costs nothing.)
                if (inserted + mated > before)
                    _sw.SaveWithoutRebuild($"module '{plan.SheetName}'");
            }

            // List every insert/mate that did not complete, in one place. Some are
            // expected (either/or alternatives - only one applies; the wrong-infeed
            // exhaust piping is one of these), which is why the reason is spelled out on
            // each line rather than just a count. The run already continued past them all.
            if (_failures.Count > 0)
            {
                LoggerService.Section("ModuleEngine",
                    $"FAILED / UNPLACED ITEMS ({_failures.Count})",
                    "Each is logged in full above; the run continued past all of them. " +
                    "Lines marked '(alternative)' are expected when a sheet lists either/or options.");

                foreach (string f in _failures)
                    LoggerService.Warning("ModuleEngine", "   >>> " + f);
            }

            string builtInPart = builtIn > 0 ? $" | {builtIn} already built in" : string.Empty;

            LoggerService.Section("ModuleEngine",
                "ENGINE SUMMARY",
                $"{inserted} inserted | {mated} mated{builtInPart} | {problems} problems " +
                $"({_failures.Count} listed above)");
        }

        //------------------------------------------------------
        // Insert phase: every top-block part, in order, floated.
        //------------------------------------------------------

        private int RunInserts(ModulePlan plan, ref int problems)
        {
            int count = 0;

            // A vial-driven sheet's top block lists EVERY option - all eight grippers,
            // every starwheel size - because it is a catalogue, not an instruction. The
            // machine gets only the rows columns M/N selected, and those are inserted
            // one per row further down. Running the block as well fits the whole
            // catalogue: six grippers that do not belong, plus a second copy of the one
            // that does.
            if (!string.IsNullOrWhiteSpace(plan.VialDriven))
            {
                if (plan.Inserts.Count > 0)
                {
                    LoggerService.Log("ModuleEngine",
                        $"Sheet '{plan.SheetName}' is vial-driven: its {plan.Inserts.Count}-part insert " +
                        "block is a catalogue of every option and is NOT inserted. Only the rows " +
                        "selected by columns M/N are fitted.");
                }

                return 0;
            }

            foreach (InsertItem item in plan.Inserts)
            {
                GenerationCancellation.ThrowIfCancelled("insert " + item.PartCode);

                // This variant does not use this alternative (SkipInserts rule).
                if (item.Skipped)
                {
                    LoggerService.Debug("ModuleEngine",
                        $"INSERT skipped by rule: {item.PartCode}");
                    continue;
                }

                // A generated variant SUPERSEDES a standard assembly. If the master
                // already contains that standard assembly, swap it for the variant:
                // inserting instead would leave the original in place, and the
                // original is the one carrying the OLD value.
                if (!string.IsNullOrWhiteSpace(item.ReplacesCode) &&
                    item.FileFound && !string.IsNullOrEmpty(item.ResolvedPath))
                {
                    Component2 superseded =
                        _components.FindComponentByCode(_sw.ActiveAssembly, item.ReplacesCode, false);

                    if (superseded != null)
                    {
                        LoggerService.Warning("ModuleEngine",
                            $"The master already contains the standard '{item.ReplacesCode}'. " +
                            $"REPLACING it with the generated variant '{item.PartCode}' " +
                            "(inserting as well would leave the unchanged original in the machine).");

                        try
                        {
                            if (_sw.ReplaceComponentFile(superseded, item.ResolvedPath))
                            {
                                count++;
                                continue;   // replaced: nothing to insert
                            }

                            problems++;
                            LoggerService.Warning("ModuleEngine",
                                $"Could not replace '{item.ReplacesCode}' with '{item.PartCode}'; " +
                                "falling back to inserting the variant (the original will still be present).");
                        }
                        catch (Exception ex)
                        {
                            problems++;
                            LoggerService.Error("ModuleEngine", ex);
                        }
                    }
                    else
                    {
                        LoggerService.Log("ModuleEngine",
                            $"Standard '{item.ReplacesCode}' is not in the master; " +
                            $"inserting the variant '{item.PartCode}' normally.");
                    }
                }

                // A sheet's insert block ALWAYS brings in a fresh copy from its own path
                // and mates THAT copy - even when the same code is already embedded in the
                // master (the conveyor end plate and the HMI/MCU unit are, so the tree ends
                // up with two copies of one code). Reusing the old embedded instance left
                // mates hanging off the stale part; instead we insert fresh, hide the old
                // copy/copies, and register the new one as the mate target.
                if (!item.FileFound || string.IsNullOrEmpty(item.ResolvedPath))
                {
                    // Nothing to insert from. If a copy is already present, fall back to it
                    // (and still mate that one); otherwise it is a genuine missing file.
                    Component2 already =
                        _components.FindComponentByCode(_sw.ActiveAssembly, item.PartCode, false);

                    if (already != null)
                    {
                        LoggerService.Warning("ModuleEngine",
                            $"'{item.PartCode}': no insert file found under the sheet path, but a copy is " +
                            "already in the assembly - using that instance and mating it.");
                        _freshThisModule[item.PartCode] = already;
                        try { _components.FloatComponent(_sw.ActiveAssembly, already); }
                        catch (Exception ex)
                        {
                            LoggerService.Warning("ModuleEngine",
                                $"Could not float existing '{item.PartCode}': {ex.Message}");
                        }
                        continue;
                    }

                    problems++;
                    LoggerService.Warning("ModuleEngine",
                        $"INSERT skipped, file missing for part '{item.PartCode}'.");
                    _failures.Add($"INSERT '{item.PartCode}' [sheet '{plan.SheetName}' row {item.ExcelRow}]: file not found.");
                    continue;
                }

                try
                {
                    Component2 comp = _sw.InsertAssembly(item.ResolvedPath);

                    // Free the component so mates can position it.
                    _components.FloatComponent(_sw.ActiveAssembly, comp);

                    // Mate THIS instance, never the old embedded one that shares the code.
                    _freshThisModule[item.PartCode] = comp;

                    // Hide any OTHER copy of this code (an old one embedded in the master).
                    // Compare by instance name so we never hide the copy just inserted. Scan
                    // AFTER inserting so we catch the old copy regardless of when it resolves.
                    HideOldDuplicates(item.PartCode, comp);

                    count++;
                    LoggerService.Log("ModuleEngine", $"Inserted and floated '{item.PartCode}'.");
                }
                catch (Exception ex)
                {
                    problems++;
                    LoggerService.Error("ModuleEngine",
                        new Exception($"INSERT failed for '{item.PartCode}': {ex.Message}", ex));
                    _failures.Add($"INSERT '{item.PartCode}' [sheet '{plan.SheetName}' row {item.ExcelRow}]: {ex.Message}");
                }
            }

            return count;
        }

        //------------------------------------------------------
        // Mate phase: group OR-alternatives, mate first present parent.
        //------------------------------------------------------

        private int RunMates(ModulePlan plan, ref int problems, ref int builtIn, ref int inserted)
        {
            int count = 0;

            // Parent mounting points that several rows compete for. The sheets express
            // "either/or" CHILDREN by repeating one parent coordinate on two rows (the
            // 250ml tray vs the standard tray; the small vs the large effluent unit).
            // Only one can ever be mated - two parts cannot occupy one coordinate - so
            // the loser is expected to be absent, and saying so beats a bare "missing".
            HashSet<string> contested = FindContestedParents(plan.Mates);

            foreach (List<MateRow> group in GroupMates(plan.Mates))
            {
                MateRow primary = group[0];

                GenerationCancellation.ThrowIfCancelled("mate " + primary.ParentSr);

                if (primary.Skipped)
                {
                    LoggerService.Debug("ModuleEngine", $"MATE skipped by rule: {primary.ParentSr}");
                    continue;
                }

                // Every mate problem names its source row, so the sheet can be
                // corrected without hunting for which line caused it.
                string where = $"[sheet '{plan.SheetName}' row {primary.ExcelRow}]";

                if (string.IsNullOrWhiteSpace(primary.ChildCode) ||
                    string.IsNullOrWhiteSpace(primary.ChildCoordinate))
                {
                    problems++;
                    LoggerService.Warning("ModuleEngine",
                        $"MATE {primary.ParentSr} {where}: the row has no child part code " +
                        $"(col I = '{primary.ChildCode}') or no child coordinate " +
                        $"(col K = '{primary.ChildCoordinate}'); cannot mate.");
                    _failures.Add($"MATE {primary.ParentSr} {where}: no child part code / coordinate.");
                    continue;
                }

                // A vial-driven row brings its own component in. These sheets fit the
                // SAME file at several positions - one common-wash nozzle serves five
                // mounting points - so the part is inserted once PER ROW and mated
                // straight away. Looking it up by code afterwards could only ever
                // return the first instance, leaving the other positions empty.
                if (primary.VialDrivenRow)
                {
                    if (InsertAndMateVialDrivenRow(group, primary, where, ref problems, ref inserted))
                        count++;

                    continue;
                }

                // Prefer the copy this module inserted: when the child code is also embedded
                // in the master (conveyor/HMI parts), a plain lookup could return the old one.
                Component2 child = ResolveFreshOrFind(primary.ChildCode);

                // Conditional Utilities exhaust-piping rows (Utilities 1/2 tank only): the
                // piping is named only as a mate child, so INSERT it here before mating - but
                // ONLY when it is absent. If it is already present (embedded in the tank, or
                // inserted by an earlier row such as P8.1 before P8.2), do NOT insert a
                // duplicate: skip and move ahead. Flagged per-row by the planner.
                if (primary.AutoInsert)
                {
                    if (child != null)
                    {
                        builtIn++;
                        LoggerService.Log("ModuleEngine",
                            $"AUTO-INSERT {primary.ParentSr} {where}: '{primary.ChildCode}' is already in the " +
                            "assembly (embedded in the tank or inserted by a prior row); duplicate skipped, moving on.");
                        continue;
                    }

                    if (!primary.ChildFileFound || string.IsNullOrEmpty(primary.ResolvedChildPath))
                    {
                        problems++;
                        LoggerService.Warning("ModuleEngine",
                            $"AUTO-INSERT {primary.ParentSr} {where}: '{primary.ChildCode}' should be inserted " +
                            $"(conditional Utilities piping) but its file was NOT found under col L folder " +
                            $"'{primary.ChildFolder}'. Place the file there. Not inserted/mated.");
                        _failures.Add($"AUTO-INSERT {primary.ParentSr} {where}: '{primary.ChildCode}' file not found (col L '{primary.ChildFolder}').");
                        continue;
                    }

                    try
                    {
                        child = _sw.InsertAssembly(primary.ResolvedChildPath);
                        _components.FloatComponent(_sw.ActiveAssembly, child);
                        inserted++;
                        LoggerService.Log("ModuleEngine",
                            $"AUTO-INSERT {primary.ParentSr} {where}: inserted '{primary.ChildCode}' from " +
                            $"'{primary.ResolvedChildPath}' (conditional Utilities piping); mating next.");
                    }
                    catch (Exception ex)
                    {
                        problems++;
                        LoggerService.Error("ModuleEngine",
                            new Exception($"AUTO-INSERT failed for '{primary.ChildCode}' at {primary.ParentSr}: {ex.Message}", ex));
                        _failures.Add($"AUTO-INSERT '{primary.ChildCode}' at {primary.ParentSr} {where}: {ex.Message}");
                        continue;
                    }
                }

                // "to be inserted for all instances of parent file": the child goes on EVERY
                // instance of the parent, not just the first one found. The copy the insert
                // block brought in serves the first instance; each further instance gets its
                // own fresh copy. Handled here because the normal path mates exactly once.
                if (primary.AllParentInstances)
                {
                    count += MateEveryParentInstance(
                        group, primary, child, where, ref problems, ref inserted);

                    continue;
                }

                if (child == null)
                {
                    problems++;

                    if (contested.Contains(ParentKey(primary)))
                    {
                        LoggerService.Warning("ModuleEngine",
                            $"MATE {primary.ParentSr} {where}: child '{primary.ChildCode}' is not in the " +
                            $"assembly. Another row mates a DIFFERENT part to the same mounting point " +
                            $"('{primary.ParentCode}' / '{primary.ParentCoordinate}'), so these are " +
                            "alternatives and only one applies. If that is right, add this Sr to " +
                            "SkipMates in configurator.json so it stops being reported as a problem; " +
                            "if this is the one you want, it must be added to the sheet's insert block.");
                        _failures.Add($"MATE {primary.ParentSr} {where}: child '{primary.ChildCode}' not placed (alternative - only one of the either/or options applies).");
                    }
                    else
                    {
                        // DETAILED diagnosis: a mate can only position a child that is ALREADY in
                        // the assembly. If the child is neither in this sheet's "Parts to be
                        // inserted" block nor built into the parent library file, the engine never
                        // inserted it, so the row does nothing. This is exactly why the conditional
                        // exhaust-piping rows (Utilities 1/2 tank P7.x/P8.x) are "not implemented".
                        LoggerService.Warning("ModuleEngine",
                            $"MATE {primary.ParentSr} {where}: NOT INSERTED / NOT MATED - child part " +
                            $"'{primary.ChildCode}' (BOM '{primary.ChildSubassembly}', child coord col K " +
                            $"'{primary.ChildCoordinate}', folder col L '{primary.ChildFolder}') is not in the " +
                            $"assembly, to mate onto parent '{primary.ParentCode}' at col E '{primary.ParentCoordinate}'.");
                        LoggerService.Warning("ModuleEngine",
                            $"   CAUSE {primary.ParentSr}: a mate only positions a child that is ALREADY present. " +
                            "This part is NOT in the sheet's 'Parts to be inserted' block (so it was never inserted) " +
                            "and NOT built into the parent subassembly. FIX: add it to 'Parts to be inserted' so it " +
                            "is inserted before mating (a conditional exhaust-piping part should be inserted only when " +
                            "its row's condition applies), or embed it in the parent library file.");
                        _failures.Add($"MATE {primary.ParentSr} {where}: child '{primary.ChildCode}' NOT INSERTED (absent from 'Parts to be inserted' block and not embedded in parent) -> row not implemented.");
                    }

                    continue;
                }

                bool alreadyBuiltIn;

                if (TryMateAgainstCandidates(group, primary, child, out alreadyBuiltIn))
                {
                    if (alreadyBuiltIn)
                        builtIn++;
                    else
                        count++;
                }
                else
                {
                    problems++;
                    LoggerService.Warning("ModuleEngine",
                        $"MATE {primary.ParentSr} {where}: none of the alternative parents could be " +
                        $"mated (tried: {string.Join(", ", group.Select(g => g.ParentCode))}).");
                    _failures.Add($"MATE {primary.ParentSr} {where}: child '{primary.ChildCode}' present but no parent could be mated (tried: {string.Join(", ", group.Select(g => g.ParentCode))}).");
                }
            }

            return count;
        }

        /// <summary>
        /// Inserts this row's own copy of the change part, frees it, and mates it.
        /// Returns true when the mate was made. Any failure is logged against the
        /// sheet row and the run continues - one missing gripper must not stop the
        /// remaining positions from being fitted.
        /// </summary>
        private bool InsertAndMateVialDrivenRow(
            List<MateRow> group,
            MateRow primary,
            string where,
            ref int problems,
            ref int inserted)
        {
            if (!primary.ChildFileFound || string.IsNullOrEmpty(primary.ResolvedChildPath))
            {
                problems++;
                LoggerService.Warning("ModuleEngine",
                    $"MATE {primary.ParentSr} {where}: '{primary.ChildCode}' was selected " +
                    $"([{primary.SelectorM} / {primary.SelectorN}]) but its file was not found; " +
                    "skipping this position.");
                _failures.Add($"MATE {primary.ParentSr} {where}: '{primary.ChildCode}' [{primary.SelectorM} / {primary.SelectorN}] file not found.");
                return false;
            }

            Component2 child;

            try
            {
                child = _sw.InsertAssembly(primary.ResolvedChildPath);
                _components.FloatComponent(_sw.ActiveAssembly, child);
                inserted++;

                LoggerService.Log("ModuleEngine",
                    $"Inserted and floated '{primary.ChildCode}' for {primary.ParentSr} " +
                    $"[{primary.SelectorM} / {primary.SelectorN}].");
            }
            catch (Exception ex)
            {
                problems++;
                LoggerService.Error("ModuleEngine",
                    new Exception($"INSERT failed for '{primary.ChildCode}' at {primary.ParentSr}: {ex.Message}", ex));
                _failures.Add($"INSERT '{primary.ChildCode}' at {primary.ParentSr} {where}: {ex.Message}");
                return false;
            }

            bool ignored;

            bool mated = TryMateAgainstCandidates(group, primary, child, out ignored);

            // Swap-in change parts: every non-standard vial's change part mates to the
            // SAME single guide-plate mount and therefore overlaps in space. Only the
            // first stays visible; hide the rest in place (mate is kept) so the operator
            // swaps vials by show/hide. Best-effort - a failed hide must not fail the run.
            if (primary.HideAfterMount)
            {
                try
                {
                    _components.HideComponent(_sw.ActiveAssembly, child);
                    LoggerService.Log("ModuleEngine",
                        $"Hid swap-in '{primary.ChildCode}' after mounting " +
                        "(only one change part is shown at a time; swap by show/hide).");
                }
                catch (Exception ex)
                {
                    LoggerService.Warning("ModuleEngine",
                        $"Could not hide swap-in '{primary.ChildCode}' after mounting: {ex.Message} " +
                        "(it stays visible; hide it by hand).");
                }
            }

            if (mated)
                return true;

            problems++;
            LoggerService.Warning("ModuleEngine",
                $"MATE {primary.ParentSr} {where}: '{primary.ChildCode}' was inserted but could not " +
                $"be mated (tried: {string.Join(", ", group.Select(g => g.ParentCode))}). " +
                "It is in the assembly, unconstrained.");
            _failures.Add($"MATE {primary.ParentSr} {where}: '{primary.ChildCode}' inserted but not mated (unconstrained; tried: {string.Join(", ", group.Select(g => g.ParentCode))}).");

            return false;
        }

        /// <summary>
        /// Fits the child to EVERY instance of the parent in the tree - the sheet's
        /// "to be inserted for all instances of parent file" note. The transport-height
        /// delrin spacer is the case this exists for: the machine has several MACHINE LEG
        /// ASSEMBLY instances and each needs its own spacer at MRC-LEMT.
        ///
        /// <paramref name="first"/> is the copy the sheet's insert block already brought in;
        /// it serves the first instance, and every further instance gets a freshly inserted
        /// copy from the planner-resolved path. Returns how many mates were made. A failure
        /// on one instance is logged and the remaining instances are still fitted.
        /// </summary>
        private int MateEveryParentInstance(
            List<MateRow> group,
            MateRow primary,
            Component2 first,
            string where,
            ref int problems,
            ref int inserted)
        {
            // Every instance of every alternative parent code on this group, in tree order.
            var targets = new List<KeyValuePair<MateRow, Component2>>();

            foreach (MateRow candidate in group)
            {
                if (string.IsNullOrWhiteSpace(candidate.ParentCode))
                    continue;

                foreach (Component2 p in
                         _components.FindAllComponentsByCode(_sw.ActiveAssembly, candidate.ParentCode))
                    targets.Add(new KeyValuePair<MateRow, Component2>(candidate, p));
            }

            if (targets.Count == 0)
            {
                // No instance in the tree. The parent may still be the master itself, which is
                // not a component - fall back to the ordinary single mate, which knows that case.
                if (first != null)
                {
                    bool ignored;
                    if (TryMateAgainstCandidates(group, primary, first, out ignored))
                    {
                        LoggerService.Log("ModuleEngine",
                            $"MATE {primary.ParentSr} {where}: parent '{primary.ParentCode}' is not a " +
                            "component in the tree (it is the top assembly), so the 'all instances' " +
                            "note does not apply; mated once.");
                        return 1;
                    }
                }

                problems++;
                LoggerService.Warning("ModuleEngine",
                    $"MATE {primary.ParentSr} {where}: NOT MATED - no instance of parent " +
                    $"'{primary.ParentCode}' is in the assembly" +
                    (string.IsNullOrWhiteSpace(primary.ParentNestedInside)
                        ? string.Empty
                        : $" (the sheet says it is nested inside '{primary.ParentNestedInside}')") +
                    $", so child '{primary.ChildCode}' has nothing to mate onto. Check the parent " +
                    "part code in col C against the file name in the master.");
                _failures.Add(
                    $"MATE {primary.ParentSr} {where}: parent '{primary.ParentCode}' not found in the " +
                    $"assembly; child '{primary.ChildCode}' not fitted to any instance.");

                return 0;
            }

            LoggerService.Log("ModuleEngine",
                $"MATE {primary.ParentSr} {where}: parent '{primary.ParentCode}' has {targets.Count} " +
                $"instance(s); fitting one '{primary.ChildCode}' to each.");

            // The insert block's copy serves the first instance; the rest are inserted here.
            Component2 spare = first;
            int made = 0;

            for (int i = 0; i < targets.Count; i++)
            {
                GenerationCancellation.ThrowIfCancelled("mate " + primary.ParentSr);

                MateRow candidate = targets[i].Key;
                Component2 parent = targets[i].Value;
                string which = $"instance {i + 1} of {targets.Count}";

                Component2 child = spare;
                spare = null;

                if (child == null)
                {
                    if (!primary.ChildFileFound || string.IsNullOrEmpty(primary.ResolvedChildPath))
                    {
                        problems++;
                        LoggerService.Warning("ModuleEngine",
                            $"MATE {primary.ParentSr} {where} ({which}): a further copy of " +
                            $"'{primary.ChildCode}' is needed but its file was not found under col L " +
                            $"folder '{primary.ChildFolder}'. Place the file there; this instance is " +
                            "left without one.");
                        _failures.Add(
                            $"MATE {primary.ParentSr} {where} ({which}): '{primary.ChildCode}' file not " +
                            $"found (col L '{primary.ChildFolder}').");
                        continue;
                    }

                    try
                    {
                        child = _sw.InsertAssembly(primary.ResolvedChildPath);
                        _components.FloatComponent(_sw.ActiveAssembly, child);
                        inserted++;

                        LoggerService.Log("ModuleEngine",
                            $"Inserted a further '{primary.ChildCode}' for {primary.ParentSr} ({which}).");
                    }
                    catch (Exception ex)
                    {
                        problems++;
                        LoggerService.Error("ModuleEngine",
                            new Exception(
                                $"INSERT failed for '{primary.ChildCode}' at {primary.ParentSr} ({which}): " +
                                ex.Message, ex));
                        _failures.Add(
                            $"INSERT '{primary.ChildCode}' at {primary.ParentSr} {where} ({which}): {ex.Message}");
                        continue;
                    }
                }

                try
                {
                    _mate.CreateCoordinateMate(
                        _sw.ActiveAssembly,
                        parent,
                        candidate.ParentCoordinate,
                        child,
                        primary.ChildCoordinate);

                    made++;

                    LoggerService.Log("ModuleEngine",
                        $"MATED child[{primary.ChildCode} / {primary.ChildCoordinate}] <-> " +
                        $"parent[{candidate.ParentCode} / {candidate.ParentCoordinate}] ({which}).");
                }
                catch (CoordinateSelectException cse)
                {
                    problems++;
                    LoggerService.Warning("ModuleEngine",
                        $"MATE {primary.ParentSr} ({which}): {cse.Message}");
                    _failures.Add($"MATE {primary.ParentSr} {where} ({which}): {cse.Message}");
                }
                catch (Exception ex)
                {
                    problems++;
                    LoggerService.Error("ModuleEngine",
                        new Exception(
                            $"MATE {primary.ParentSr} ({which}) against '{candidate.ParentCode}' failed: " +
                            ex.Message, ex));
                    _failures.Add(
                        $"MATE {primary.ParentSr} {where} ({which}): {ex.Message}");
                }
            }

            LoggerService.Log("ModuleEngine",
                $"MATE {primary.ParentSr} {where}: fitted '{primary.ChildCode}' to {made} of " +
                $"{targets.Count} instance(s) of '{primary.ParentCode}'.");

            return made;
        }

        private bool TryMateAgainstCandidates(
            List<MateRow> group,
            MateRow primary,
            Component2 child,
            out bool alreadyBuiltIn)
        {
            alreadyBuiltIn = false;

            foreach (MateRow candidate in group)
            {
                Component2 parent;
                bool isTop;

                if (!ResolveParent(candidate.ParentCode, out parent, out isTop))
                {
                    LoggerService.Debug("ModuleEngine",
                        $"   alternative parent '{candidate.ParentCode}' is not in this " +
                        "configuration (expected when the sheet lists options); trying the next one.");
                    continue;
                }

                // Both the child and the parent are already rigidly positioned by a library
                // file - either the child is a component OF the parent, or the two are
                // siblings/cousins inside one shared pre-built subassembly (the RH master
                // ships the top plate 425 and its cladding 039072 already assembled inside
                // the machine structure 010878). AddMate5 refuses this (no degrees of freedom
                // left) and used to report it as a hard error. Nothing needs mating - the
                // sheet's intent is already satisfied by the file itself.
                if (!isTop && AlreadyCoPositioned(child, parent))
                {
                    alreadyBuiltIn = true;

                    LoggerService.Log("ModuleEngine",
                        $"MATE {primary.ParentSr}: '{primary.ChildCode}' and parent " +
                        $"'{candidate.ParentCode}' are already positioned by a library file " +
                        "(one is built into the other, or both live inside one shared " +
                        "pre-built subassembly); nothing to mate.");

                    return true;
                }

                try
                {
                    _mate.CreateCoordinateMate(
                        _sw.ActiveAssembly,
                        isTop ? null : parent,
                        candidate.ParentCoordinate,
                        child,
                        primary.ChildCoordinate);

                    LoggerService.Log("ModuleEngine",
                        $"MATED child[{primary.ChildCode} / {primary.ChildCoordinate}] <-> " +
                        $"parent[{candidate.ParentCode} / {candidate.ParentCoordinate}]");

                    return true;
                }
                catch (CoordinateSelectException cse)
                {
                    // Missing coordinate system on an otherwise-present component.
                    LoggerService.Warning("ModuleEngine",
                        $"MATE {primary.ParentSr}: {cse.Message}");
                }
                catch (Exception ex)
                {
                    LoggerService.Error("ModuleEngine",
                        new Exception($"MATE {primary.ParentSr} against '{candidate.ParentCode}' failed: {ex.Message}", ex));
                }
            }

            return false;
        }

        /// <summary>
        /// Hides every copy of <paramref name="code"/> in the assembly EXCEPT the one just
        /// inserted (<paramref name="fresh"/>), matched by instance name. Used when a sheet
        /// re-inserts a part that is also embedded in the master: the old copy stays in place
        /// (hiding is visual only, so the master's own internal mates are untouched) but is
        /// hidden so only the fresh, correctly-mated copy is visible.
        /// </summary>
        private void HideOldDuplicates(string code, Component2 fresh)
        {
            string freshName = null;
            try { freshName = fresh?.Name2; } catch { /* ignore */ }

            List<Component2> all = _components.FindAllComponentsByCode(_sw.ActiveAssembly, code);

            int hidden = 0;
            foreach (Component2 other in all)
            {
                string otherName = null;
                try { otherName = other.Name2; } catch { continue; }

                if (freshName != null &&
                    string.Equals(otherName, freshName, StringComparison.OrdinalIgnoreCase))
                    continue;   // this is the copy we just inserted

                try
                {
                    _components.HideComponent(_sw.ActiveAssembly, other);
                    hidden++;
                }
                catch (Exception ex)
                {
                    LoggerService.Warning("ModuleEngine",
                        $"Could not hide old copy of '{code}' ({otherName}): {ex.Message}");
                }
            }

            if (hidden > 0)
                LoggerService.Warning("ModuleEngine",
                    $"'{code}' also existed in the master ({hidden} old copy/copies); inserted a FRESH copy " +
                    "from the sheet path, hid the old one(s), and the new part is what gets mated.");
        }

        /// <summary>
        /// Resolves a code to a component for mating, preferring the copy THIS module
        /// inserted over any old one sharing the code (the whole point of the fresh-insert
        /// tracking). Falls back to a normal tree search when nothing fresh is registered,
        /// or when the held COM reference has gone stale.
        /// </summary>
        private Component2 ResolveFreshOrFind(string code, bool logMissing = true)
        {
            Component2 fresh;
            if (!string.IsNullOrWhiteSpace(code) &&
                _freshThisModule.TryGetValue(code, out fresh) && fresh != null)
            {
                try
                {
                    // Touch the reference; a stale COM object throws here. If it is still
                    // live, this is the copy to mate.
                    string probe = fresh.Name2;
                    GC.KeepAlive(probe);
                    return fresh;
                }
                catch
                {
                    _freshThisModule.Remove(code);
                }
            }

            return _components.FindComponentByCode(_sw.ActiveAssembly, code, logMissing);
        }

        private static string ParentKey(MateRow row)
        {
            return (row.ParentCode ?? string.Empty) + "|" + (row.ParentCoordinate ?? string.Empty);
        }

        /// <summary>
        /// Parent mounting points (code + coordinate) that more than one DISTINCT child
        /// competes for. Rows sharing a key are either/or alternatives: a coordinate can
        /// hold one part, so at most one of them can succeed by design.
        /// </summary>
        private static HashSet<string> FindContestedParents(List<MateRow> mates)
        {
            var childrenPerParent = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (MateRow m in mates)
            {
                if (string.IsNullOrWhiteSpace(m.ChildCode) ||
                    string.IsNullOrWhiteSpace(m.ParentCoordinate))
                    continue;

                string key = ParentKey(m);

                HashSet<string> children;
                if (!childrenPerParent.TryGetValue(key, out children))
                {
                    children = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    childrenPerParent[key] = children;
                }

                children.Add(m.ChildCode);
            }

            var contested = new HashSet<string>(
                childrenPerParent.Where(kv => kv.Value.Count > 1).Select(kv => kv.Key),
                StringComparer.OrdinalIgnoreCase);

            // A losing alternative is often mated twice - once per coordinate pair
            // (MRC-... then MRA-...). The second row is not contested on its own key,
            // but it is the same part and just as expected-absent, so treat every row
            // carrying a contested child as contested too.
            var contestedChildren = new HashSet<string>(
                mates.Where(m => contested.Contains(ParentKey(m)))
                     .Select(m => m.ChildCode),
                StringComparer.OrdinalIgnoreCase);

            foreach (MateRow m in mates)
            {
                if (!string.IsNullOrWhiteSpace(m.ChildCode) &&
                    contestedChildren.Contains(m.ChildCode))
                    contested.Add(ParentKey(m));
            }

            return contested;
        }

        /// <summary>
        /// True when <paramref name="child"/> sits inside <paramref name="parent"/> at any
        /// depth. Component2.Name2 is the top-down instance path ("Tank-1/Pump-1"), so a
        /// descendant's path always starts with its ancestor's path plus a separator.
        /// </summary>
        private static bool IsInside(Component2 child, Component2 parent)
        {
            if (child == null || parent == null)
                return false;

            string childPath = child.Name2 ?? string.Empty;
            string parentPath = parent.Name2 ?? string.Empty;

            if (childPath.Length == 0 || parentPath.Length == 0)
                return false;

            return childPath.StartsWith(parentPath + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True when child and parent are already rigidly positioned relative to each other
        /// by a library file, so a top-level mate between them is redundant and impossible
        /// (AddMate5 fails with no free DOF). Two cases:
        ///   1. One is built INTO the other (IsInside either way) - e.g. P1.2's child sits
        ///      inside its parent subassembly.
        ///   2. Both are components of ONE shared pre-built subassembly (siblings/cousins) -
        ///      e.g. P1.3's parent 425 and child 039072 both live inside 010878 in the RH
        ///      master. Their Component2.Name2 instance paths then share a leading ancestor
        ///      segment and only diverge deeper down.
        /// A freshly INSERTED part is a direct child of the active assembly, so its Name2 is a
        /// single segment that shares no ancestor with anything - those real mates are never
        /// caught here and proceed normally (this is how P1.4's 010965 still mates).
        /// </summary>
        private static bool AlreadyCoPositioned(Component2 child, Component2 parent)
        {
            if (child == null || parent == null)
                return false;

            if (IsInside(child, parent) || IsInside(parent, child))
                return true;

            string childPath = child.Name2 ?? string.Empty;
            string parentPath = parent.Name2 ?? string.Empty;

            if (childPath.Length == 0 || parentPath.Length == 0)
                return false;

            string[] cs = childPath.Split('/');
            string[] ps = parentPath.Split('/');

            int k = 0;
            while (k < cs.Length && k < ps.Length &&
                   string.Equals(cs[k], ps[k], StringComparison.OrdinalIgnoreCase))
                k++;

            // A shared ANCESTOR subassembly exists when they agree on at least one leading
            // segment and then BOTH continue deeper (neither is the other's ancestor - that
            // is handled by IsInside above). That common segment is a subassembly both sit in.
            return k >= 1 && k < cs.Length && k < ps.Length;
        }

        /// <summary>
        /// Resolves a mate parent by code. Tries to find it as a component anywhere in
        /// the tree first (covers previously-inserted parts AND the master when it is
        /// merged in as a sub-component). If not found but the code is the master's
        /// code, falls back to the top assembly's own coordinates (bare selection).
        /// </summary>
        private bool ResolveParent(string code, out Component2 parent, out bool isTop)
        {
            parent = null;
            isTop = false;

            if (string.IsNullOrWhiteSpace(code))
                return false;

            // Quiet lookup: a sheet often lists SEVERAL alternative parents for one
            // mate (e.g. single blower OR double blower) and only one is present by
            // design. A missing candidate is normal, not a problem - the caller logs
            // "trying next candidate" and only warns if EVERY candidate fails.
            // Prefer the copy this module inserted (the conveyor end plate 050929_CON is a
            // mate parent for 050930_CON and also exists embedded in the master - mate onto
            // the fresh one, not the old).
            parent = ResolveFreshOrFind(code, false);
            if (parent != null)
                return true;

            if (string.Equals(code, _masterCode, StringComparison.OrdinalIgnoreCase))
            {
                isTop = true;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Splits the flat mate list into groups. A row that carries a child begins a
        /// group; following rows without a child are alternative parents ("OR (whichever
        /// present)") for that same child.
        /// </summary>
        private static List<List<MateRow>> GroupMates(List<MateRow> mates)
        {
            var groups = new List<List<MateRow>>();
            List<MateRow> current = null;

            foreach (MateRow m in mates)
            {
                bool hasChild =
                    !string.IsNullOrWhiteSpace(m.ChildCode) ||
                    !string.IsNullOrWhiteSpace(m.ChildCoordinate);

                if (hasChild || current == null)
                {
                    current = new List<MateRow> { m };
                    groups.Add(current);
                }
                else
                {
                    current.Add(m);   // alternative parent for the current child
                }
            }

            return groups;
        }
    }
}
