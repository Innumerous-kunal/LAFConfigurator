using LAFConfigurator.Models;
using LAFConfigurator.State;
using LAFConfigurator.Views;
using System.Collections.Generic;
using System.Linq;

namespace LAFConfigurator.Services
{
    public class ConfigurationMapper
    {
        public ConfigurationFile Export()
        {
            return new ConfigurationFile
            {
                ProjectInfo = new ProjectInfo
                {
                    ProjectName = "LAF Configurator",
                    Version = "1.0",
                    SavedBy = System.Environment.UserName,
                    SavedDate = System.DateTime.Now.ToString("yyyy-MM-dd"),
                    SavedTime = System.DateTime.Now.ToString("HH:mm:ss"),
                    WorkOrder = ApplicationState.CurrentConfiguration.WorkOrderNumber,
                    Machine = ApplicationState.CurrentConfiguration.Machine,
                    LastGeneratedAssembly = ""
                },

                MachineConfiguration = ApplicationState.CurrentConfiguration,

                Vials = PartPage.ViewModel.Vials
                    .Select(v => new VialSelectionModel
                    {
                        SrNo = v.SrNo,
                        SCNumber = v.SCNumber,
                        Category = v.Category,
                        Type = v.Type,
                        Size = v.Size,
                        PresentInWO = v.PresentInWO,
                        SampleTrial = v.SampleTrial,
                        BodyDia = v.BodyDia,
                        NeckDia = v.NeckDia,
                        ShoulderHeight = v.ShoulderHeight,
                        TotalHeight = v.TotalHeight,
                        Remarks = v.Remarks
                    })
                    .ToList()
            };
        }

        public void Import(ConfigurationFile file)
        {
            //----------------------------------------------------
            // Machine
            //----------------------------------------------------

            ApplicationState.CurrentConfiguration.CopyFrom(
                file.MachineConfiguration);

            //----------------------------------------------------
            // Vials
            //----------------------------------------------------

            PartPage.ViewModel.Vials.Clear();

            if (file.Vials != null)
            {
                foreach (var vial in file.Vials)
                {
                    PartPage.ViewModel.Vials.Add(vial);
                }
            }

            PartPage.ViewModel.RefreshSummary();
        }
    }
}