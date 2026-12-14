
using LAFConfigurator.Models;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace LAFConfigurator.Services
{
    public class ConfigurationValidator
    {
        public const bool EnforceCfmLimits = false;
        public static bool IsCfmOutsideLimits(double cfm) => cfm < 200 - 0.0001 || cfm > 2000 + 0.0001;
        public List<string> Validate(MachineConfiguration config)
        {
            var errors = new List<string>();

            // Configuration object protection
            if (config == null)
            {
                errors.Add("Machine configuration is missing.");
                return errors;
            }

            // Project information
            RequireValue(errors, config.WorkOrderNumber, "Work order number");

            // Machine selection
            RequireSupportedValue(
                errors, config.Machine, "Machine",
                "Laminar Air Flow Cabinet");

            RequireSupportedValue(
                errors, config.Model, "Model",
                "VLAF");

            // Working dimensions
            ValidateDimension(errors, config.WorkingWidth, config.WorkingWidthUnit, "Working width", 12, 96);

            ValidateDimension(errors, config.WorkingDepth, config.WorkingDepthUnit, "Working depth", 12, 60);

            ValidateDimension(errors, config.WorkingHeight, config.WorkingHeightUnit, "Working height", 12, 60);

            ValidateDimension(errors, config.WorkingSurfaceHeight, config.WorkingSurfaceHeightUnit, "Working surface height", 20, 30);

            // Filtration and air cleanliness
            RequireSupportedValue(
                errors, config.PreFilterSize, "Pre-filter size",
                ">1 µm", ">3 µm", ">5 µm");

            RequireSupportedValue(
                errors, config.MainFilter, "Main filter",
                "HEPA");

            RequireSupportedValue(
                errors, config.AirCleanlinessClass, "Air cleanliness class",
                "ISO 1",
                "ISO 2",
                "ISO 3 (Class 1)",
                "ISO 4 (Class 10)",
                "ISO 5 (Class 100)",
                "ISO 6 (Class 1,000)",
                "ISO 7 (Class 10,000)",
                "ISO 8 (Class 100,000)",
                "ISO 9",
                "ISO 9 ");

            // Airflow
            RequireSupportedValue(
                errors, config.AirflowVelocity, "Airflow velocity",
                "60", "90", "100");

            if (!Positive(config.AirflowVolume))
                errors.Add("Airflow volume must be a positive number.");

            RequireSupportedValue(
                errors, config.AirflowVolumeUnit, "Airflow volume unit",
                "CFM", "L/s", "m3/h", "m3/min");

            double airflow;
            if (EnforceCfmLimits && TryAirflowCfm(config.AirflowVolume, config.AirflowVolumeUnit, out airflow)
                && IsCfmOutsideLimits(airflow))
                errors.Add("Airflow volume must be between 200 and 2000 CFM.");

            // Material selection
            RequireSupportedValue(
                errors, config.MainBodyMaterial, "Main body material",
                "Epoxy coated steel", "SS 316L");

            RequireSupportedValue(
                errors, config.WorktableMaterial, "Worktable material",
                "SS 304", "Tempered Glass");

            RequireSupportedValue(
                errors, config.SideWallMaterial, "Side wall material",
                "SS 304", "Tempered Glass");

            return errors;
        }

        private static void RequireValue(
            List<string> errors,
            string value,
            string fieldName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                errors.Add($"{fieldName} is required.");
            }
        }

        private static void RequireSupportedValue(
            List<string> errors,
            string value,
            string fieldName,
            params string[] supportedValues)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                RequireValue(errors, value, fieldName);
                return;
            }

            if (Array.IndexOf(supportedValues, value) < 0)
            {
                errors.Add(
                    $"{fieldName} has an unsupported value '{value}'. " +
                    $"Supported values: {string.Join(", ", supportedValues)}.");
            }
        }

        // Demo input format: whole inches/mm, or feet+inches such as 4+6.
        public static bool TryDimensionMm(string value, string unit, out double mm)
        {
            mm = 0;
            int n;
            if (unit == "ft+in")
            {
                var parts = (value ?? "").Split('+');
                int feet, inches;
                if (parts.Length != 2 ||
                    !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out feet) ||
                    !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out inches) ||
                    feet < 0 || inches < 0 || inches > 11)
                    return false;
                mm = (feet * 12.0 + inches) * 25.4;
                return mm > 0;
            }
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n <= 0)
                return false;
            if (unit == "in") mm = n * 25.4;
            else if (unit == "mm") mm = n;
            else return false;
            return true;
        }

        private static void ValidateDimension(List<string> errors, string value, string unit,
            string label, int minIn, int maxIn)
        {
            double mm;
            if (!TryDimensionMm(value, unit, out mm))
                errors.Add(label + " requires a positive whole number or feet+inches (e.g. 4+6).");
            else if (mm < minIn * 25.4 - (unit == "mm" ? 0.5 : 0.000001) || mm > maxIn * 25.4 + (unit == "mm" ? 0.5 : 0.000001))
                errors.Add(label + " must be between " + minIn + " and " + maxIn + " inches.");
        }

        public static bool TryAirflowCfm(string value, string unit, out double cfm)
        {
            cfm = 0;
            double n;
            if (!Positive(value) || !double.TryParse(value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out n)) return false;
            switch (unit)
            {
                case "CFM": cfm = n; break;
                case "L/s": cfm = n / 0.4719474432; break;
                case "m3/h": cfm = n / 1.69901079552; break;
                case "m3/min": cfm = n / 0.028316846592; break;
                default: return false;
            }
            return !double.IsInfinity(cfm);
        }

        private static bool Positive(string value)
        {
            double number;

            return double.TryParse(
                value,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out number)
                && number > 0
                && !double.IsNaN(number)
                && !double.IsInfinity(number);
        }

        public List<string> ValidateChangePartPrerequisites(
            MachineConfiguration config)
        {
            return Validate(config);
        }
    }
}
