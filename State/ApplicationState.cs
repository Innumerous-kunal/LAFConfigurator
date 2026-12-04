using System.Collections.ObjectModel;
using LAFConfigurator.Models;

namespace LAFConfigurator.State
{
    public static class ApplicationState
    {
        public static MachineConfiguration CurrentConfiguration
        {
            get;
            set;
        } = new MachineConfiguration();

        public static ObservableCollection<string> ProcessLog
        {
            get;
        } = new ObservableCollection<string>();

        public static string SelectedFolder
        {
            get;
            set;
        } = string.Empty;

        public static string UserName
        {
            get;
            set;
        } = string.Empty;

        public static string CurrentConfigurationFile
        {
            get;
            set;
        } = string.Empty;

        public static bool IsDirty
        {
            get;
            set;
        }

        public static bool IsLoadingConfiguration
        {
            get;
            set;
        }

        public static void Reset()
        {
            CurrentConfiguration.Reset();

            ProcessLog.Clear();

            SelectedFolder = string.Empty;

            CurrentConfigurationFile = string.Empty;

            UserName = string.Empty;

            IsDirty = false;

            IsLoadingConfiguration = false;
        }
    }
}