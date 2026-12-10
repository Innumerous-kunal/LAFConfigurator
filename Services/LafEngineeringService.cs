using System;
using System.IO;
using System.Globalization;
using ClosedXML.Excel;
using LAFConfigurator.Models;

namespace LAFConfigurator.Services
{
    public sealed class LafEngineeringResult
    {
        public double WidthMm, DepthMm, HeightMm, SurfaceHeightMm;
        public double VelocityFpm, AirflowCfm, FaceArea, AvailableFilterArea, RequiredFilterArea;
        public bool FilterSufficient => AvailableFilterArea >= RequiredFilterArea;
    }

    public static class LafEngineeringService
    {
        public static LafEngineeringResult Calculate(MachineConfiguration c)
        {
            if (c == null) throw new ArgumentNullException(nameof(c));
            var r = new LafEngineeringResult();
            if (!ConfigurationValidator.TryDimensionMm(c.WorkingWidth,c.WorkingWidthUnit,out r.WidthMm) ||
                !ConfigurationValidator.TryDimensionMm(c.WorkingDepth,c.WorkingDepthUnit,out r.DepthMm) ||
                !ConfigurationValidator.TryDimensionMm(c.WorkingHeight,c.WorkingHeightUnit,out r.HeightMm) ||
                !double.TryParse(c.AirflowVelocity, NumberStyles.None, CultureInfo.InvariantCulture,out r.VelocityFpm) ||
                r.VelocityFpm <= 0) throw new InvalidOperationException("Incomplete engineering inputs.");
            ConfigurationValidator.TryDimensionMm(c.WorkingSurfaceHeight,c.WorkingSurfaceHeightUnit,out r.SurfaceHeightMm);
            string configured = new SettingsService().Load().EngineeringExcel;
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                string.IsNullOrWhiteSpace(configured) ? "Automation formulas.xlsx" : configured);
            using (var workbook = new XLWorkbook(path))
            {
                var sheet = workbook.Worksheet("Sheet2");
                sheet.Cell("L3").Value = r.WidthMm / 304.8;
                sheet.Cell("L4").Value = r.DepthMm / 304.8;
                sheet.Cell("L5").Value = r.HeightMm / 304.8;
                sheet.Cell("L7").Value = r.VelocityFpm;
                sheet.Cell("L17").FormulaA1 = "IF(L16<=L15,1,0)";
                r.FaceArea = sheet.Cell("L6").GetDouble();
                r.AirflowCfm = sheet.Cell("L9").GetDouble();
                r.AvailableFilterArea = sheet.Cell("L15").GetDouble();
                r.RequiredFilterArea = sheet.Cell("L16").GetDouble();
                foreach (double n in new[] {r.FaceArea,r.AirflowCfm,r.AvailableFilterArea,r.RequiredFilterArea})
                    if (double.IsNaN(n) || double.IsInfinity(n) || n <= 0)
                        throw new InvalidDataException("Invalid engineering workbook result.");
                workbook.Save();
            }
            return r;
        }
    }
}
