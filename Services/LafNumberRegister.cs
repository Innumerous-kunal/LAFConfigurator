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

        public string Reserve(bool assembly, int category, int subgroup, string workOrder, int minimumExistingSerial = 99)
        {
            if (Array.IndexOf(new[] {1,2,3,4,5,11,12,13,14,15}, category) < 0)
                throw new ArgumentException("Unsupported numbering category.");
            if (Array.IndexOf(new[] {1,4,10}, subgroup) < 0)
                throw new ArgumentException("Unsupported numbering subgroup.");
            string prefix = (assembly ? "2" : "1") + category.ToString("00", CultureInfo.InvariantCulture)
                + subgroup.ToString("00", CultureInfo.InvariantCulture);
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            using (var gate = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            using (var book = File.Exists(_path) ? new XLWorkbook(_path) : new XLWorkbook())
            {
                var sheet = book.Worksheets.Contains("Reservations") ? book.Worksheet("Reservations") : book.AddWorksheet("Reservations");
                if (sheet.Cell(1,1).IsEmpty())
                {
                    sheet.Cell(1,1).Value = "Number";
                    sheet.Cell(1,2).Value = "WorkOrder";
                    sheet.Cell(1,3).Value = "ReservedUtc";
                }
                if (sheet.Cell(1,1).GetString() != "Number") throw new InvalidDataException("Invalid number register.");
                int last = sheet.LastRowUsed().RowNumber();
                int serial = Math.Max(99, minimumExistingSerial);
                for (int row = 2; row <= last; row++)
                {
                    string number = sheet.Cell(row,1).GetString();
                    if (!number.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    int n;
                    if (number.Length != 8 || !int.TryParse(number.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 100)
                        throw new InvalidDataException("Invalid registered number: " + number);
                    serial = Math.Max(serial, n);
                }
                if (serial >= 999) throw new InvalidOperationException("Number range exhausted: " + prefix);
                string result = prefix + (serial + 1).ToString("000", CultureInfo.InvariantCulture);
                sheet.Cell(last+1,1).Value = result;
                sheet.Cell(last+1,2).Value = workOrder ?? "";
                sheet.Cell(last+1,3).Value = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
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
