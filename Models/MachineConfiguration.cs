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

        private string _model;
        public string Model
        {
            get => _model;
            set => SetField(ref _model, value);
        }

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

        public string Machine => "NKRVW";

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

        public void Reset()
        {
            WorkOrderNumber = "";
            CustomerName = "";
            MachineRemarks = "";
            Model = "";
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