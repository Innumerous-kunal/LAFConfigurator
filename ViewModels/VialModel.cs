using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LAFConfigurator.Models
{
    public class VialModel : INotifyPropertyChanged
    {
        private bool _isSelected;
        private bool _isEnabled = true;
        private bool _isEditable = true;

        private string _type;
        private double _bodyDia;
        private double _neckDia;
        private double _mouthDia;
        private double _totalHeight;
        private double _shoulderHeight;
        private double _bodyThickness;
        private double _mass;

        public string Size { get; set; }

        public string Type
        {
            get => _type;
            set
            {
                _type = value;
                OnPropertyChanged();
            }
        }

        public double BodyDia
        {
            get => _bodyDia;
            set
            {
                _bodyDia = value;
                OnPropertyChanged();
            }
        }

        public double NeckDia
        {
            get => _neckDia;
            set
            {
                _neckDia = value;
                OnPropertyChanged();
            }
        }

        public double MouthDia
        {
            get => _mouthDia;
            set
            {
                _mouthDia = value;
                OnPropertyChanged();
            }
        }

        public double TotalHeight
        {
            get => _totalHeight;
            set
            {
                _totalHeight = value;
                OnPropertyChanged();
            }
        }

        public double ShoulderHeight
        {
            get => _shoulderHeight;
            set
            {
                _shoulderHeight = value;
                OnPropertyChanged();
            }
        }

        public double BodyThickness
        {
            get => _bodyThickness;
            set
            {
                _bodyThickness = value;
                OnPropertyChanged();
            }
        }

        public double Mass
        {
            get => _mass;
            set
            {
                _mass = value;
                OnPropertyChanged();
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                    return;

                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
            }
        }

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                _isEnabled = value;
                OnPropertyChanged();
            }
        }

        public bool IsEditable
        {
            get => _isEditable;
            set
            {
                _isEditable = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged(
            [CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(propertyName));
        }
    }
}

