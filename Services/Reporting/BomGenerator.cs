using ClosedXML.Excel;
using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LAFConfigurator.Services.Reporting
{
    /// <summary>
    /// Builds this run's BOM into a NEW workbook in the output folder, from the BOM SKELETON
    /// database (Settings.json -> BomSkeletonExcel). The skeleton workbook is only ever READ.
    ///
    /// The rule comes from that workbook's own "Format" sheet:
    ///   1. take the whole "Skeleton" sheet (header + every row);
    ///   2. for each option the operator selected, append that option's sheet MINUS its header
    ///      row - so the block starts with the option's own top-level ASSEMBLY row and its
    ///      components follow underneath.
    /// Which option sheets apply is decided by the SAME module rules that drive the assembly
    /// build (configurator.json), so the BOM cannot drift from the machine.
    ///
    /// Everything here is best-effort: a missing or empty option sheet is logged and skipped,
    /// never thrown, because a BOM is not worth failing a finished build over.
    /// </summary>
    public class BomGenerator
    {
        private const string SkeletonSheet = "Skeleton";
        private const string OutputSheet = "BOM";

        private const int HeaderRow = 1;

        // Column C: the 15 digit item code, the only column a generated part number replaces.
        private const int ItemCodeColumn = 3;

        // The sheets carry 14 columns (A..N). Copying a fixed width keeps the output tidy when
        // a stray cell sits far to the right of the real data.
        private const int LastColumn = 14;

        // "TYPE": CUSTOM for a part this run generated a new number for, STANDARD for a part
        // taken from the library as-is. Added after CATEGORY when the skeleton has no such
        // column of its own.
        private const string TypeHeader = "TYPE";
        private const int TypeInsertColumn = 3;
        private const string TypeCustom = "CUSTOM";
        private const string TypeStandard = "STANDARD";

        /// <summary>
        /// Writes the BOM and returns the path, or null when nothing was written.
        /// <paramref name="codeSubstitutions"/> maps a STANDARD part code to the number this run
        /// generated in its place (the ceiling-height blower variant); both bare and _INN/_CON
        /// suffixed forms are accepted, and matching ignores the suffix.
        /// </summary>
        public string Write(
            string skeletonWorkbookPath,
            string outputPath,
            List<ModulePlan> plans,
            IDictionary<string, string> codeSubstitutions)
        {
            if (string.IsNullOrWhiteSpace(skeletonWorkbookPath))
            {
                LoggerService.Warning("BOM",
                    "No 'BomSkeletonExcel' path is set in Settings.json; skipping BOM generation.");
                return null;
            }

            if (!File.Exists(skeletonWorkbookPath))
            {
                LoggerService.Warning("BOM",
                    "BOM skeleton workbook not found, so no BOM was generated: " + skeletonWorkbookPath);
                return null;
            }

            Dictionary<string, string> swaps = BuildSwapMap(codeSubstitutions);

            using (var source = new XLWorkbook(skeletonWorkbookPath))
            using (var target = new XLWorkbook())
            {
                IXLWorksheet skeleton;
                if (!source.Worksheets.TryGetWorksheet(SkeletonSheet, out skeleton))
                {
                    LoggerService.Warning("BOM",
                        $"The BOM skeleton workbook has no '{SkeletonSheet}' sheet, so no BOM was " +
                        "generated: " + skeletonWorkbookPath);
                    return null;
                }

                IXLWorksheet output = target.Worksheets.Add(OutputSheet);

                // 1. The skeleton, whole, header included.
                int row = CopyBlock(skeleton, output, 1, 1);

                LoggerService.Log("BOM",
                    $"BOM: skeleton '{SkeletonSheet}' copied ({row - 1} row(s)).");

                // 2. One block per selected option, in module order, header row dropped.
                int blocks = 0;

                // A sheet is added ONCE however many rules point at it. Several modules share a
                // folder - the turntable infeed and the turntable change parts are both
                // "Turntable" - and appending its block twice would double those parts.
                var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (ModulePlan plan in plans ?? new List<ModulePlan>())
                {
                    // Vial-driven modules (grippers, spray nozzles, change parts) pick individual
                    // ROWS per vial rather than contributing a whole sheet, so the folder name is
                    // not a BOM sheet name for them. Only an explicit BomSheet applies.
                    if (!string.IsNullOrWhiteSpace(plan.VialDriven) &&
                        string.IsNullOrWhiteSpace(plan.BomSheet))
                    {
                        LoggerService.Log("BOM",
                            $"BOM: '{plan.SheetName}' is vial-driven ({plan.VialDriven}) and has no " +
                            "\"BomSheet\" in configurator.json, so it adds nothing to the BOM. Its parts " +
                            "are chosen per vial, so they need naming per vial - not yet mapped.");
                        continue;
                    }

                    string sheetName = BomSheetNameFor(plan);

                    IXLWorksheet option;
                    if (!TryFindSheet(source, sheetName, out option))
                    {
                        LoggerService.Warning("BOM",
                            $"BOM: '{plan.Field}={plan.Value}' is selected, but the skeleton workbook " +
                            $"has no '{sheetName}' sheet - that option contributes NOTHING to the BOM. " +
                            "Add the sheet, or set \"BomSheet\" on the rule in configurator.json if it " +
                            "is named differently.");
                        continue;
                    }

                    if (!added.Add(option.Name))
                    {
                        LoggerService.Debug("BOM",
                            $"BOM: sheet '{option.Name}' is already in the BOM (another module points " +
                            $"at it too); not adding it again for {plan.Field}={plan.Value}.");
                        continue;
                    }

                    IXLRow lastUsed = option.LastRowUsed();
                    int lastRow = lastUsed != null ? lastUsed.RowNumber() : 0;

                    if (lastRow < 2)
                    {
                        LoggerService.Warning("BOM",
                            $"BOM: '{plan.Field}={plan.Value}' is selected, but sheet '{option.Name}' in " +
                            "the skeleton workbook is EMPTY - that option contributes NOTHING to the BOM. " +
                            "Fill the sheet in.");
                        continue;
                    }

                    row++;   // one blank line between blocks, as in the workbook's own Sample

                    int before = row;
                    row = CopyBlock(option, output, 2, row);
                    blocks++;

                    LoggerService.Log("BOM",
                        $"BOM: added '{option.Name}' for {plan.Field}={plan.Value} " +
                        $"({row - before} row(s) at rows {before}-{row - 1}).");
                }

                // The item code is column C only while the skeleton has no TYPE column of its
                // own; with one, everything from the codes rightwards sits a column across. Both
                // steps below address it, so it is resolved from the header once, here.
                int typeColumn = FindTypeColumn(output);
                int itemCodeColumn = FindItemCodeColumn(output, typeColumn);

                // 3. Standard codes this run replaced with a generated variant.
                HashSet<int> customRows = ApplySubstitutions(output, row - 1, swaps, itemCodeColumn);

                // 4. Mark every part CUSTOM or STANDARD. A part is CUSTOM exactly when this run
                //    generated a new number for it - which is what step 3 just recorded.
                WriteTypeColumn(output, row - 1, customRows, typeColumn, itemCodeColumn);

                Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
                target.SaveAs(outputPath);

                LoggerService.Success("BOM",
                    $"BOM written: skeleton + {blocks} option block(s), {row - 1} rows -> {outputPath}");
            }

            return outputPath;
        }

        /// <summary>
        /// Copies rows <paramref name="fromRow"/>..last of <paramref name="source"/> to
        /// <paramref name="target"/> starting at <paramref name="targetRow"/>, values AND styles,
        /// over a fixed 14-column width. Returns the next free target row.
        ///
        /// Cell VALUES are copied as-is rather than as text: the 15 digit item codes are stored
        /// as numbers, and turning them into strings would change how every code in the file
        /// looks and sorts.
        /// </summary>
        private static int CopyBlock(IXLWorksheet source, IXLWorksheet target, int fromRow, int targetRow)
        {
            IXLRow lastUsed = source.LastRowUsed();
            int lastRow = lastUsed != null ? lastUsed.RowNumber() : 0;

            for (int r = fromRow; r <= lastRow; r++)
            {
                for (int c = 1; c <= LastColumn; c++)
                {
                    IXLCell from = source.Cell(r, c);
                    IXLCell to = target.Cell(targetRow, c);

                    to.Value = from.Value;
                    to.Style = from.Style;
                }

                target.Row(targetRow).Height = source.Row(r).Height;
                targetRow++;
            }

            return targetRow;
        }

        /// <summary>
        /// Which sheet of the skeleton workbook this module contributes. The rule may name it
        /// explicitly (BomSheet); otherwise the module Folder is used, which matches for most
        /// options (Turntable, Conveyor, MCU-HMI, Single exhaust blower ...).
        /// </summary>
        private static string BomSheetNameFor(ModulePlan plan)
        {
            return string.IsNullOrWhiteSpace(plan.BomSheet) ? plan.Folder : plan.BomSheet;
        }

        /// <summary>
        /// Finds a sheet by name, then by a NORMALISED name (case, spaces and dashes ignored) so
        /// the workbook's punctuation does not have to be mirrored exactly in configurator.json -
        /// "Utilities 1 tank" finds "Utilities- 1 tank".
        /// </summary>
        private static bool TryFindSheet(XLWorkbook workbook, string name, out IXLWorksheet sheet)
        {
            sheet = null;

            if (string.IsNullOrWhiteSpace(name))
                return false;

            if (workbook.Worksheets.TryGetWorksheet(name, out sheet))
                return true;

            string wanted = Normalise(name);

            foreach (IXLWorksheet ws in workbook.Worksheets)
            {
                if (Normalise(ws.Name) == wanted)
                {
                    sheet = ws;
                    return true;
                }
            }

            return false;
        }

        private static string Normalise(string text)
        {
            var sb = new System.Text.StringBuilder((text ?? string.Empty).Length);

            foreach (char c in text ?? string.Empty)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }

            return sb.ToString();
        }

        //------------------------------------------------------
        // Generated variants: swap the standard code for the new number.
        //------------------------------------------------------

        /// <summary>
        /// Normalises the run's old-code -> new-number map to bare digits. The CAD codes carry a
        /// suffix the BOM does not ("201017100007241_INN" in the sheets, 201017100007241 in the
        /// BOM), so both sides are reduced to their digits before matching.
        /// </summary>
        private static Dictionary<string, string> BuildSwapMap(IDictionary<string, string> codeSubstitutions)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (codeSubstitutions == null)
                return map;

            foreach (var kv in codeSubstitutions)
            {
                string stem = Digits(kv.Key);

                if (stem.Length == 0 || string.IsNullOrWhiteSpace(kv.Value))
                    continue;

                map[stem] = kv.Value.Trim();
            }

            return map;
        }

        /// <summary>Leading digits of a part code: "201017100007241_INN" -> "201017100007241".</summary>
        private static string Digits(string code)
        {
            var sb = new System.Text.StringBuilder();

            foreach (char c in (code ?? string.Empty).Trim())
            {
                if (char.IsDigit(c))
                    sb.Append(c);
                else
                    break;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Replaces every 15 digit item code that this run superseded with the number actually
        /// built (the ceiling-height blower variant), so the BOM lists the file that exists on
        /// disk rather than the standard it was copied from. Each swap is logged with its row.
        ///
        /// Returns the rows that were replaced: those are exactly the parts this run generated a
        /// new number for, which is what makes them CUSTOM in the TYPE column.
        /// </summary>
        private static HashSet<int> ApplySubstitutions(
            IXLWorksheet sheet, int lastRow, Dictionary<string, string> swaps, int itemCodeColumn)
        {
            var replaced = new HashSet<int>();

            if (swaps.Count == 0)
                return replaced;

            int hits = 0;

            for (int r = 1; r <= lastRow; r++)
            {
                IXLCell cell = sheet.Cell(r, itemCodeColumn);

                if (cell.IsEmpty())
                    continue;

                string stem = CodeStem(cell);

                string replacement;
                if (stem.Length == 0 || !swaps.TryGetValue(stem, out replacement))
                    continue;

                cell.Value = replacement;
                replaced.Add(r);
                hits++;

                LoggerService.Log("BOM",
                    $"BOM row {r}: item code {stem} replaced with the generated '{replacement}' " +
                    "(this run built a variant of that assembly).");
            }

            if (hits == 0)
            {
                LoggerService.Warning("BOM",
                    $"BOM: this run generated {swaps.Count} variant part number(s), but none of the " +
                    "standard codes they replace appear in the BOM (" +
                    string.Join(", ", swaps.Keys) + "). The BOM still lists the standard items - " +
                    "check the 15 digit code on the option sheet.");
            }

            return replaced;
        }

        //------------------------------------------------------
        // TYPE column: CUSTOM vs STANDARD.
        //------------------------------------------------------

        /// <summary>
        /// Fills the TYPE column for every part row: CUSTOM where this run generated a new
        /// number for the part, STANDARD everywhere else.
        ///
        /// The skeleton may already carry the column (headed "TYPE"), in which case it is used
        /// where it stands. Where it does not, one is INSERTED after CATEGORY in the generated
        /// workbook only - the skeleton is never written to - which shifts the item code and
        /// everything right of it one column across.
        /// </summary>
        private static void WriteTypeColumn(
            IXLWorksheet sheet, int lastRow, HashSet<int> customRows, int typeColumn, int itemCodeColumn)
        {
            if (typeColumn == 0)
            {
                sheet.Column(TypeInsertColumn).InsertColumnsBefore(1);

                typeColumn = TypeInsertColumn;
                itemCodeColumn++;   // the codes moved one column right with the insert

                IXLCell header = sheet.Cell(HeaderRow, typeColumn);
                header.Style = sheet.Cell(HeaderRow, typeColumn - 1).Style;
                header.Value = TypeHeader;

                sheet.Column(typeColumn).Width = 12;

                LoggerService.Log("BOM",
                    $"BOM: the skeleton has no '{TypeHeader}' column, so one was inserted at column " +
                    $"{sheet.Column(typeColumn).ColumnLetter()} of the generated BOM (item codes moved " +
                    "one column right).");
            }

            int custom = 0;
            int standard = 0;

            for (int r = HeaderRow + 1; r <= lastRow; r++)
            {
                // Only rows that name a part get a type - blank separators and the coloured
                // section banners ("DIRECT PARTS") are left alone.
                if (sheet.Cell(r, itemCodeColumn).IsEmpty())
                    continue;

                IXLCell cell = sheet.Cell(r, typeColumn);

                if (customRows.Contains(r))
                {
                    cell.Value = TypeCustom;
                    custom++;
                }
                else
                {
                    cell.Value = TypeStandard;
                    standard++;
                }
            }

            LoggerService.Log("BOM",
                $"BOM: {TypeHeader} column filled - {custom} {TypeCustom} part(s) (generated this run) " +
                $"and {standard} {TypeStandard}.");
        }

        /// <summary>
        /// The skeleton's own TYPE column, or 0 when it has none. Matched on the header text
        /// alone so "MFG TYPE" - a different column entirely - is never mistaken for it.
        /// </summary>
        private static int FindTypeColumn(IXLWorksheet sheet)
        {
            IXLCell lastHeader = sheet.Row(HeaderRow).LastCellUsed();
            int lastCol = lastHeader != null ? lastHeader.Address.ColumnNumber : 0;

            for (int c = 1; c <= lastCol; c++)
            {
                if (Normalise(sheet.Cell(HeaderRow, c).GetString()) == Normalise(TypeHeader))
                    return c;
            }

            return 0;
        }

        /// <summary>
        /// The 15 digit item code column, read from the header ("15 DIGIT ITEM CODE") so a
        /// skeleton that carries its own TYPE column - which pushes the codes one across - is
        /// still addressed correctly. Falls back to the historical column C, shifted right when
        /// a TYPE column sits at or before it.
        /// </summary>
        private static int FindItemCodeColumn(IXLWorksheet sheet, int typeColumn)
        {
            IXLCell lastHeader = sheet.Row(HeaderRow).LastCellUsed();
            int lastCol = lastHeader != null ? lastHeader.Address.ColumnNumber : 0;

            for (int c = 1; c <= lastCol; c++)
            {
                string header = Normalise(sheet.Cell(HeaderRow, c).GetString());

                if (header.Contains("15digit"))
                    return c;
            }

            int fallback = ItemCodeColumn;

            if (typeColumn > 0 && typeColumn <= fallback)
                fallback++;

            LoggerService.Debug("BOM",
                $"BOM: no '15 DIGIT ITEM CODE' header found; assuming column " +
                $"{sheet.Column(fallback).ColumnLetter()}.");

            return fallback;
        }

        /// <summary>
        /// The digits of an item-code cell. The codes are stored as NUMBERS, so the cell reads
        /// back as "1.01017100007241E+14" through GetString - the numeric value is formatted
        /// without exponent first, and only then reduced to digits.
        /// </summary>
        private static string CodeStem(IXLCell cell)
        {
            try
            {
                if (cell.DataType == XLDataType.Number)
                {
                    double d = cell.GetDouble();

                    if (Math.Abs(d) < 9.0e15 && Math.Abs(d - Math.Round(d)) < 0.0001)
                        return ((long)Math.Round(d)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                return Digits(cell.GetString());
            }
            catch
            {
                return string.Empty;
            }
        }
    }
}
