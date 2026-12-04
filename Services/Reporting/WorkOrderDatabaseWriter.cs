using ClosedXML.Excel;
using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LAFConfigurator.Services.Reporting
{
    /// <summary>
    /// Appends a run to the central Work Order Database workbook - one row per selected vial,
    /// with the machine columns repeated on each, matching how an existing work order is laid
    /// out in that file.
    ///
    /// A work order is ONE entry in the register: every row of the run carries the same Sr no,
    /// and a blank row is left between one work order's block and the next.
    ///
    /// The workbook lives at a FIXED path from Settings.json (WorkOrderDatabaseExcel); it is a
    /// register that grows run by run, not a per-run deliverable.
    /// </summary>
    public class WorkOrderDatabaseWriter
    {
        private const string SheetName = "Database";

        // Data starts on row 5: row 3 holds the headers, row 4 the vial sub-headers.
        private const int FirstDataRow = 5;
        private const int HeaderRow = 3;

        // "Sr no" - a running serial that continues across runs, ONE per work order (shared by
        // every vial row of that work order), not one per row.
        private const string SerialColumn = "A";
        private const string SerialHeader = "Sr no";

        // A financial year runs April to March, so anything before April belongs to the year
        // that started the previous calendar year.
        private const int FinancialYearStartMonth = 4;

        /// <summary>
        /// Writes one row per vial. Returns the workbook path on success, null when nothing was
        /// written (no path configured, file missing, or open in Excel).
        /// </summary>
        public string Append(
            string workbookPath,
            MachineConfiguration config,
            List<VialSelectionModel> vials,
            string generatedBy)
        {
            if (string.IsNullOrWhiteSpace(workbookPath))
            {
                LoggerService.Warning("WorkOrderDatabase",
                    "No 'WorkOrderDatabaseExcel' path is set in Settings.json; skipping the " +
                    "work order database update.");
                return null;
            }

            if (!File.Exists(workbookPath))
            {
                LoggerService.Warning("WorkOrderDatabase",
                    "Work order database not found, so nothing was recorded: " + workbookPath);
                return null;
            }

            // Excel takes an exclusive lock on an open workbook. Saving over it would fail
            // half-way, so check first and leave the file alone.
            if (IsFileLocked(workbookPath))
            {
                LoggerService.Warning("WorkOrderDatabase",
                    "The work order database is OPEN in Excel, so this run was NOT recorded in it: " +
                    workbookPath + " - close it and the next run will append normally.");
                return null;
            }

            var rows = (vials ?? new List<VialSelectionModel>())
                .Where(v => v != null)
                .ToList();

            // A machine with no vials still deserves its machine row; write one blank-vial row.
            if (rows.Count == 0)
                rows.Add(null);

            using (var workbook = new XLWorkbook(workbookPath))
            {
                IXLWorksheet sheet;
                if (!workbook.Worksheets.TryGetWorksheet(SheetName, out sheet))
                {
                    LoggerService.Warning("WorkOrderDatabase",
                        $"The workbook has no '{SheetName}' sheet, so this run was not recorded: " +
                        workbookPath);
                    return null;
                }

                // The serial column must be the FIRST column. Everything below addresses cells by
                // letter, so a serial column missing or sitting mid-sheet would shift every value
                // one column out of place - silent corruption of a shared register.
                string problem;
                if (!CheckSerialColumn(sheet, out problem))
                {
                    LoggerService.Warning("WorkOrderDatabase",
                        $"The work order database column layout is wrong, so this run was NOT " +
                        $"recorded: in sheet '{SheetName}', {problem} File: {workbookPath}");
                    return null;
                }

                EnsureSerialHeader(sheet);

                int firstRow = FirstInsertRow(sheet);

                // One blank line between work orders, so each entry reads as its own block. The
                // separator is left BEFORE this run's rows rather than written after them: a row
                // written as "empty" would still count as used and the next run would land two
                // rows down, growing a gap every time.
                bool separated = false;

                if (firstRow > FirstDataRow && sheet.Row(firstRow - 1).CellsUsed().Any())
                {
                    firstRow++;
                    separated = true;
                }

                int row = firstRow;

                // ONE serial for the whole work order - every vial row of this run repeats it,
                // the way the machine columns do. Where the sheet is already numbered (a register
                // seeded down the page), that number is the entry's identity and is kept as-is.
                double preprinted;
                bool fromSheet = TryReadNumber(sheet.Cell(firstRow, SerialColumn), out preprinted);

                int serial = fromSheet
                    ? (int)Math.Round(preprinted)
                    : SeedSerialNumber(sheet, firstRow);

                DateTime now = DateTime.Now;

                foreach (VialSelectionModel vial in rows)
                {
                    sheet.Cell(row, SerialColumn).Value = serial;

                    // Per-vial detail is Verbose-gated; the summary line below is always written.
                    LoggerService.Debug("WorkOrderDatabase",
                        $"   row {row} (Sr {serial}): vial '{Text(vial?.Size)}' ({VialType(vial)})");

                    WriteRow(sheet, row, config, vial, generatedBy, now);
                    row++;
                }

                if (fromSheet)
                    LoggerService.Log("WorkOrderDatabase",
                        $"Row {firstRow} was already numbered Sr {serial} in the sheet; used that " +
                        "for the whole work order rather than issuing a new one.");

                workbook.Save();

                // Name the work order and the exact rows: this file is a shared register that
                // several runs append to, so "3 rows written" alone cannot be traced back.
                LoggerService.Success("WorkOrderDatabase",
                    $"Work order '{Text(config?.WorkOrderNumber)}' recorded in the work order " +
                    $"database: {rows.Count} row(s) at row {firstRow}" +
                    (rows.Count > 1 ? $"-{row - 1}" : string.Empty) +
                    $", all as Sr {serial}" +
                    (separated ? " (blank row left above it)" : string.Empty) +
                    " of sheet '" + SheetName + "' -> " + workbookPath);
            }

            return workbookPath;
        }

        /// <summary>
        /// Checks that the serial column is the FIRST column and nowhere else. Every write below
        /// addresses cells by letter, so a serial column anywhere but A puts every value one
        /// column out of place - silent corruption of a shared register. Three ways it can be
        /// wrong, each with its own fix; <paramref name="problem"/> carries the message.
        ///
        /// A BLANK A3 passes: that is what an inserted-but-unlabelled column looks like, and
        /// <see cref="EnsureSerialHeader"/> titles it.
        /// </summary>
        private static bool CheckSerialColumn(IXLWorksheet sheet, out string problem)
        {
            problem = null;

            string headerA = sheet.Cell(HeaderRow, SerialColumn).GetString().Trim();

            // 1. A serial column exists, but somewhere other than the first column. Checked
            //    BEFORE the "never added" case below, so the message names what was actually
            //    done ("it is at column D") instead of just "column A is still Year".
            IXLCell lastHeader = sheet.Row(HeaderRow).LastCellUsed();
            int lastCol = lastHeader != null ? lastHeader.Address.ColumnNumber : 1;

            for (int col = 2; col <= lastCol; col++)
            {
                string header = sheet.Cell(HeaderRow, col).GetString().Trim();

                if (!IsSerialHeader(header))
                    continue;

                problem =
                    $"the '{header}' column is at column " +
                    $"{sheet.Cell(HeaderRow, col).Address.ColumnLetter}, but it must be the FIRST " +
                    $"column. FIX: move it to column {SerialColumn} (cut the column and insert it " +
                    "before Year), so every other column keeps its place.";
                return false;
            }

            // 2. The column was never inserted - A is still Year, as it was before this existed.
            if (headerA.IndexOf("year", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                problem =
                    $"cell {SerialColumn}{HeaderRow} reads '{headerA}', so column {SerialColumn} is " +
                    $"still the Year column - the '{SerialHeader}' column was never added. " +
                    $"FIX: insert one column before column {SerialColumn} and title it " +
                    $"'{SerialHeader}' (Year then becomes B).";
                return false;
            }

            // 3. Column A exists but belongs to something else, so serials would land under the
            //    wrong heading and that column's own values would be overwritten.
            if (headerA.Length > 0 && !IsSerialHeader(headerA))
            {
                problem =
                    $"column {SerialColumn} is titled '{headerA}', not '{SerialHeader}'. The first " +
                    $"column must be the serial column. FIX: insert a '{SerialHeader}' column " +
                    $"before it, or retitle {SerialColumn}{HeaderRow}.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Recognises the serial heading however it is punctuated - "Sr no", "Sr. No.", "S.No",
        /// "Serial number". Compared on letters and digits only, so spacing and dots never matter.
        /// No other heading in this sheet begins that way, so there is nothing to collide with.
        /// </summary>
        private static bool IsSerialHeader(string header)
        {
            if (string.IsNullOrWhiteSpace(header))
                return false;

            var sb = new System.Text.StringBuilder(header.Length);

            foreach (char c in header)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }

            string normalised = sb.ToString();

            return normalised.StartsWith("sr", StringComparison.Ordinal) ||
                   normalised.StartsWith("sno", StringComparison.Ordinal) ||
                   normalised.StartsWith("serial", StringComparison.Ordinal);
        }

        /// <summary>
        /// Titles the serial column when the inserted column was left unlabelled. Only ever
        /// fills a BLANK cell, so a heading worded differently ("Sr. No.", "S.No") is left alone.
        /// </summary>
        private static void EnsureSerialHeader(IXLWorksheet sheet)
        {
            IXLCell cell = sheet.Cell(HeaderRow, SerialColumn);

            if (!cell.IsEmpty())
                return;

            cell.Value = SerialHeader;

            LoggerService.Log("WorkOrderDatabase",
                $"Cell {SerialColumn}{HeaderRow} was blank; titled it '{SerialHeader}'.");
        }

        /// <summary>
        /// The serial to issue to the first UNNUMBERED row of this run - rows the sheet already
        /// numbers keep their own number and never consult this.
        ///
        /// Taken from the nearest numbered row ABOVE the insert point, plus one. Deliberately not
        /// the highest serial anywhere in the column: a register pre-numbered all the way down
        /// (the way the work order numbers are seeded) would then jump to the bottom of the sheet
        /// and leave a hole for every row in between.
        ///
        /// With nothing numbered above - the first run after the column was added - it falls back
        /// to the number of work orders already recorded (counted by distinct work order number,
        /// NOT by row, because one work order spans several vial rows), so a register holding 3
        /// work orders starts the new one at 4. An empty register starts at 1.
        /// </summary>
        private static int SeedSerialNumber(IXLWorksheet sheet, int firstInsertRow)
        {
            for (int row = firstInsertRow - 1; row >= FirstDataRow; row--)
            {
                double value;
                if (TryReadNumber(sheet.Cell(row, SerialColumn), out value))
                    return (int)Math.Round(value) + 1;
            }

            int lastUsed = sheet.LastRowUsed() != null ? sheet.LastRowUsed().RowNumber() : 0;

            var workOrders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int row = FirstDataRow; row <= lastUsed; row++)
            {
                if (!HasRowData(sheet, row))
                    continue;

                string workOrder = sheet.Cell(row, "C").GetString().Trim();

                // An unnamed recorded row cannot be grouped with anything, so it counts alone.
                workOrders.Add(workOrder.Length > 0 ? workOrder : "row " + row);
            }

            return workOrders.Count + 1;
        }

        /// <summary>
        /// Reads a cell as a number whether it was stored as one or typed as text. Anything
        /// unreadable (a stray label, a broken formula) is skipped rather than thrown on - this
        /// runs at the very end of a half-hour generation.
        /// </summary>
        private static bool TryReadNumber(IXLCell cell, out double value)
        {
            value = 0;

            try
            {
                if (cell == null || cell.IsEmpty())
                    return false;

                if (cell.DataType == XLDataType.Number)
                {
                    value = cell.GetDouble();
                    return true;
                }

                return double.TryParse(cell.GetString().Trim(), NumberStyles.Any,
                    CultureInfo.InvariantCulture, out value);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// The first row free for a new work order: BELOW everything already in the sheet.
        ///
        /// "Already in the sheet" means ANY content at all, not just recorded machine data - the
        /// register is seeded far in advance with rows carrying only a serial and a reserved work
        /// order number (Sr 10 / WO/007 ...). Those are entries, not blank slots: filling one
        /// would overwrite a work order number somebody set aside. So the run always appends
        /// after the last non-empty row, even when that leaves reserved rows unused above it.
        /// </summary>
        private static int FirstInsertRow(IXLWorksheet sheet)
        {
            int lastUsed = sheet.LastRowUsed() != null ? sheet.LastRowUsed().RowNumber() : 0;

            // Walk back over rows that are styled but hold nothing, so a block of formatted
            // empty rows at the bottom does not push the entry into the middle of nowhere.
            for (int row = lastUsed; row >= FirstDataRow; row--)
            {
                if (sheet.Row(row).CellsUsed().Any())
                    return row + 1;
            }

            return FirstDataRow;
        }

        /// <summary>
        /// True when a row holds a real recorded work order rather than a reserved placeholder.
        /// Judged on D..Z (Customer through Total height): the serial in A and the reserved work
        /// order number in C are both present on rows nobody has filled in yet. Used only to size
        /// the serial fallback - see <see cref="SeedSerialNumber"/>.
        /// </summary>
        private static bool HasRowData(IXLWorksheet sheet, int row)
        {
            for (int col = 4; col <= 26; col++)   // D..Z
            {
                if (!sheet.Cell(row, col).IsEmpty())
                    return true;
            }

            return false;
        }

        // Column map. "Sr no" occupies A, so every other column sits ONE to the right of where
        // it did before that column existed: Year B, WO number C ... Remarks (Machine) AB.
        // Column A is NOT written here - the caller keeps the sheet's own number where there is
        // one and only issues a new one where there is not.
        private static void WriteRow(
            IXLWorksheet sheet,
            int row,
            MachineConfiguration config,
            VialSelectionModel vial,
            string generatedBy,
            DateTime now)
        {
            // Machine columns - repeated on every vial row of the same work order.
            SetText(sheet.Cell(row, "B"), FinancialYear(now));
            SetText(sheet.Cell(row, "C"), Text(config?.WorkOrderNumber));
            SetText(sheet.Cell(row, "D"), Text(config?.CustomerName));
            SetText(sheet.Cell(row, "E"), Text(generatedBy));

            sheet.Cell(row, "F").Value = now.Date;
            sheet.Cell(row, "F").Style.DateFormat.Format = "dd/mm/yyyy";

            SetText(sheet.Cell(row, "G"), Text(config?.Machine));
            SetText(sheet.Cell(row, "H"), Text(config?.Model));
            SetText(sheet.Cell(row, "I"), Text(config?.ProductionDirection));
            SetText(sheet.Cell(row, "J"), Text(config?.InfeedMechanism));

            sheet.Cell(row, "K").Value = config?.TankCount ?? 0;

            SetText(sheet.Cell(row, "L"), TransportHeight(config));
            SetNumberOrText(sheet.Cell(row, "M"), Text(config?.CeilingHeight));

            SetText(sheet.Cell(row, "N"), Text(config?.ControlUnit));
            SetText(sheet.Cell(row, "O"), Text(config?.ExhaustValveType));
            SetText(sheet.Cell(row, "P"), YesNo(config?.ExhaustBlowerFilter));
            SetText(sheet.Cell(row, "Q"), Text(config?.ThirdWashCycle));
            SetText(sheet.Cell(row, "R"), FilterSizes(config));
            SetText(sheet.Cell(row, "S"), Text(config?.FilterHousingMake));
            SetText(sheet.Cell(row, "T"), Text(config?.UtilityValveMake));

            // Vial columns.
            SetText(sheet.Cell(row, "U"), VialType(vial));
            SetText(sheet.Cell(row, "V"), Text(vial?.Size));

            SetNumber(sheet.Cell(row, "W"), vial?.BodyDia);
            SetNumber(sheet.Cell(row, "X"), vial?.NeckDia);
            SetNumber(sheet.Cell(row, "Y"), vial?.ShoulderHeight);
            SetNumber(sheet.Cell(row, "Z"), vial?.TotalHeight);

            SetText(sheet.Cell(row, "AA"), Text(vial?.Remarks));
            SetText(sheet.Cell(row, "AB"), Text(config?.MachineRemarks));
        }

        /// <summary>"2026-2027" for any date from April 2026 to March 2027.</summary>
        private static string FinancialYear(DateTime date)
        {
            int startYear = date.Month >= FinancialYearStartMonth ? date.Year : date.Year - 1;

            return startYear.ToString(CultureInfo.InvariantCulture) + "-" +
                   (startYear + 1).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The standard height is recorded as "920 (standard)", anything else as typed.</summary>
        private static string TransportHeight(MachineConfiguration config)
        {
            string height = Text(config?.TransportHeight);

            return height == "920" ? "920 (standard)" : height;
        }

        /// <summary>
        /// The four wash filter meshes as one "(RW,PW,WFI,CA)" value, matching the column header.
        /// The UI stores them as "5 micron"; only the number is recorded.
        /// </summary>
        private static string FilterSizes(MachineConfiguration config)
        {
            if (config == null)
                return string.Empty;

            string rw = MicronValue(config.RWFilter);
            string pw = MicronValue(config.PWFilter);
            string wfi = MicronValue(config.WFIFilter);
            string ca = MicronValue(config.CompressedAirFilter);

            if (rw.Length == 0 && pw.Length == 0 && wfi.Length == 0 && ca.Length == 0)
                return string.Empty;

            return "(" + rw + "," + pw + "," + wfi + "," + ca + ")";
        }

        private static string MicronValue(string filter)
        {
            string value = Text(filter);

            int micron = value.IndexOf("micron", StringComparison.OrdinalIgnoreCase);

            return micron >= 0 ? value.Substring(0, micron).Trim() : value;
        }

        private static string VialType(VialSelectionModel vial)
        {
            if (vial == null || string.IsNullOrWhiteSpace(vial.Size))
                return string.Empty;

            return vial.IsStandardVial ? "Standard" : "Non-standard";
        }

        private static string YesNo(bool? value)
        {
            return value.HasValue ? (value.Value ? "Yes" : "No") : string.Empty;
        }

        /// <summary>
        /// Writes text, or leaves the cell genuinely BLANK when there is none. Writing "" would
        /// instead store an empty-string cell, which Excel filters treat as a value and which
        /// would make <see cref="FirstInsertRow"/> stop seeing the row as free.
        /// </summary>
        private static void SetText(IXLCell cell, string value)
        {
            if (string.IsNullOrEmpty(value))
                cell.Value = Blank.Value;
            else
                cell.Value = value;
        }

        private static void SetNumber(IXLCell cell, double? value)
        {
            if (value.HasValue)
                cell.Value = value.Value;
            else
                cell.Value = Blank.Value;
        }

        /// <summary>
        /// Writes a numeric string as a number so the column stays sortable, and anything else
        /// (e.g. a height typed with a unit) as plain text.
        /// </summary>
        private static void SetNumberOrText(IXLCell cell, string value)
        {
            double number;
            if (!string.IsNullOrWhiteSpace(value) &&
                double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out number))
                cell.Value = number;
            else
                SetText(cell, value);
        }

        private static string Text(string value)
        {
            return (value ?? string.Empty).Trim();
        }

        /// <summary>True when another process (typically Excel) holds the file open.</summary>
        private static bool IsFileLocked(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return false;
                }
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }
    }
}
