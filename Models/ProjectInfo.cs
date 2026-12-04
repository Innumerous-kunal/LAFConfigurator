using System;

namespace LAFConfigurator.Models
{
    public class ProjectInfo
    {
        public string ProjectName { get; set; }

        public string Version { get; set; }

        public string SavedBy { get; set; }

        public string SavedDate { get; set; }

        public string SavedTime { get; set; }

        public string WorkOrder { get; set; }

        public string Machine { get; set; }

        public string LastGeneratedAssembly { get; set; }
    }
}