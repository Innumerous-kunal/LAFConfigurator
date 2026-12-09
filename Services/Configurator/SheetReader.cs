using ClosedXML.Excel;
using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;

namespace LAFConfigurator.Services.Configurator
{
    /// <summary>
    /// Reads ONE sheet into a neutral ModulePlan. Knows only the two-block layout
    /// (top = parts to insert, bottom = parent/child mate rows), nothing about any
    /// specific machine. Every anomaly is logged rather than thrown.
    /// </summary>
    public class SheetReader
    {
        // Bottom block column layout (1-based), consistent across all sheets:
        // A Sr | B Subassembly | C PartCode | D BOM | E Coord | F Folder |
        // G Sr | H Subassembly | I PartCode | J BOM | K Coord | L Folder |
        // M SelectorM | N SelectorN | O AppliesWhen
        private const int ParentSr = 1;
        private const int ParentSub = 2;
        private const int ParentCode = 3;
        private const int ParentCoord = 5;
        private const int ParentFolder = 6;
        private const int ChildSr = 7;
        private const int ChildSub = 8;
        private const int ChildCode = 9;
        private const int ChildCoord = 11;
        private const int ChildFolder = 12;
        private const int SelectorM = 13;
        private const int SelectorN = 14;
        private const int AppliesWhen = 15;   // col O: optional row-level condition

        /// <summary>
        /// Reads the optional "Rename skip" sheet: a flat list of EXACT part numbers whose
        /// components Pack and Go must NOT rename or copy (bought-out parts stay referenced
        /// from the library). Every non-empty cell in the used range is taken as a part
        /// number, skipping obvious header labels. Returns an EMPTY set when the sheet is
        /// absent - the hardcoded first-character '5' rule still applies on top of this.
        /// </summary>
        public static HashSet<string> ReadRenameSkip(string excelPath, string directionTag = null)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (var workbook = new XLWorkbook(excelPath))
                {
                    IXLWorksheet sheet;
                    if (!TryResolveWorksheet(workbook, "Rename skip", directionTag, out sheet))
                    {
                        LoggerService.Log("SheetReader",
                            "No 'Rename skip' sheet in the workbook; only the first-character '5' " +
                            "rule will skip renaming.");
                        return set;
                    }

                    foreach (IXLRow r in sheet.RowsUsed())
                    {
                        foreach (IXLCell c in r.CellsUsed())
                        {
                            string v = (c.GetString() ?? string.Empty).Trim();
                            if (v.Length == 0)
                                continue;

                            // Ignore obvious header text so a titled column doesn't add junk.
                            if (v.Equals("Rename skip", StringComparison.OrdinalIgnoreCase) ||
                                v.Equals("Part", StringComparison.OrdinalIgnoreCase) ||
                                v.Equals("Part number", StringComparison.OrdinalIgnoreCase) ||
                                v.Equals("Part code", StringComparison.OrdinalIgnoreCase) ||
                                v.Equals("Number", StringComparison.OrdinalIgnoreCase) ||
                                v.Equals("Bought out", StringComparison.OrdinalIgnoreCase))
                                continue;

                            set.Add(v);
                        }
                    }
                }

                LoggerService.Log("SheetReader",
                    $"'Rename skip' sheet: {set.Count} exact part number(s) will skip rename/copy" +
                    (set.Count > 0 ? " (" + string.Join(", ", set) + ")." : "."));
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SheetReader",
                    "Could not read the 'Rename skip' sheet: " + ex.Message +
                    " (the first-character '5' rule still applies).");
            }

            return set;
        }

        public void Read(string excelPath, ModulePlan plan)
        {
            LoggerService.Log("SheetReader",
                $"Reading sheet '{plan.SheetName}' from {excelPath}");

            using (var workbook = new XLWorkbook(excelPath))
            {
                IXLWorksheet sheet;

                if (!TryResolveWorksheet(workbook, plan.SheetName, plan.DirectionTag, out sheet))
                {
                    plan.SheetFound = false;
                    LoggerService.Warning("SheetReader",
                        $"Sheet '{plan.SheetName}' NOT found in workbook {excelPath} " +
                        "(also tried the direction-tagged forms '... (LR)' / '... (RL)').");
                    return;
                }

                plan.SheetFound = true;

                // Keep plan.SheetName CANONICAL (no direction tag) so downstream logging and
                // the hardcoded sheet checks (e.g. "Utilities 1 tank") keep matching; only note
                // which actual workbook sheet we read from when it differs.
                if (!string.Equals(sheet.Name, plan.SheetName, StringComparison.Ordinal))
                    LoggerService.Log("SheetReader",
                        $"Sheet '{plan.SheetName}' resolved to workbook sheet '{sheet.Name}'.");

                var rows = sheet.RowsUsed().ToList();

                int mateHeaderRow = FindMateHeaderRow(rows);
                int partsHeaderRow = FindPartsHeaderRow(rows);
                int varHeaderRow = FindVarHeaderRow(rows);
                int boltHeaderRow = FindBoltHeaderRow(rows);

                ReadInsertBlock(rows, partsHeaderRow, mateHeaderRow, plan);

                // On the new changeparts sheets the standard mate block is followed by
                // two more blocks (skeleton variables, then bolt mates). Stop the mate
                // block where the variables block starts; on every other sheet
                // varHeaderRow is -1 and the mate block runs to the end as before.
                ReadMateBlock(rows, mateHeaderRow, varHeaderRow, plan);
                ReadVarBlock(rows, varHeaderRow, boltHeaderRow, plan);
                ReadBoltBlock(rows, boltHeaderRow, plan);

                LoggerService.Log("SheetReader",
                    $"Sheet '{plan.SheetName}': {plan.Inserts.Count} inserts, {plan.Mates.Count} mates, " +
                    $"{plan.DrivenVariables.Count} driven variable(s), " +
                    $"{plan.NonStandardVarRows.Count} non-standard var row(s), " +
                    $"{plan.NonStandardBoltRows.Count} non-standard bolt row(s).");
            }
        }

        //------------------------------------------------------
        // Direction-tolerant worksheet lookup.
        //------------------------------------------------------

        /// <summary>
        /// Finds a worksheet by its CANONICAL name, tolerant of the direction tag the
        /// workbooks now carry on every sheet (" (LR)" for LH-to-RH, " (RL)" for RH-to-LH)
        /// and of Excel's 31-character sheet-name cap that truncates long names
        /// (e.g. "400h SW conveyor changeparts" is stored as "400h SW conveyor changepar (LR)").
        ///
        /// The caller keeps using the canonical name for logging and for the hardcoded sheet
        /// checks, so nothing downstream changes - only the sheet we actually read is resolved
        /// here. Match tiers, first that yields exactly ONE worksheet wins (ambiguity refuses to
        /// guess): (1) exact name, (2) tag-stripped equality, (3) tag-stripped prefix.
        /// </summary>
        private static bool TryResolveWorksheet(XLWorkbook workbook, string canonicalName, string directionTag, out IXLWorksheet sheet)
        {
            sheet = null;
            if (string.IsNullOrWhiteSpace(canonicalName))
                return false;

            // 1. Exact - the common case when the workbook is not direction-tagged.
            if (workbook.Worksheets.TryGetWorksheet(canonicalName, out sheet))
                return true;

            string wanted = StripDirectionTag(canonicalName);
            List<IXLWorksheet> all = workbook.Worksheets.ToList();

            // 2. Same name once the direction tag is removed ("Turntable" == "Turntable (LR)").
            List<IXLWorksheet> equal = all
                .Where(w => string.Equals(StripDirectionTag(w.Name), wanted, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (TryPickByDirection(equal, directionTag, canonicalName, out sheet))
                return true;

            // 3. Prefix either way - absorbs the 31-char truncation on long tagged names.
            List<IXLWorksheet> prefix = all
                .Where(w =>
                {
                    string bare = StripDirectionTag(w.Name);
                    return bare.Length > 0 &&
                           (wanted.StartsWith(bare, StringComparison.OrdinalIgnoreCase) ||
                            bare.StartsWith(wanted, StringComparison.OrdinalIgnoreCase));
                })
                .ToList();
            if (TryPickByDirection(prefix, directionTag, canonicalName, out sheet))
                return true;

            return false;
        }

        /// <summary>
        /// Picks the ONE sheet from a candidate list. If several match (a workbook that holds BOTH
        /// directions, e.g. "Utilities 2 tank (LR)" AND "Utilities 2 tank (RL)"), prefer the one
        /// carrying THIS run's direction tag ("LR"/"RL"). One candidate -> take it. Still ambiguous
        /// after the direction filter -> refuse to guess.
        /// </summary>
        private static bool TryPickByDirection(List<IXLWorksheet> candidates, string directionTag,
            string canonicalName, out IXLWorksheet sheet)
        {
            sheet = null;
            if (candidates == null || candidates.Count == 0)
                return false;

            if (candidates.Count == 1)
            {
                sheet = candidates[0];
                return true;
            }

            // Several candidates: disambiguate by the run's direction tag.
            if (!string.IsNullOrWhiteSpace(directionTag))
            {
                List<IXLWorksheet> dir = candidates
                    .Where(w => HasDirectionTag(w.Name, directionTag))
                    .ToList();
                if (dir.Count == 1)
                {
                    sheet = dir[0];
                    return true;
                }
            }

            LogAmbiguousSheet(canonicalName, candidates, directionTag);
            return false;
        }

        /// <summary>True if the sheet name ends with the given direction tag, e.g. "... (LR)" for "LR".</summary>
        private static bool HasDirectionTag(string name, string directionTag)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(directionTag))
                return false;

            return System.Text.RegularExpressions.Regex.IsMatch(
                name.Trim(),
                @"\(\s*" + System.Text.RegularExpressions.Regex.Escape(directionTag.Trim()) + @"\s*\)\s*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        /// <summary>Removes a trailing " (LR)" / " (RL)" direction tag (any case) and trims.</summary>
        private static string StripDirectionTag(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;

            return System.Text.RegularExpressions.Regex.Replace(
                name.Trim(), @"\s*\((?:LR|RL)\)\s*$", string.Empty,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        }

        private static void LogAmbiguousSheet(string canonicalName, List<IXLWorksheet> matches, string directionTag = null)
        {
            string dir = string.IsNullOrWhiteSpace(directionTag)
                ? "no run direction was available to disambiguate"
                : $"none (or more than one) carries this run's direction tag '({directionTag})'";

            LoggerService.Warning("SheetReader",
                $"Sheet '{canonicalName}' is AMBIGUOUS: {matches.Count} workbook sheets match once the " +
                $"direction tag is removed ({string.Join(", ", matches.Select(m => "'" + m.Name + "'"))}), and " +
                $"{dir}. Refusing to guess - check the workbook's direction tags.");
        }

        //------------------------------------------------------
        // Locate the two block headers by their text markers.
        //------------------------------------------------------

        private static int FindPartsHeaderRow(System.Collections.Generic.List<IXLRow> rows)
        {
            foreach (var r in rows)
            {
                if (RowContains(r, "Parts to be inserted"))
                    return r.RowNumber();
            }
            return -1;
        }

        private static int FindMateHeaderRow(System.Collections.Generic.List<IXLRow> rows)
        {
            foreach (var r in rows)
            {
                string b = Cell(r, ParentSub);
                string e = Cell(r, ParentCoord);

                if (string.Equals(b, "Subassembly", StringComparison.OrdinalIgnoreCase) &&
                    e.IndexOf("Coordinate", StringComparison.OrdinalIgnoreCase) >= 0)
                    return r.RowNumber();
            }
            return -1;
        }

        //------------------------------------------------------
        // Top block: numbered rows with a part code in column B.
        //------------------------------------------------------

        private void ReadInsertBlock(
            System.Collections.Generic.List<IXLRow> rows,
            int partsHeaderRow,
            int mateHeaderRow,
            ModulePlan plan)
        {
            if (partsHeaderRow < 0)
            {
                LoggerService.Warning("SheetReader",
                    $"Sheet '{plan.SheetName}': no 'Parts to be inserted' header found.");
                return;
            }

            foreach (var r in rows)
            {
                int rn = r.RowNumber();

                if (rn <= partsHeaderRow)
                    continue;

                // Stop when we reach the mate block.
                if (mateHeaderRow > 0 && rn >= mateHeaderRow)
                    break;

                string srText = Cell(r, 1);
                string partCode = CodeCell(r, 2);

                // Column C holds a folder path on some sheets (Conveyor) but an
                // OR-alternative part code on others (Turntable). Only treat it as a
                // folder when it actually looks like a path.
                string folderPath = Cell(r, 3);
                if (folderPath.IndexOf('\\') < 0 && folderPath.IndexOf(':') < 0)
                    folderPath = null;

                int order;
                if (!TryParseOrder(srText, out order))
                    continue;

                if (string.IsNullOrWhiteSpace(partCode))
                    continue;

                plan.Inserts.Add(new InsertItem
                {
                    Order = order,
                    PartCode = partCode,
                    ExcelFolder = folderPath,
                    ExcelRow = rn
                });
            }
        }

        //------------------------------------------------------
        // Bottom block: each row is one parent/child mate.
        //------------------------------------------------------

        private void ReadMateBlock(
            System.Collections.Generic.List<IXLRow> rows,
            int mateHeaderRow,
            int endExclusive,
            ModulePlan plan)
        {
            if (mateHeaderRow < 0)
            {
                LoggerService.Warning("SheetReader",
                    $"Sheet '{plan.SheetName}': no mate header row found.");
                return;
            }

            // Once we reach the "Parameterise the part inside this assembly" marker, the
            // remaining rows are driven-variable instructions (set an equation), NOT mates.
            bool inDrivenSection = false;

            // A 'If "X" is selected. / is NOT selected.' marker row applies its condition to
            // every mate row beneath it until the next marker (or the end of the block). An
            // explicit column-O condition on a row always wins over this.
            string currentMarkerCondition = null;

            foreach (var r in rows)
            {
                int rn = r.RowNumber();

                if (rn <= mateHeaderRow)
                    continue;

                // Stop where the non-standard blocks begin (changeparts sheets).
                if (endExclusive > 0 && rn >= endExclusive)
                    break;

                if (!inDrivenSection && RowContains(r, "Parameteris"))
                {
                    inDrivenSection = true;
                    LoggerService.Log("SheetReader",
                        $"Sheet '{plan.SheetName}': found 'Parameterise' driven-variable section " +
                        $"at row {rn}; reading driven variables below it (col C = assembly, " +
                        "col I = part with the global, col K = variable name e.g. 'chr').");
                    continue;   // skip the marker row itself
                }

                if (inDrivenSection)
                {
                    // parent code = assembly, child code = part, child coordinate = variable name.
                    string dvPart = Cell(r, ChildCode);
                    string dvVar = Cell(r, ChildCoord);

                    // Skip the note/blank rows in this section.
                    if (string.IsNullOrWhiteSpace(dvPart) || string.IsNullOrWhiteSpace(dvVar))
                        continue;

                    string dvAsm = Cell(r, ParentCode);

                    plan.DrivenVariables.Add(new DrivenVariable
                    {
                        AssemblyCode = dvAsm,
                        PartCode = dvPart,
                        VariableName = dvVar,
                        ExcelRow = rn
                    });

                    LoggerService.Log("SheetReader",
                        $"   DRIVEN VARIABLE (row {rn}): assembly '{dvAsm}' | part '{dvPart}' | " +
                        $"variable '{dvVar}'.");
                    continue;
                }

                // Notes that DESCRIBE the mate above them rather than being mates of their
                // own ("nested inside <code>", "to be inserted for all instances of parent
                // file" on the Transport height sheet). The "nested inside" note puts a part
                // code in the parent-code column, so without this it would be read as a real
                // mate row with no child - or worse, folded in as an alternative parent.
                if (TryApplyMateAnnotation(r, rn, plan))
                    continue;

                var mate = new MateRow
                {
                    ParentSr = Cell(r, ParentSr),
                    ParentSubassembly = Cell(r, ParentSub),
                    ParentCode = CodeCell(r, ParentCode),
                    ParentCoordinate = Cell(r, ParentCoord),
                    ParentFolder = Cell(r, ParentFolder),

                    ChildSr = Cell(r, ChildSr),
                    ChildSubassembly = Cell(r, ChildSub),
                    ChildCode = CodeCell(r, ChildCode),
                    ChildCoordinate = Cell(r, ChildCoord),
                    ChildFolder = Cell(r, ChildFolder),

                    SelectorM = Cell(r, SelectorM),
                    SelectorN = Cell(r, SelectorN),
                    Condition = Cell(r, AppliesWhen),

                    ExcelRow = rn
                };

                // A real mate row always carries at least one code or coordinate.
                // Rows with none are section markers and notes ("OR (whichever
                // present)", "If 250ml vial size is NOT selected"), which sit in
                // column A only - they are documentation, not instructions.
                bool hasAnyMateData =
                    !string.IsNullOrWhiteSpace(mate.ParentCode) ||
                    !string.IsNullOrWhiteSpace(mate.ParentCoordinate) ||
                    !string.IsNullOrWhiteSpace(mate.ChildCode) ||
                    !string.IsNullOrWhiteSpace(mate.ChildCoordinate);

                if (!hasAnyMateData)
                {
                    // A conditional marker ('If "Conveyor" is selected. / is NOT selected.')
                    // sits in the subassembly column with no mate data. Capture its condition
                    // so it applies to the mate rows beneath, until the next marker.
                    string markerCond;
                    if (TryParseMarkerCondition(
                            mate.ParentSubassembly, mate.ChildSubassembly, mate.ParentSr,
                            out markerCond))
                    {
                        currentMarkerCondition = markerCond;
                        LoggerService.Debug("SheetReader",
                            $"Sheet '{plan.SheetName}' row {rn}: condition marker -> " +
                            $"rows below apply when [{markerCond}].");
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(mate.ParentSr))
                    {
                        LoggerService.Debug("SheetReader",
                            $"Sheet '{plan.SheetName}' row {rn}: note/marker row " +
                            $"('{mate.ParentSr}') - not a mate, ignored.");
                    }

                    continue;
                }

                // Every real mate row identifies a PARENT: an Sr, a part code or a
                // coordinate. Rows with none of those are spacers or stray notes
                // (a sheet had a lone "s" in the child-coordinate cell, which used
                // to be read as a mate and then failed with "no child code").
                bool hasParentSide =
                    !string.IsNullOrWhiteSpace(mate.ParentSr) ||
                    !string.IsNullOrWhiteSpace(mate.ParentCode) ||
                    !string.IsNullOrWhiteSpace(mate.ParentCoordinate);

                if (!hasParentSide && string.IsNullOrWhiteSpace(mate.ChildCode))
                {
                    if (!string.IsNullOrWhiteSpace(mate.ChildCoordinate))
                    {
                        // Name the exact cell so it can be cleaned in seconds.
                        LoggerService.Warning("SheetReader",
                            $">>> EXCEL DATA PROBLEM  sheet '{plan.SheetName}'  cell K{rn} " +
                            $"contains '{mate.ChildCoordinate}' but the row has no parent and no " +
                            "child part code - it is not a mate. IGNORED (delete the stray text " +
                            "in that cell to clear this message).");
                    }

                    continue;   // spacer / note row
                }

                // A row's own column-O condition wins; otherwise it inherits the condition
                // of the marker row above it (if any).
                if (string.IsNullOrWhiteSpace(mate.Condition))
                    mate.Condition = currentMarkerCondition;

                plan.Mates.Add(mate);
            }
        }

        /// <summary>
        /// Recognises the two ANNOTATION rows that qualify the mate row above them and
        /// applies them to it, returning true so the row is not read as a mate:
        ///
        ///   "nested inside" + a part code   -> which subassembly holds the parent. The code
        ///        sits in the parent-code column, so this row would otherwise look like a
        ///        real (childless) mate and be folded in as an alternative parent.
        ///   "... all instances of parent file" -> the child is fitted to EVERY instance of
        ///        the parent, not just the first (the transport-height delrin spacer goes on
        ///        every machine leg).
        ///
        /// Returns false for any other row.
        /// </summary>
        private static bool TryApplyMateAnnotation(IXLRow row, int rn, ModulePlan plan)
        {
            bool nested = false;
            bool allInstances = false;

            foreach (IXLCell c in row.CellsUsed())
            {
                string text = c.GetString();
                if (string.IsNullOrWhiteSpace(text))
                    continue;

                if (text.IndexOf("nested inside", StringComparison.OrdinalIgnoreCase) >= 0)
                    nested = true;

                if (text.IndexOf("all instances of parent", StringComparison.OrdinalIgnoreCase) >= 0)
                    allInstances = true;
            }

            if (!nested && !allInstances)
                return false;

            // The note qualifies the LAST mate read. With no mate above it there is nothing
            // to attach it to, but it is still a note - consume it so it is never mistaken
            // for a mate, and say why it did nothing.
            MateRow target = plan.Mates.Count > 0 ? plan.Mates[plan.Mates.Count - 1] : null;

            if (target == null)
            {
                LoggerService.Warning("SheetReader",
                    $"Sheet '{plan.SheetName}' row {rn}: an annotation row " +
                    $"({(nested ? "'nested inside'" : "'all instances of parent file'")}) appears " +
                    "before any mate row, so there is nothing for it to qualify; ignored.");
                return true;
            }

            if (nested)
            {
                // The host code sits next to the note, in the parent-code column.
                string host = CodeCell(row, ParentCode);

                if (host.IndexOf("nested inside", StringComparison.OrdinalIgnoreCase) >= 0)
                    host = null;

                target.ParentNestedInside = host;

                LoggerService.Log("SheetReader",
                    $"Sheet '{plan.SheetName}' row {rn}: note - the parent of mate " +
                    $"{target.ParentSr} ('{target.ParentCode}') is nested inside " +
                    $"'{host ?? "(no code given)"}'. Not a mate; the component search already " +
                    "covers every level, so this is recorded for diagnosis only.");
            }

            if (allInstances)
            {
                target.AllParentInstances = true;

                LoggerService.Log("SheetReader",
                    $"Sheet '{plan.SheetName}' row {rn}: note - mate {target.ParentSr} applies to " +
                    $"ALL INSTANCES of parent '{target.ParentCode}'. Child '{target.ChildCode}' will " +
                    "be fitted once per instance found in the assembly.");
            }

            return true;
        }

        // Recognises a conditional marker row and turns it into a condition token the
        // planner understands. Accepts, case-insensitively and with flexible spacing/quotes:
        //   If "Conveyor" is selected.        -> "Conveyor"
        //   If "Conveyor" is NOT selected.    -> "NOT Conveyor"
        //   If "Conveyor" NOT is selected.    -> "NOT Conveyor"
        // The quoted value is whatever the sheet author put in quotes (a config value such
        // as Conveyor, Turntable, HMI ...). Returns false for any other text.
        // The "NOT is" word order is a typo the 400H sheets actually contain; it is accepted
        // because the alternative is reading a NEGATED marker as a positive one, which quietly
        // gates the turntable rows on Conveyor and fits the wrong exhaust piping.
        private static readonly System.Text.RegularExpressions.Regex _markerRx =
            new System.Text.RegularExpressions.Regex(
                "if\\s+\"?(?<val>[^\"]+?)\"?\\s+(?<notbefore>not\\s+)?is\\s+(?<notafter>not\\s+)?selected",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase |
                System.Text.RegularExpressions.RegexOptions.Compiled);

        private static bool TryParseMarkerCondition(string a, string b, string c, out string condition)
        {
            condition = null;
            foreach (string text in new[] { a, b, c })
            {
                if (string.IsNullOrWhiteSpace(text)) continue;
                var m = _markerRx.Match(text);
                if (!m.Success) continue;

                string val = m.Groups["val"].Value.Trim();
                if (string.IsNullOrWhiteSpace(val)) continue;

                bool negated = m.Groups["notbefore"].Success || m.Groups["notafter"].Success;
                condition = negated ? "NOT " + val : val;
                return true;
            }
            return false;
        }

        //------------------------------------------------------
        // Non-standard blocks (new changeparts sheets only):
        //   1) skeleton variables per vial + direction
        //   2) bolt mates into the skeleton
        // Absent on every other sheet, where the finders return -1 and the readers
        // do nothing.
        //------------------------------------------------------

        /// <summary>Header of the variables block: "Sr" in col A, "Vial" in col B.</summary>
        private static int FindVarHeaderRow(System.Collections.Generic.List<IXLRow> rows)
        {
            foreach (var r in rows)
            {
                if (string.Equals(Cell(r, 1), "Sr", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Cell(r, 2), "Vial", StringComparison.OrdinalIgnoreCase))
                    return r.RowNumber();
            }
            return -1;
        }

        /// <summary>
        /// Header of the bolt block: the same Subassembly/Coordinate shape as the mate
        /// header but with the extra "Dir" selector in column O, which the standard
        /// mate header does not have.
        /// </summary>
        private static int FindBoltHeaderRow(System.Collections.Generic.List<IXLRow> rows)
        {
            foreach (var r in rows)
            {
                string b = Cell(r, ParentSub);   // col B
                string o = Cell(r, 15);          // col O

                if (string.Equals(b, "Subassembly", StringComparison.OrdinalIgnoreCase) &&
                    o.IndexOf("Dir", StringComparison.OrdinalIgnoreCase) >= 0)
                    return r.RowNumber();
            }
            return -1;
        }

        /// <summary>
        /// Reads the "skeleton variables (per vial + direction)" block. Columns A-E are
        /// metadata (Sr, Vial, Cat, Status, Dir); every column past E is a skeleton
        /// variable named by the header. Raw cell text is kept as-is - the planner
        /// decides what is numeric and what to skip.
        /// </summary>
        private void ReadVarBlock(
            System.Collections.Generic.List<IXLRow> rows,
            int varHeaderRow,
            int boltHeaderRow,
            ModulePlan plan)
        {
            if (varHeaderRow < 0)
                return;

            IXLRow header = rows.FirstOrDefault(r => r.RowNumber() == varHeaderRow);
            if (header == null)
                return;

            var colName = new System.Collections.Generic.Dictionary<int, string>();
            IXLCell lastUsed = header.LastCellUsed();
            int lastCol = lastUsed != null ? lastUsed.Address.ColumnNumber : 0;

            for (int c = 6; c <= lastCol; c++)     // col F onward = variables
            {
                string name = Cell(header, c);
                if (!string.IsNullOrWhiteSpace(name))
                    colName[c] = name;
            }

            foreach (var r in rows)
            {
                int rn = r.RowNumber();

                if (rn <= varHeaderRow)
                    continue;

                if (boltHeaderRow > 0 && rn >= boltHeaderRow)
                    break;

                string sr = Cell(r, 1);
                string vial = Cell(r, 2);

                // Skip the banner / constants / blank rows between header and data.
                if (string.IsNullOrWhiteSpace(sr) || string.IsNullOrWhiteSpace(vial))
                    continue;

                var vr = new SkeletonVarRow
                {
                    VialSize = vial,
                    Category = Cell(r, 3),
                    Status = Cell(r, 4),
                    Direction = Cell(r, 5),
                    ExcelRow = rn
                };

                foreach (var kv in colName)
                    vr.Values[kv.Value] = Cell(r, kv.Key);

                plan.NonStandardVarRows.Add(vr);
            }
        }

        /// <summary>
        /// Reads the "bolt mates (into the skeleton)" block. Each row is one bolt: the
        /// skeleton coordinate (col E, MRC-MT../MRC-SW..) mates the bolt (col I file
        /// code) at the bolt's coordinate (col K). Selected later per size (col N) +
        /// direction (col O).
        /// </summary>
        private void ReadBoltBlock(
            System.Collections.Generic.List<IXLRow> rows,
            int boltHeaderRow,
            ModulePlan plan)
        {
            if (boltHeaderRow < 0)
                return;

            foreach (var r in rows)
            {
                int rn = r.RowNumber();

                if (rn <= boltHeaderRow)
                    continue;

                string parentCoord = Cell(r, ParentCoord);   // col E

                // A real bolt row names a skeleton coordinate; skip anything else.
                if (parentCoord.IndexOf("MRC-", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                plan.NonStandardBoltRows.Add(new ChangePartBolt
                {
                    ParentCoordinate = parentCoord,
                    ChildCode = CodeCell(r, ChildCode),        // col I
                    ChildCoordinate = Cell(r, ChildCoord),     // col K
                    ChildFolder = Cell(r, ChildFolder),        // col L
                    VialSize = Cell(r, SelectorN),             // col N
                    Direction = Cell(r, 15),                   // col O
                    ExcelRow = rn
                });
            }
        }

        //------------------------------------------------------
        // Helpers
        //------------------------------------------------------

        private static string Cell(IXLRow row, int col)
        {
            return row.Cell(col).GetString().Trim();
        }

        /// <summary>
        /// Reads a PART CODE cell. Codes ending in _INN / _CON contain letters, so
        /// Excel stores them as text and the plain reader is fine. A handful of codes
        /// in the workbook were typed without that suffix - digits only - so Excel
        /// stored them as NUMBERS and hands them back as "1.01018100000012E+14",
        /// which matches no file on disk. Reformat those back to plain digits.
        /// (Part numbers are 15 digits, well inside the range a double holds exactly.)
        /// The missing suffix itself is handled downstream by the path resolver, which
        /// tries the bare number and then the _INN / _CON forms.
        /// </summary>
        private static string CodeCell(IXLRow row, int col)
        {
            IXLCell cell = row.Cell(col);

            if (cell.DataType == XLDataType.Number)
            {
                double d = cell.GetDouble();

                if (Math.Abs(d) < 9.0e15 && Math.Abs(d - Math.Round(d)) < 0.0001)
                    return ((long)Math.Round(d)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return cell.GetString().Trim();
        }

        private static bool RowContains(IXLRow row, string text)
        {
            foreach (var c in row.CellsUsed())
            {
                if (c.GetString().IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>Parses "1", "1.0", "2.0" -> integer order. Rejects non-numeric.</summary>
        private static bool TryParseOrder(string srText, out int order)
        {
            order = 0;

            if (string.IsNullOrWhiteSpace(srText))
                return false;

            double d;
            if (double.TryParse(srText, out d))
            {
                order = (int)d;
                return true;
            }

            return false;
        }
    }
}
