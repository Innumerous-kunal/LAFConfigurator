using System.ComponentModel;
using System.Runtime.CompilerServices;
using LAFConfigurator.State;

namespace LAFConfigurator.ViewModels
{
    public class BaseViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void RaisePropertyChanged(
            [CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetField<T>(
            ref T field,
            T value,
            [CallerMemberName] string propertyName = null)
        {
            if (Equals(field, value))
                return false;

            field = value;

            if (!ApplicationState.IsLoadingConfiguration)
            {
                ApplicationState.IsDirty = true;
            }

            RaisePropertyChanged(propertyName);

            return true;
        }
    }
}