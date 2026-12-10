
using LAFConfigurator.Models;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace LAFConfigurator.Services
{
    public class ConfigurationValidator
    {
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
            if (!PositiveWholeNumber(config.WorkingWidth))
                errors.Add("Working width must be a positive whole number.");

            RequireSupportedValue(
                errors, config.WorkingWidthUnit, "Working width unit",
                "in", "mm");

            if (!PositiveWholeNumber(config.WorkingDepth))
                errors.Add("Working depth must be a positive whole number.");

            RequireSupportedValue(
                errors, config.WorkingDepthUnit, "Working depth unit",
                "in", "mm");

            if (!PositiveWholeNumber(config.WorkingHeight))
                errors.Add("Working height must be a positive whole number.");

            RequireSupportedValue(
                errors, config.WorkingHeightUnit, "Working height unit",
                "in", "mm");

            if (!PositiveWholeNumber(config.WorkingSurfaceHeight))
                errors.Add("Working surface height must be a positive whole number.");

            RequireSupportedValue(
                errors, config.WorkingSurfaceHeightUnit, "Working surface height unit",
                "in", "mm");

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

        private static bool PositiveWholeNumber(string value)
        {
            int number;

            return int.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out number)
                && number > 0;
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
