using System.Collections.Generic;

namespace LAFConfigurator.Models
{
    public class ConfigurationFile
    {
        public ProjectInfo ProjectInfo { get; set; }

        public MachineConfiguration MachineConfiguration { get; set; }

        public List<VialSelectionModel> Vials { get; set; }
    }
}