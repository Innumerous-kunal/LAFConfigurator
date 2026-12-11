
using Newtonsoft.Json;
using LAFConfigurator.Models;
using System;
using System.Globalization;
using System.IO;

namespace LAFConfigurator.Services
{
    public class ConfigurationExporter
    {
        /// <summary>
        /// Exports the complete LAF configuration and generation
        /// metadata as a versioned JSON file.
        /// Returns the path of the exported file.
        /// </summary>
        public string Export(
            MachineConfiguration config,
            string targetFolder,
            string generationMode,
            string assemblyNumber,
            string generatedBy)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            if (string.IsNullOrWhiteSpace(targetFolder))
                throw new ArgumentException(
                    "Configuration export: no target folder given.",
                    nameof(targetFolder));

            DateTime now = DateTime.Now;

            var exportData = new ConfigurationExportModel
            {
                SchemaVersion =
                    ConfigurationExportModel.CurrentSchemaVersion,

                GeneratedAtLocal = now.ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture),

                GeneratedAtUtc = now.ToUniversalTime().ToString(
                    "o",
                    CultureInfo.InvariantCulture),

                GeneratedBy = generatedBy,
                GenerationMode = generationMode,
                AssemblyNumber = assemblyNumber,

                ProjectInfo = new ProjectInfo
                {
                    Version = ConfigurationFile.CurrentSchemaVersion,
                    SavedBy = generatedBy,
                    SavedDate = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    SavedTime = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                    WorkOrder = config.WorkOrderNumber,
                    Machine = config.Machine,
                    LastGeneratedAssembly = assemblyNumber
                },

                MachineConfiguration =
                    ConfigurationMapper.ToData(config)
            };

            string json = JsonConvert.SerializeObject(
                exportData,
                Formatting.Indented);

            // Prefer the generated assembly number.
            // Fall back to the work order or a default name.
            string baseName =
                !string.IsNullOrWhiteSpace(assemblyNumber)
                    ? assemblyNumber
                    : !string.IsNullOrWhiteSpace(config.WorkOrderNumber)
                        ? config.WorkOrderNumber
                        : "configuration";

            if (baseName.IndexOfAny(
                Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException(
                    "Configuration export: invalid file name.");
            }

            Directory.CreateDirectory(targetFolder);

            string filePath = Path.Combine(
                targetFolder,
                baseName + ".json");

            // Never overwrite an existing configuration export.
            using (var stream = new FileStream(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
            }

            return filePath;
        }
    }
}
