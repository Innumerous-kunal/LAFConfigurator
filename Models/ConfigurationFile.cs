namespace LAFConfigurator.Models
{
    public class ConfigurationFile
    {
        public const string CurrentSchemaVersion = "2.0";

        public string SchemaVersion { get; set; }

        [Newtonsoft.Json.JsonExtensionData]
        public System.Collections.Generic.IDictionary<string, Newtonsoft.Json.Linq.JToken> ExtraMetadata { get; set; }

        public ProjectInfo ProjectInfo { get; set; }

        public LafConfigurationData MachineConfiguration { get; set; }
    }
}
