using LAFConfigurator.Models;
using LAFConfigurator.State;
using System;

namespace LAFConfigurator.Services
{
    public class ConfigurationMapper
    {

        public static LafConfigurationData ToData(
            MachineConfiguration source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));

            return new LafConfigurationData
            {
                // Work order information
                WorkOrderNumber = source.WorkOrderNumber,
                CustomerName = source.CustomerName,
                MachineRemarks = source.MachineRemarks,

                // Machine identification
                Machine = source.Machine,
                Model = source.Model,

                // Working area dimensions
                WorkingWidth = source.WorkingWidth,
                WorkingWidthUnit = source.WorkingWidthUnit,

                WorkingDepth = source.WorkingDepth,
                WorkingDepthUnit = source.WorkingDepthUnit,

                WorkingHeight = source.WorkingHeight,
                WorkingHeightUnit = source.WorkingHeightUnit,

                WorkingSurfaceHeight = source.WorkingSurfaceHeight,
                WorkingSurfaceHeightUnit = source.WorkingSurfaceHeightUnit,

                // Filtration
                PreFilterSize = source.PreFilterSize,
                MainFilter = source.MainFilter,

                // Airflow and cleanliness
                AirCleanlinessClass = source.AirCleanlinessClass,
                AirflowVelocity = source.AirflowVelocity,

                AirflowVolume = source.AirflowVolume,
                AirflowVolumeUnit = source.AirflowVolumeUnit,

                // Construction materials
                MainBodyMaterial = source.MainBodyMaterial,
                WorktableMaterial = source.WorktableMaterial,
                SideWallMaterial = source.SideWallMaterial
            };
        }


        public static void ApplyData(
            LafConfigurationData source,
            MachineConfiguration target)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));

            if (target == null)
                throw new ArgumentNullException(nameof(target));

            // Work order information
            target.WorkOrderNumber = source.WorkOrderNumber;
            target.CustomerName = source.CustomerName;
            target.MachineRemarks = source.MachineRemarks;

            // Machine identification
            target.Machine = source.Machine;
            target.Model = source.Model;

            // Working area dimensions
            target.WorkingWidth = source.WorkingWidth;
            target.WorkingWidthUnit = source.WorkingWidthUnit;

            target.WorkingDepth = source.WorkingDepth;
            target.WorkingDepthUnit = source.WorkingDepthUnit;

            target.WorkingHeight = source.WorkingHeight;
            target.WorkingHeightUnit = source.WorkingHeightUnit;

            target.WorkingSurfaceHeight = source.WorkingSurfaceHeight;
            target.WorkingSurfaceHeightUnit = source.WorkingSurfaceHeightUnit;

            // Filtration
            target.PreFilterSize = source.PreFilterSize;
            target.MainFilter = source.MainFilter;

            // Airflow and cleanliness
            target.AirCleanlinessClass = source.AirCleanlinessClass;
            target.AirflowVelocity = source.AirflowVelocity;

            target.AirflowVolume = source.AirflowVolume;
            target.AirflowVolumeUnit = source.AirflowVolumeUnit;

            // Construction materials
            target.MainBodyMaterial = source.MainBodyMaterial;
            target.WorktableMaterial = source.WorktableMaterial;
            target.SideWallMaterial = source.SideWallMaterial;
        }



        public ConfigurationFile Export( string lastGeneratedAssembly = "")
        {
            var configuration = ApplicationState.CurrentConfiguration;
            var now = DateTime.Now;

            return new ConfigurationFile
            {
                SchemaVersion = ConfigurationFile.CurrentSchemaVersion,

                ProjectInfo = new ProjectInfo
                {
                    ProjectName = "LAF Configurator",
                    Version = ConfigurationFile.CurrentSchemaVersion,
                    SavedBy = Environment.UserName,
                    SavedDate = now.ToString("yyyy-MM-dd"),
                    SavedTime = now.ToString("HH:mm:ss"),
                    WorkOrder = configuration.WorkOrderNumber,
                    Machine = configuration.Machine,
                    LastGeneratedAssembly = lastGeneratedAssembly ?? string.Empty
                },

                MachineConfiguration = ToData(configuration)
            };
        }



        public void Import(ConfigurationFile file)
        {
            if (file == null)
                throw new ArgumentNullException(nameof(file));

            if (file.MachineConfiguration == null)
                throw new ArgumentException(
                    "Configuration data is missing.",
                    nameof(file));

            ApplyData(
                file.MachineConfiguration,
                ApplicationState.CurrentConfiguration);
        }

    }
}