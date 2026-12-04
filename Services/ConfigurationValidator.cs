using LAFConfigurator.Models;
using System.Collections.Generic;
using System.Globalization;
namespace LAFConfigurator.Services
{
    public class ConfigurationValidator
    {
        public List<string> Validate(MachineConfiguration config)
        {
            var errors = new List<string>();
            if (string.IsNullOrWhiteSpace(config.WorkOrderNumber))
                errors.Add("WorkOrderNumber is required.");
            if (string.IsNullOrWhiteSpace(config.Machine))
                errors.Add("Machine is required.");
            if (string.IsNullOrWhiteSpace(config.Model))
                errors.Add("Model is required.");
            if (!Positive(config.WorkingWidth))
                errors.Add("WorkingWidth must be a positive number.");
            if (!Positive(config.WorkingDepth))
                errors.Add("WorkingDepth must be a positive number.");
            if (!Positive(config.WorkingHeight))
                errors.Add("WorkingHeight must be a positive number.");
            if (!Positive(config.WorkingSurfaceHeight))
                errors.Add("WorkingSurfaceHeight must be a positive number.");
            if (string.IsNullOrWhiteSpace(config.PreFilterSize))
                errors.Add("PreFilterSize is required.");
            if (string.IsNullOrWhiteSpace(config.MainFilter))
                errors.Add("MainFilter is required.");
            if (string.IsNullOrWhiteSpace(config.AirCleanlinessClass))
                errors.Add("AirCleanlinessClass is required.");
            if (string.IsNullOrWhiteSpace(config.AirflowVelocity))
                errors.Add("AirflowVelocity is required.");
            if (!Positive(config.AirflowVolume))
                errors.Add("AirflowVolume must be a positive number.");
            if (string.IsNullOrWhiteSpace(config.MainBodyMaterial))
                errors.Add("MainBodyMaterial is required.");
            if (string.IsNullOrWhiteSpace(config.WorktableMaterial))
                errors.Add("WorktableMaterial is required.");
            if (string.IsNullOrWhiteSpace(config.SideWallMaterial))
                errors.Add("SideWallMaterial is required.");
            return errors;
        }
        private static bool Positive(string value)
        {
            double n;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n > 0 && !double.IsInfinity(n);
        }
        public List<string> ValidateChangePartPrerequisites(MachineConfiguration config)
        {
            return Validate(config);
        }
    }
}
