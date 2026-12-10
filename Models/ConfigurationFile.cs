namespace LAFConfigurator.Models
{
    public class ConfigurationFile
    {
        public const string CurrentSchemaVersion = "2.0";

        public string SchemaVersion { get; set; }

        public ProjectInfo ProjectInfo { get; set; }

        public LafConfigurationData MachineConfiguration { get; set; }
    }
}
