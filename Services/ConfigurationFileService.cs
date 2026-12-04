using Newtonsoft.Json;
using LAFConfigurator.Models;
using LAFConfigurator.State;
using System.IO;
using LAFConfigurator.Services.Infrastructure;

namespace LAFConfigurator.Services
{
    public class ConfigurationFileService
    {
        public string CurrentFileName { get; private set; }

        public bool HasFile =>
            !string.IsNullOrWhiteSpace(CurrentFileName);

        //----------------------------------------------------
        // Save
        //----------------------------------------------------
        public bool Save(ConfigurationFile configuration)
        {
            if (!HasFile)
                return false;

            Save(configuration, CurrentFileName);

            LoggerService.Log("ConfigurationFileService", "Saved configuration to " + CurrentFileName);

            return true;
        }

        //----------------------------------------------------
        // Save As
        //----------------------------------------------------
        public void Save(ConfigurationFile configuration, string fileName)
        {
            string json = JsonConvert.SerializeObject(
                configuration,
                Formatting.Indented);

            File.WriteAllText(fileName, json);

            CurrentFileName = fileName;
            ApplicationState.CurrentConfigurationFile = fileName;
            ApplicationState.IsDirty = false;

            LoggerService.Log("ConfigurationFileService", "Saved configuration to " + fileName);
        }

        //----------------------------------------------------
        // Load
        //----------------------------------------------------
        public ConfigurationFile Load(string fileName)
        {
            if (!File.Exists(fileName))
                throw new FileNotFoundException(
                    "Configuration file not found.",
                    fileName);

            string json = File.ReadAllText(fileName);

            CurrentFileName = fileName;
            ApplicationState.CurrentConfigurationFile = fileName;
            ApplicationState.IsDirty = false;

            var config = JsonConvert.DeserializeObject<ConfigurationFile>(json);

            if (config == null)
                throw new InvalidDataException(
                    "Invalid configuration file.");

            LoggerService.Log("ConfigurationFileService", "Loaded configuration from " + fileName);

            return config;
        }

        //----------------------------------------------------
        // Update after Generate
        //----------------------------------------------------
        public void UpdateGeneratedAssembly(string assemblyPath)
        {
            if (!HasFile)
                return;

            var config = Load(CurrentFileName);

            if (config.ProjectInfo != null)
            {
                config.ProjectInfo.LastGeneratedAssembly = assemblyPath;

                Save(config, CurrentFileName);
            }
        }

        //----------------------------------------------------
        // Current File
        //----------------------------------------------------
        public string GetCurrentFile()
        {
            return CurrentFileName;
        }

        //----------------------------------------------------
        // New Configuration
        //----------------------------------------------------
        public void ClearCurrentFile()
        {
            CurrentFileName = string.Empty;
            ApplicationState.CurrentConfigurationFile = string.Empty;
            ApplicationState.IsDirty = false;
        }
    }
}