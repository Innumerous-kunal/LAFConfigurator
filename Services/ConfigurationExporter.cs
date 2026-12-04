using Newtonsoft.Json;
using LAFConfigurator.Models;
using System;
using System.Collections.Generic;
using System.IO;

namespace LAFConfigurator.Services
{
    public class ConfigurationExporter
    {
        /// <summary>
        /// Writes the machine + change-part configuration the operator chose - every UI field,
        /// the selected vials, the generation mode, and WHEN / WHO / which assembly number -
        /// as a JSON file directly inside <paramref name="targetFolder"/> (the run's output
        /// folder). Returns the file path. Numbers/part-codes are recorded as-is.
        /// </summary>
        public string Export(
            MachineConfiguration config,
            List<VialSelectionModel> vials,
            string targetFolder,
            string generationMode,
            string assemblyNumber,
            string generatedBy)
        {
            if (string.IsNullOrWhiteSpace(targetFolder))
                throw new ArgumentException("Configuration export: no target folder given.");

            Directory.CreateDirectory(targetFolder);

            DateTime now = DateTime.Now;

            var exportData = new ConfigurationExportModel
            {
                GeneratedAtLocal = now.ToString("yyyy-MM-dd HH:mm:ss"),
                GeneratedAtUtc = now.ToUniversalTime().ToString("o"),
                GeneratedBy = generatedBy,
                GenerationMode = generationMode,
                AssemblyNumber = assemblyNumber,

                WorkOrder = config.WorkOrderNumber,
                CustomerName = config.CustomerName,
                MachineRemarks = config.MachineRemarks,
                Machine = config.Machine,
                Model = config.Model,
                ProductionDirection = config.ProductionDirection,
                VialFeedMechanism = config.InfeedMechanism,
                TankCount = config.TankCount,
                TransportHeight = config.TransportHeight,
                CeilingHeight = config.CeilingHeight,
                ControlUnit = config.ControlUnit,

                ExhaustBlowerFilter = config.ExhaustBlowerFilter,
                ExhaustFilterMicron = config.ExhaustFilterMicron,
                ExhaustValveType = config.ExhaustValveType,

                ThirdWashCycle = config.ThirdWashCycle,

                UtilityValveMake = config.UtilityValveMake,

                FilterHousingMake = config.FilterHousingMake,

                Vials = vials
            };

            string json =
                JsonConvert.SerializeObject(
                    exportData,
                    Formatting.Indented);

            // Name it after the assembly number when there is one, else the work order,
            // else a stable default - so the file is easy to find and never overwrites a
            // different machine's export.
            string baseName =
                !string.IsNullOrWhiteSpace(assemblyNumber) ? assemblyNumber
                : !string.IsNullOrWhiteSpace(config.WorkOrderNumber) ? config.WorkOrderNumber
                : "configuration";

            string filePath = Path.Combine(targetFolder, baseName + ".json");

            File.WriteAllText(filePath, json);

            return filePath;
        }
    }
}