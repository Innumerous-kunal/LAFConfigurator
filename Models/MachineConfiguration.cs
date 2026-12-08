using LAFConfigurator.ViewModels;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace LAFConfigurator.Models
{
    public class MachineConfiguration : BaseViewModel
    {
        private string _workOrderNumber;
        public string WorkOrderNumber
        {
            get => _workOrderNumber;
            set => SetField(ref _workOrderNumber, value);
        }

        private string _customerName;
        public string CustomerName
        {
            get => _customerName;
            set => SetField(ref _customerName, value);
        }

        private string _machineRemarks;
        public string MachineRemarks
        {
            get => _machineRemarks;
            set => SetField(ref _machineRemarks, value);
        }

        private string _model = "VLAF";
        public string Model { get; set; } = "";
       // {
         //   get => _model;
           // set
            //{
              //  if (SetField(ref _model, value))
                //{
                  //  RaisePropertyChanged(nameof(ChoiceModel0));
                    //RaisePropertyChanged(nameof(ChoiceModel1));
                    //RaisePropertyChanged(nameof(ChoiceModel2));
                    //RaisePropertyChanged(nameof(ChoiceModel3));
                //}
            //}
        //}

        private string _productionDirection;
        public string ProductionDirection
        {
            get => _productionDirection;
            set => SetField(ref _productionDirection, value);
        }

        private string _infeedMechanism;
        public string InfeedMechanism
        {
            get => _infeedMechanism;
            set => SetField(ref _infeedMechanism, value);
        }

        private int _tankCount;
        public int TankCount
        {
            get => _tankCount;
            set => SetField(ref _tankCount, value);
        }

        private string _filterType;
        public string FilterType
        {
            get => _filterType;
            set => SetField(ref _filterType, value);
        }

        private string _transportHeight;

        public string TransportHeight
        {
            get => _transportHeight;
            set
            {
                if (SetField(ref _transportHeight, value))
                {
                    RaisePropertyChanged(nameof(IsStandardTransportHeight));
                    RaisePropertyChanged(nameof(IsCustomTransportHeight));
                }
            }
        }

        private string _ceilingHeight;
        public string CeilingHeight
        {
            get => _ceilingHeight;
            set => SetField(ref _ceilingHeight, value);
        }

        private string _controlUnit;
        public string ControlUnit
        {
            get => _controlUnit;
            set => SetField(ref _controlUnit, value);
        }

        private bool? _exhaustBlowerFilter;

        public bool? ExhaustBlowerFilter
        {
            get => _exhaustBlowerFilter;
            set => SetField(ref _exhaustBlowerFilter, value);
        }

        private string _exhaustFilterMicron;
        public string ExhaustFilterMicron
        {
            get => _exhaustFilterMicron;
            set => SetField(ref _exhaustFilterMicron, value);
        }

        private string _exhaustValveType;
        public string ExhaustValveType
        {
            get => _exhaustValveType;
            set => SetField(ref _exhaustValveType, value);
        }

        private string _thirdWashCycle;
        public string ThirdWashCycle
        {
            get => _thirdWashCycle;
            set => SetField(ref _thirdWashCycle, value);
        }

        private string _rwFilter;
        public string RWFilter
        {
            get => _rwFilter;
            set => SetField(ref _rwFilter, value);
        }

        private string _pwFilter;
        public string PWFilter
        {
            get => _pwFilter;
            set => SetField(ref _pwFilter, value);
        }

        private string _wfiFilter;
        public string WFIFilter
        {
            get => _wfiFilter;
            set => SetField(ref _wfiFilter, value);
        }

        private string _compressedAirFilter;
        public string CompressedAirFilter
        {
            get => _compressedAirFilter;
            set => SetField(ref _compressedAirFilter, value);
        }

        private string _utilityValveMake;
        public string UtilityValveMake
        {
            get => _utilityValveMake;
            set => SetField(ref _utilityValveMake, value);
        }

        private string _filterHousingMake;
        public string FilterHousingMake
        {
            get => _filterHousingMake;
            set => SetField(ref _filterHousingMake, value);
        }

        public bool IsStandardTransportHeight
        {
            get => TransportHeight == "920";

            set
            {
                if (!value)
                    return;

                TransportHeight = "920";

                RaisePropertyChanged(nameof(IsCustomTransportHeight));
            }
        }

        public bool IsCustomTransportHeight
        {
            get => TransportHeight != "920";

            set
            {
                if (!value)
                    return;

                if (TransportHeight == "920")
                    TransportHeight = "";

                RaisePropertyChanged(nameof(IsStandardTransportHeight));
            }
        }

                private string _machine = "Laminar Air Flow Cabinet";
        public string Machine
        {
            get => _machine;
            set
            {
                if (SetField(ref _machine, value))
                {
                    RaisePropertyChanged(nameof(ChoiceMachine0));
                    RaisePropertyChanged(nameof(ChoiceMachine1));
                }
            }
        }

        /// <summary>
        /// Vial sizes selected on the parts page, as shown there (e.g. "2 ml",
        /// "250 ml"). Filled in just before generation so the module rules in
        /// configurator.json can branch on the vial selection (jacking assembly,
        /// turntable guides, grippers). Not part of the machine form itself.
        /// </summary>
        public List<string> VialSizes { get; set; } = new List<string>();

        /// <summary>
        /// The vial rows themselves, as selected on the parts page. VialSizes carries
        /// only the size text, which is enough for the rules that branch on "is there
        /// a 250 ml" or "what is the largest". The starwheel change parts need more:
        /// whether each vial is standard (pick the ready-made part for that size) or
        /// non-standard (build one from the skeleton), and for the non-standard case
        /// the four dimensions to write into it. Filled alongside VialSizes.
        /// </summary>
        public List<VialSelectionModel> SelectedVials { get; set; } = new List<VialSelectionModel>();

        private string _workingWidth = "";
        public string WorkingWidth
        {
            get => _workingWidth;
            set
            {
                SetField(ref _workingWidth, value);
            }
        }

        private string _workingDepth = "";
        public string WorkingDepth
        {
            get => _workingDepth;
            set
            {
                SetField(ref _workingDepth, value);
            }
        }

        private string _workingHeight = "";
        public string WorkingHeight
        {
            get => _workingHeight;
            set
            {
                SetField(ref _workingHeight, value);
            }
        }

        private string _workingSurfaceHeight = "";
        public string WorkingSurfaceHeight
        {
            get => _workingSurfaceHeight;
            set
            {
                SetField(ref _workingSurfaceHeight, value);
            }
        }

        private string _preFilterSize = "";
        public string PreFilterSize
        {
            get => _preFilterSize;
            set
            {
                if (SetField(ref _preFilterSize, value))
                {
                    RaisePropertyChanged(nameof(ChoicePreFilterSize0));
                    RaisePropertyChanged(nameof(ChoicePreFilterSize1));
                    RaisePropertyChanged(nameof(ChoicePreFilterSize2));
                }
            }
        }

        private string _mainFilter = "";
        public string MainFilter
        {
            get => _mainFilter;
            set
            {
                if (SetField(ref _mainFilter, value))
                {
                    RaisePropertyChanged(nameof(ChoiceMainFilter0));
                }
            }
        }

        private string _airCleanlinessClass = "";
        public string AirCleanlinessClass
        {
            get => _airCleanlinessClass;
            set
            {
                SetField(ref _airCleanlinessClass, value);
            }
        }

        private string _airflowVelocity = "";
        public string AirflowVelocity
        {
            get => _airflowVelocity;
            set
            {
                if (SetField(ref _airflowVelocity, value))
                {
                    RaisePropertyChanged(nameof(ChoiceAirflowVelocity0));
                    RaisePropertyChanged(nameof(ChoiceAirflowVelocity1));
                    RaisePropertyChanged(nameof(ChoiceAirflowVelocity2));
                }
            }
        }

        private string _airflowVolume = "";
        public string AirflowVolume
        {
            get => _airflowVolume;
            set
            {
                SetField(ref _airflowVolume, value);
            }
        }

        private string _mainBodyMaterial = "Epoxy coated steel";
        public string MainBodyMaterial
        {
            get => _mainBodyMaterial;
            set
            {
                if (SetField(ref _mainBodyMaterial, value))
                {
                    RaisePropertyChanged(nameof(ChoiceMainBodyMaterial0));
                    RaisePropertyChanged(nameof(ChoiceMainBodyMaterial1));
                }
            }
        }

        private string _worktableMaterial = "";
        public string WorktableMaterial
        {
            get => _worktableMaterial;
            set
            {
                if (SetField(ref _worktableMaterial, value))
                {
                    RaisePropertyChanged(nameof(ChoiceWorktableMaterial0));
                    RaisePropertyChanged(nameof(ChoiceWorktableMaterial1));
                }
            }
        }

        private string _sideWallMaterial = "";
        public string SideWallMaterial
        {
            get => _sideWallMaterial;
            set
            {
                if (SetField(ref _sideWallMaterial, value))
                {
                    RaisePropertyChanged(nameof(ChoiceSideWallMaterial0));
                    RaisePropertyChanged(nameof(ChoiceSideWallMaterial1));
                }
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceMachine0
        {
            get => Machine == "Laminar Air Flow Cabinet";
            set
            {
                if (value)
                    Machine = "Laminar Air Flow Cabinet";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceMachine1
        {
            get => Machine == "Bio Safety Cabinet";
            set
            {
                if (value)
                    Machine = "Bio Safety Cabinet";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceModel0
        {
            get => Model == "VLAF";
            set
            {
                if (value)
                    Model = "VLAF";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceModel1
        {
            get => Model == "HLAF";
            set
            {
                if (value)
                    Model = "HLAF";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceModel2
        {
            get => Model == "CLAF";
            set
            {
                if (value)
                    Model = "CLAF";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceModel3
        {
            get => Model == "MLAF";
            set
            {
                if (value)
                    Model = "MLAF";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoicePreFilterSize0
        {
            get => PreFilterSize == ">1 µm";
            set
            {
                if (value)
                    PreFilterSize = ">1 µm";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoicePreFilterSize1
        {
            get => PreFilterSize == ">3 µm";
            set
            {
                if (value)
                    PreFilterSize = ">3 µm";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoicePreFilterSize2
        {
            get => PreFilterSize == ">5 µm";
            set
            {
                if (value)
                    PreFilterSize = ">5 µm";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceMainFilter0
        {
            get => MainFilter == "HEPA";
            set
            {
                if (value)
                    MainFilter = "HEPA";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceAirflowVelocity0
        {
            get => AirflowVelocity == "60";
            set
            {
                if (value)
                    AirflowVelocity = "60";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceAirflowVelocity1
        {
            get => AirflowVelocity == "90";
            set
            {
                if (value)
                    AirflowVelocity = "90";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceAirflowVelocity2
        {
            get => AirflowVelocity == "100";
            set
            {
                if (value)
                    AirflowVelocity = "100";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceMainBodyMaterial0
        {
            get => MainBodyMaterial == "Epoxy coated steel";
            set
            {
                if (value)
                    MainBodyMaterial = "Epoxy coated steel";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceMainBodyMaterial1
        {
            get => MainBodyMaterial == "SS 316L";
            set
            {
                if (value)
                    MainBodyMaterial = "SS 316L";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceWorktableMaterial0
        {
            get => WorktableMaterial == "SS 304";
            set
            {
                if (value)
                    WorktableMaterial = "SS 304";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceWorktableMaterial1
        {
            get => WorktableMaterial == "Tempered Glass";
            set
            {
                if (value)
                    WorktableMaterial = "Tempered Glass";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceSideWallMaterial0
        {
            get => SideWallMaterial == "SS 304";
            set
            {
                if (value)
                    SideWallMaterial = "SS 304";
            }
        }

        [Newtonsoft.Json.JsonIgnore]
        public bool ChoiceSideWallMaterial1
        {
            get => SideWallMaterial == "Tempered Glass";
            set
            {
                if (value)
                    SideWallMaterial = "Tempered Glass";
            }
        }

        public void Reset()
        {
            Machine = "Laminar Air Flow Cabinet";
            WorkingWidth = "";
            WorkingDepth = "";
            WorkingHeight = "";
            WorkingSurfaceHeight = "";
            PreFilterSize = "";
            MainFilter = "";
            AirCleanlinessClass = "";
            AirflowVelocity = "";
            AirflowVolume = "";
            MainBodyMaterial = "Epoxy coated steel";
            WorktableMaterial = "SS 304";
            SideWallMaterial = "SS 304";
            WorkOrderNumber = "";
            CustomerName = "";
            MachineRemarks = "";
            Model = "VLAF";
            ProductionDirection = "";
            InfeedMechanism = "";
            TankCount = 0;

            TransportHeight = "";
            CeilingHeight = "";

            ControlUnit = "";

            ExhaustBlowerFilter = null;
            ExhaustValveType = "";

            ThirdWashCycle = "";
            RWFilter = "";
            PWFilter = "";
            WFIFilter = "";
            CompressedAirFilter = "";

            UtilityValveMake = "";
            FilterHousingMake = "";
        }

        public void CopyFrom(MachineConfiguration source)
        {
            if (source == null)
                return;

            Machine = source.Machine;
            WorkingWidth = source.WorkingWidth;
            WorkingDepth = source.WorkingDepth;
            WorkingHeight = source.WorkingHeight;
            WorkingSurfaceHeight = source.WorkingSurfaceHeight;
            PreFilterSize = source.PreFilterSize;
            MainFilter = source.MainFilter;
            AirCleanlinessClass = source.AirCleanlinessClass;
            AirflowVelocity = source.AirflowVelocity;
            AirflowVolume = source.AirflowVolume;
            MainBodyMaterial = source.MainBodyMaterial;
            WorktableMaterial = source.WorktableMaterial;
            SideWallMaterial = source.SideWallMaterial;
            WorkOrderNumber = source.WorkOrderNumber;
            CustomerName = source.CustomerName;
            MachineRemarks = source.MachineRemarks;
            Model = source.Model;
            ProductionDirection = source.ProductionDirection;
            InfeedMechanism = source.InfeedMechanism;
            TankCount = source.TankCount;

            FilterType = source.FilterType;

            TransportHeight = source.TransportHeight;
            CeilingHeight = source.CeilingHeight;

            ControlUnit = source.ControlUnit;

            ExhaustBlowerFilter = source.ExhaustBlowerFilter;
            ExhaustValveType = source.ExhaustValveType;

            ThirdWashCycle = source.ThirdWashCycle;

            RWFilter = source.RWFilter;
            PWFilter = source.PWFilter;
            WFIFilter = source.WFIFilter;
            CompressedAirFilter = source.CompressedAirFilter;

            UtilityValveMake = source.UtilityValveMake;
            FilterHousingMake = source.FilterHousingMake;
        }

    }
}
