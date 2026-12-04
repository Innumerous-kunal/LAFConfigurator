using LAFConfigurator.State;
using LAFConfigurator.ViewModels;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LAFConfigurator.Models
{
    public class VialSelectionModel : BaseViewModel
    {
        private string _scNumber;
        private string _category;
        private string _size;
        private string _type;
        private double? _bodyDia;
        private double? _neckDia;
        private double? _shoulderHeight;
        private string _remarks;

        public string SCNumber
        {
            get => _scNumber;
            set { _scNumber = value; OnPropertyChanged(); }
        }

        public string Category
        {
            get => _category;
            set { _category = value; OnPropertyChanged(); }
        }

        public string Size
        {
            get => _size;
            set { _size = value; OnPropertyChanged(); }
        }

        public string Type
        {
            get => _type;
            set { _type = value; OnPropertyChanged(); }
        }

        public double? BodyDia
        {
            get => _bodyDia;
            set
            {
                _bodyDia = value;
                OnPropertyChanged();
            }
        }

        public double? NeckDia
        {
            get => _neckDia;
            set
            {
                _neckDia = value;
                OnPropertyChanged();
            }
        }

        public double? ShoulderHeight
        {
            get => _shoulderHeight;
            set
            {
                _shoulderHeight = value;
                OnPropertyChanged();
            }
        }

        private int _srNo;

        public int SrNo
        {
            get => _srNo;
            set
            {
                _srNo = value;
                OnPropertyChanged();
            }
        }

        public string Remarks
        {
            get => _remarks;
            set { _remarks = value; OnPropertyChanged(); }
        }

        private bool _isStandard;

        // NOTE: nothing assigns this. Do not branch on it - use IsStandardVial below.
        public bool IsStandard
        {
            get => _isStandard;
            set
            {
                _isStandard = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Whether this row is a catalogue vial (dimensions came from vials.json and
        /// the row is locked) rather than one the operator typed in. Two things make a
        /// row non-standard: choosing the "Non Standard" category, or picking the
        /// "Custom" size - both unlock the row and clear the dimensions, see
        /// PartPageViewModel.ApplyStandardVialData. Derived rather than stored so it
        /// cannot fall out of step with what the grid is actually showing.
        /// </summary>
        public bool IsStandardVial =>
            !string.IsNullOrWhiteSpace(Size) &&
            !string.Equals(Size, "Custom", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Category, "Non Standard", StringComparison.OrdinalIgnoreCase);

        private bool _isEditable = true;

        public bool IsEditable
        {
            get => _isEditable;
            set
            {
                _isEditable = value;
                OnPropertyChanged();
            }
        }
        private bool _isLocked;

        public bool IsLocked
        {
            get => _isLocked;
            set
            {
                _isLocked = value;
                OnPropertyChanged();
            }
        }

        private double? _totalHeight;

        public double? TotalHeight
        {
            get => _totalHeight;
            set
            {
                _totalHeight = value;
                OnPropertyChanged();
            }
        }

        private string _presentInWO = "No";

        public string PresentInWO
        {
            get => _presentInWO;
            set
            {
                _presentInWO = value;
                OnPropertyChanged();
            }
        }

        private string _sampleTrial;

        public string SampleTrial
        {
            get => _sampleTrial;
            set
            {
                _sampleTrial = value;
                OnPropertyChanged();
            }
        }

        // NOTE: do NOT declare a PropertyChanged event here. BaseViewModel already
        // implements INotifyPropertyChanged; a second event of the same name HIDES
        // the base one. WPF binds through the interface (the base event), so if the
        // setters raise only the shadowing event the grid never refreshes - which is
        // why choosing a standard vial filled the model but showed nothing in the UI.
        private void OnPropertyChanged(
                [CallerMemberName] string propertyName = null)
        {
            // Loading a saved configuration must not mark it dirty.
            if (!LAFConfigurator.State.ApplicationState.IsLoadingConfiguration)
                LAFConfigurator.State.ApplicationState.IsDirty = true;

            RaisePropertyChanged(propertyName);
        }
    }
}