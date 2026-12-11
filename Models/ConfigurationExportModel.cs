
namespace LAFConfigurator.Models
{
    public class ConfigurationExportModel
    {
        public const string CurrentSchemaVersion = "2.0";

        public string SchemaVersion { get; set; }

        public string GeneratedAtLocal { get; set; }

        public string GeneratedAtUtc { get; set; }

        public string GeneratedBy { get; set; }

        public string GenerationMode { get; set; }

        public string AssemblyNumber { get; set; }

        public ProjectInfo ProjectInfo { get; set; }

        public LafConfigurationData MachineConfiguration { get; set; }
    }
}
