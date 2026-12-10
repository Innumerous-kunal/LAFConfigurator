using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;


namespace LAFConfigurator.Models
{
    public class LafConfigurationData
    {
        // Work order information
        public string WorkOrderNumber { get; set; } = "";
        public string CustomerName { get; set; } = "";
        public string MachineRemarks { get; set; } = "";

        // Machine identification
        public string Machine { get; set; } = "Laminar Air Flow Cabinet";
        public string Model { get; set; } = "";

        // Working area dimensions
        public string WorkingWidth { get; set; } = "";
        public string WorkingWidthUnit { get; set; } = "in";

        public string WorkingDepth { get; set; } = "";
        public string WorkingDepthUnit { get; set; } = "in";

        public string WorkingHeight { get; set; } = "";
        public string WorkingHeightUnit { get; set; } = "in";

        public string WorkingSurfaceHeight { get; set; } = "";
        public string WorkingSurfaceHeightUnit { get; set; } = "in";

        // Filtration
        public string PreFilterSize { get; set; } = "";
        public string MainFilter { get; set; } = "";

        // Airflow and cleanliness
        public string AirCleanlinessClass { get; set; } = "";
        public string AirflowVelocity { get; set; } = "";

        public string AirflowVolume { get; set; } = "";
        public string AirflowVolumeUnit { get; set; } = "CFM";

        // Construction materials
        public string MainBodyMaterial { get; set; } = "Epoxy coated steel";
        public string WorktableMaterial { get; set; } = "";
        public string SideWallMaterial { get; set; } = "";
    }
}
