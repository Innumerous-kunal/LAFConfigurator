using System;
using System.IO;
using System.Globalization;
using ClosedXML.Excel;

namespace LAFConfigurator.Services
{
    // Persistent serial reservation. A failed generation never returns a serial.
    public sealed class LafNumberRegister
    {
        private readonly string _path;
        public LafNumberRegister(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Register path is required.");
            _path = Path.GetFullPath(path);
        }

        // Persistent catalog of successfully saved filters. Only existing files
        // are eligible; reservations alone are never evidence of successful CAD.
        public string FindFilter(double[] dimensions)
        {
            if (dimensions == null || dimensions.Length != 3) return null;
            using (var gate = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            using (var book = new XLWorkbook(_path))
            {
                if (!book.Worksheets.Contains("FilterCatalog")) return null;
                var sheet = book.Worksheet("FilterCatalog");
                var last = sheet.LastRowUsed();
                if (last == null) return null;
                for (int row = 2; row <= last.RowNumber(); row++)
                {
                    string number = sheet.Cell(row,1).GetString();
                    string file = sheet.Cell(row,5).GetString();
                    if (number.Length != 8 || !number.StartsWith("11204", StringComparison.Ordinal) || !File.Exists(file)) continue;
                    bool match = true;
                    for (int i = 0; i < 3; i++)
                    {
                        double value;
                        if (!double.TryParse(sheet.Cell(row,i+2).GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                            double.IsNaN(value) || Math.Abs(value-dimensions[i]) > 1.0) match = false;
                    }
                    if (match) return number;
                }
                return null;
            }
        }

        public void RecordFilter(string number, double[] dimensions, string file)
        {
            if (dimensions == null || dimensions.Length != 3 || !File.Exists(file)) return;
            using (var gate = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            using (var book = new XLWorkbook(_path))
            {
                var sheet = book.Worksheets.Contains("FilterCatalog") ? book.Worksheet("FilterCatalog") : book.AddWorksheet("FilterCatalog");
                if (sheet.LastRowUsed() == null)
                {
                    string[] headers = {"Number","Xmm","Ymm","Zmm","File"};
                    for (int i=0;i<headers.Length;i++) sheet.Cell(1,i+1).Value= headers[i];
                }
                int row = sheet.LastRowUsed().RowNumber()+1;
                sheet.Cell(row,1).Value=number;
                for(int i=0;i<3;i++) sheet.Cell(row,i+2).Value=dimensions[i].ToString("R", CultureInfo.InvariantCulture);
                sheet.Cell(row,5).Value=file;
                string temp = _path + "." + Guid.NewGuid().ToString("N") + ".xlsx";
                try { book.SaveAs(temp); File.Replace(temp,_path,null); }
                finally { if(File.Exists(temp)) File.Delete(temp); }
            }
        }

        public string Reserve(bool assembly, int category, int subgroup, string workOrder, int minimumExistingSerial = 99)
        {
            if (Array.IndexOf(new[] {1,2,3,4,5,11,12,13,14,15}, category) < 0)
                throw new ArgumentException("Unsupported numbering category.");
            if (Array.IndexOf(new[] {1,4,10}, subgroup) < 0)
                throw new ArgumentException("Unsupported numbering subgroup.");
            if (string.IsNullOrWhiteSpace(workOrder)) throw new ArgumentException("Work order is required.");
            workOrder = workOrder.Trim();
            string prefix = (assembly ? "2" : "1") + category.ToString("00", CultureInfo.InvariantCulture)
                + subgroup.ToString("00", CultureInfo.InvariantCulture);
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            using (var gate = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            using (var book = File.Exists(_path) ? new XLWorkbook(_path) : new XLWorkbook())
            {
                var sheet = book.Worksheets.Contains("Reservations") ? book.Worksheet("Reservations") : book.AddWorksheet("Reservations");
                string[] headers = { "Sr no", "Category", "WorkOrder", "Number", "ReservedUtc" };
                if (sheet.LastRowUsed() == null)
                {
                    for (int col = 1; col <= headers.Length; col++)
                        sheet.Cell(1,col).Value = headers[col-1];
                }
                for (int col = 1; col <= headers.Length; col++)
                    if (!string.Equals(sheet.Cell(1,col).GetString().Trim(), headers[col-1], StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Invalid register header in column " + col + ". Expected " + headers[col-1]);
                int last = sheet.LastRowUsed().RowNumber();
                int serial = Math.Max(99, minimumExistingSerial);
                int maxWorkOrderSerial = 0;
                int workOrderSerial = 0;
                for (int row = 2; row <= last; row++)
                {
                    string number = sheet.Cell(row,4).GetString().Trim();
                    string existingOrder = sheet.Cell(row,3).GetString().Trim();
                    if (number.Length == 0 && existingOrder.Length == 0 && sheet.Cell(row,1).IsEmpty() && sheet.Cell(row,2).IsEmpty() && sheet.Cell(row,5).IsEmpty()) continue;
                    int orderSerial;
                    if (existingOrder.Length == 0 || !int.TryParse(sheet.Cell(row,1).GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out orderSerial) || orderSerial <= 0)
                        throw new InvalidDataException("Invalid work order serial at register row " + row);
                    maxWorkOrderSerial = Math.Max(maxWorkOrderSerial, orderSerial);
                    if (string.Equals(existingOrder, workOrder, StringComparison.OrdinalIgnoreCase))
                    {
                        if (workOrderSerial != 0 && workOrderSerial != orderSerial)
                            throw new InvalidDataException("Conflicting Sr no entries for work order " + workOrder);
                        workOrderSerial = orderSerial;
                    }
                    if (!number.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    int n;
                    if (number.Length != 8 || !int.TryParse(number.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 100)
                        throw new InvalidDataException("Invalid registered number: " + number);
                    serial = Math.Max(serial, n);
                }
                if (serial >= 999) throw new InvalidOperationException("Number range exhausted: " + prefix);
                if (workOrderSerial == 0) workOrderSerial = checked(maxWorkOrderSerial + 1);
                string result = prefix + (serial + 1).ToString("000", CultureInfo.InvariantCulture);
                sheet.Cell(last+1,1).Value = workOrderSerial;
                sheet.Cell(last+1,2).Value = assembly ? "Assembly" : "Part";
                sheet.Cell(last+1,3).Value = workOrder;
                sheet.Cell(last+1,4).Value = result;
                sheet.Cell(last+1,5).Value = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                string temp = _path + "." + Guid.NewGuid().ToString("N") + ".xlsx";
                try
                {
                    book.SaveAs(temp);
                    if (File.Exists(_path)) File.Replace(temp, _path, null);
                    else File.Move(temp, _path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                return result;
            }
        }
    }
}
