using Newtonsoft.Json;
using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.IO;

namespace LAFConfigurator.Services.Configurator
{
    /// <summary>
    /// Loads configurator.json (the module mapping) from the project root,
    /// the same location SettingsService reads Settings.json from.
    /// </summary>
    public class ConfiguratorConfigLoader
    {
        // Read from the exe's OWN folder (the build copies configurator.json there) so a deployed
        // folder is self-contained. (Previously walked up to the project root, which breaks in a
        // deployed flat folder.)
        public static string ConfigPath =>
            Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "configurator.json");

        public ConfiguratorConfig Load()
        {
            string path = ConfigPath;

            if (!File.Exists(path))
            {
                var ex = new FileNotFoundException("configurator.json not found.", path);
                LoggerService.Error("ConfiguratorConfigLoader", ex);
                throw ex;
            }

            LoggerService.Log("ConfiguratorConfigLoader", "Loading module map from: " + path);

            string json = File.ReadAllText(path);

            var config = JsonConvert.DeserializeObject<ConfiguratorConfig>(json);

            if (config == null)
            {
                var ex = new Exception("Unable to read configurator.json.");
                LoggerService.Error("ConfiguratorConfigLoader", ex);
                throw ex;
            }

            LoggerService.Log("ConfiguratorConfigLoader",
                $"Loaded {config.Modules.Count} module rules from {path}");
            LoggerService.Log("ConfiguratorConfigLoader",
                $"StandardRoot='{config.StandardRoot}' (part files) - note this is a DIFFERENT " +
                "path from the Excel workbook; check both when something is 'missing'.");

            return config;
        }
    }
}
