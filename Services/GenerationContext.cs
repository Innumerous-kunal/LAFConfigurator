using LAFConfigurator.Models;
using SolidWorks.Interop.sldworks;
using System.Collections.Generic;

namespace LAFConfigurator.Services
{
    public class GenerationContext
    {
        //----------------------------------------------------------
        // INPUT
        //----------------------------------------------------------

        public AppSettings Settings { get; set; }

        public MachineConfiguration Configuration { get; set; }

        public List<VialSelectionModel> Vials { get; set; }

        public GenerationType GenerationType { get; set; }

        public string CustomerFolder { get; set; }


        //----------------------------------------------------------
        // PDM
        //----------------------------------------------------------

        public string VaultName { get; set; }

        public string AssemblyNumber { get; set; }

        /// <summary>
        /// ///
        /// </summary>
        /// 
        public string TemplateAssemblyPath { get; set; } = string.Empty;

        public string InfeedAssemblyPath { get; set; }

        public Component2 InfeedAssembly { get; set; }

        //----------------------------------------------------------
        // MODULE ENGINE
        //----------------------------------------------------------

        public System.Collections.Generic.List<ModulePlan> ModulePlans { get; set; }

        /// <summary>
        /// STANDARD part code -> the number this run generated in its place (the ceiling-height
        /// blower variant). Recorded as the variants are built so the BOM can list the file that
        /// actually exists rather than the standard it was copied from. Empty on a run that
        /// generated no variants.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, string> GeneratedCodeSubstitutions { get; }
            = new System.Collections.Generic.Dictionary<string, string>(
                System.StringComparer.OrdinalIgnoreCase);

        //----------------------------------------------------------
        // MATE INFORMATION
        //----------------------------------------------------------

        public string ParentCoordinateSystem { get; set; }

        public string InfeedCoordinateSystem { get; set; }

        //----------------------------------------------------------
        // FILES
        //----------------------------------------------------------

        public string SourceAssemblyPath { get; set; }

        public string WorkingAssemblyPath { get; set; }

        public string OutputFolder { get; set; }

        //----------------------------------------------------------
        // SOLIDWORKS
        //----------------------------------------------------------

        public SldWorks SolidWorks { get; set; }

        public ModelDoc2 ActiveModel { get; set; }

        public AssemblyDoc ActiveAssembly { get; set; }

        //----------------------------------------------------------
        // RESULT
        //----------------------------------------------------------

        public GenerationResult Result { get; } =
            new GenerationResult();
    }
}