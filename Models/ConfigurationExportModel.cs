using System.Collections.Generic;

namespace LAFConfigurator.Models
{
    public class ConfigurationExportModel
    {
        // When this machine was generated, who by, what was asked for, and the number it got.
        public string GeneratedAtLocal { get; set; }   // yyyy-MM-dd HH:mm:ss (local)

        public string GeneratedAtUtc { get; set; }      // round-trip ISO 8601 (UTC)

        public string GeneratedBy { get; set; }         // Windows / PDM user

        public string GenerationMode { get; set; }      // OnlyMachine / OnlyChangeParts / MachineWithChangeParts

        public string AssemblyNumber { get; set; }      // the number the generated machine got

        public string WorkOrder { get; set; }

        public string CustomerName { get; set; }

        public string MachineRemarks { get; set; }

        public string Machine { get; set; }

        public string Model { get; set; }

        public string ProductionDirection { get; set; }

        public string VialFeedMechanism { get; set; }

        public int TankCount { get; set; }

        public string TransportHeight { get; set; }

        public string CeilingHeight { get; set; }

        public string ControlUnit { get; set; }

        public bool? ExhaustBlowerFilter { get; set; }

        public string ExhaustFilterMicron { get; set; }

        public string ExhaustValveType { get; set; }

        public string FirstWashCycle { get; set; }

        public string SecondWashCycle { get; set; }

        public string ThirdWashCycle { get; set; }

        public string UtilityValveMake { get; set; }

        public string FilterHousingMake { get; set; }

        public List<VialSelectionModel> Vials { get; set; }
    }
}