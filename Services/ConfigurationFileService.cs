using System;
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

        private static void ValidateFileStructure(
            ConfigurationFile configuration)
        {
            if (configuration == null)
            {
                throw new InvalidDataException(
                    "Invalid configuration file.");
            }

            if (string.IsNullOrWhiteSpace(configuration.SchemaVersion))
            {
                throw new InvalidDataException(
                    "The configuration file has no schema version. " +
                    "Legacy configuration files are not supported.");
            }

            if (!string.Equals(
                configuration.SchemaVersion,
                ConfigurationFile.CurrentSchemaVersion,
                StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Unsupported configuration schema version " +
                    $"'{configuration.SchemaVersion}'. " +
                    $"Expected version " +
                    $"'{ConfigurationFile.CurrentSchemaVersion}'.");
            }

            if (configuration.ProjectInfo == null)
            {
                throw new InvalidDataException(
                    "Project information is missing.");
            }

            if (configuration.MachineConfiguration == null)
            {
                throw new InvalidDataException(
                    "Machine configuration data is missing.");
            }
        }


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
            ValidateFileStructure(configuration);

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


        public ConfigurationFile Read(string fileName)
        {
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException(
                    "Configuration file not found.",
                    fileName);
            }

            string json = File.ReadAllText(fileName);

            ConfigurationFile config;

            try
            {
                config = JsonConvert.DeserializeObject<ConfigurationFile>(json);
                if (config != null && config.ProjectInfo == null &&
                    config.SchemaVersion == ConfigurationFile.CurrentSchemaVersion &&
                    config.MachineConfiguration != null)
                {
                    var exported = JsonConvert.DeserializeObject<ConfigurationExportModel>(json);
                    DateTime generated;
                    if (exported != null &&
                        !string.IsNullOrWhiteSpace(exported.GenerationMode) &&
                        !string.IsNullOrWhiteSpace(exported.AssemblyNumber) &&
                        DateTime.TryParseExact(exported.GeneratedAtLocal, "yyyy-MM-dd HH:mm:ss",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out generated))
                    {
                        config.ProjectInfo = new ProjectInfo
                        {
                            Version = config.SchemaVersion,
                            SavedBy = exported.GeneratedBy,
                            SavedDate = generated.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                            SavedTime = generated.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                            WorkOrder = config.MachineConfiguration.WorkOrderNumber,
                            Machine = config.MachineConfiguration.Machine,
                            LastGeneratedAssembly = exported.AssemblyNumber
                        };
                    }
                }
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException(
                    "The configuration file contains invalid JSON " +
                    "or incompatible data.",
                    ex);
            }

            ValidateFileStructure(config);

            return config;
        }

        //Accept the loaded file and update the current file name and application state
        public void AcceptLoadedFile(string fileName)
        {
            CurrentFileName = fileName;
            ApplicationState.CurrentConfigurationFile = fileName;
            ApplicationState.IsDirty = false;

            LoggerService.Log(
                "ConfigurationFileService",
                "Loaded configuration from " + fileName);
        }

        //----------------------------------------------------
        // Load
        //----------------------------------------------------
        public ConfigurationFile Load(string fileName)
        {
            var config = Read(fileName);

            AcceptLoadedFile(fileName);

            return config;
        }


        //----------------------------------------------------
        // Update after Generate
        //----------------------------------------------------

        public void UpdateGeneratedAssembly(string assemblyPath)
        {
            if (!HasFile)
                return;

            var config = Read(CurrentFileName);

            config.ProjectInfo.LastGeneratedAssembly = assemblyPath;

            bool wasDirty = ApplicationState.IsDirty;

            try
            {
                Save(config, CurrentFileName);
            }
            finally
            {
                ApplicationState.IsDirty = wasDirty;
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