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
            r.FaceArea = (r.WidthMm / 304.8) * (r.HeightMm / 304.8);
            r.AirflowCfm = r.FaceArea * r.VelocityFpm;
            r.AvailableFilterArea = 0.9 * (r.WidthMm / 304.8 - 2.0 / 12.0) * (r.DepthMm / 304.8 - 2.0 / 12.0);
            r.RequiredFilterArea = r.FaceArea;
            if (double.IsNaN(r.AirflowCfm) || double.IsInfinity(r.AirflowCfm) || r.AirflowCfm <= 0)
                throw new InvalidDataException("Invalid calculated airflow.");
            return r;
        }
    }
}
