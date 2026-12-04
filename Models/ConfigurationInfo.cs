using System;

namespace LAFConfigurator.Models
{
    public class ConfigurationInfo
    {
        public string Version { get; set; }

        public string SavedBy { get; set; }

        public DateTime SavedOn { get; set; }

        public string MachineName { get; set; }

        public string Remarks { get; set; }
    }
}