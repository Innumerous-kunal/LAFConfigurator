using LAFConfigurator.Services;
using LAFConfigurator.ViewModels;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LAFConfigurator.Views
{
    /// <summary>
    /// Interaction logic for ConfigPage.xaml
    /// </summary>
    public partial class ConfigPage : Page
    {
        private ConfigViewModel _vm;

        private static ConfigViewModel _sharedVm;

        public ConfigPage()
        {
            InitializeComponent();

            if (_sharedVm == null)
                _sharedVm = new ConfigViewModel();

            _vm = _sharedVm;
            DataContext = _vm;

            Loaded += ConfigPage_Loaded;

        }


        private void ConfigPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (State.ApplicationState.IsLoadingConfiguration)
                return;

            if (!string.IsNullOrWhiteSpace(
                State.ApplicationState.CurrentConfigurationFile))
                return;

            if (State.ApplicationState.IsDirty)
                return;

            if (string.IsNullOrWhiteSpace(
                _vm.Configuration.WorkOrderNumber))
            {
                ResetForm();
            }
        }


        #region Reset

        public void ResetForm()
        {
            _vm.SuppressPreview = true;
            try
            {
                _vm.Configuration.Reset();
                _vm.ProcessLog.Clear();
                _vm.RefreshAllBindings();
            }
            finally
            {
                _vm.SuppressPreview = false;
                _vm.ClearPreview();
            }
        }

        /// <summary>
        /// Resets the form and tells the operator. Called from the Reset button in the tab strip
        /// (MainWindow), which replaced the in-page button.
        /// </summary>
        public void ResetFormWithPrompt()
        {
            ResetForm();

            MessageBox.Show(
                "Configuration has been reset.",
                "Reset",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        #endregion

        #region Back Button

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            var window = Window.GetWindow(this);

            if (window != null)
            {
                var tab = window.FindName("MainTabControl") as TabControl;

                if (tab != null && tab.SelectedIndex > 0)
                {
                    tab.SelectedIndex--;
                }
            }
        }

        #endregion
        /// <summary>
        /// Call before writing a loaded configuration onto the form. Applying it sets fields such
        /// as CeilingHeight, whose bindings drive the preview photo - and a load is not a
        /// selection. LoadConfigurationToUI lifts the block again and blanks the preview.
        /// </summary>
        public void BeginConfigurationLoad()
        {
            if (_vm != null)
                _vm.SuppressPreview = true;
        }

        public void LoadConfigurationToUI()
        {
            try
            {
                _vm.RefreshAllBindings();
            }
            finally
            {
                _vm.SuppressPreview = false;
                _vm.ClearPreview();
            }
        }

        private void EngineeringUnit_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_vm == null || State.ApplicationState.IsLoadingConfiguration || !IsLoaded ||
                e.RemovedItems.Count != 1 || e.AddedItems.Count != 1)
                return;
            var combo = sender as ComboBox;
            var oldItem = e.RemovedItems[0] as ComboBoxItem;
            var newItem = e.AddedItems[0] as ComboBoxItem;
            if (combo == null || oldItem == null || newItem == null) return;
            var property = _vm.Configuration.GetType().GetProperty(combo.Tag as string ?? "");
            if (property == null) return;
            string value = property.GetValue(_vm.Configuration) as string;
            string oldUnit = oldItem.Content as string;
            string newUnit = newItem.Content as string;
            double normalized;
            string converted;
            if (combo.Tag as string == "AirflowVolume")
            {
                if (!ConfigurationValidator.TryAirflowCfm(value, oldUnit, out normalized)) return;
                double factor = newUnit == "L/s" ? 0.4719474432 :
                    newUnit == "m3/h" ? 1.69901079552 :
                    newUnit == "m3/min" ? 0.028316846592 : 1;
                converted = (normalized * factor).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                if (!ConfigurationValidator.TryDimensionMm(value, oldUnit, out normalized)) return;
                int inches = (int)System.Math.Round(normalized / 25.4, System.MidpointRounding.AwayFromZero);
                converted = newUnit == "ft+in" ? (inches / 12) + "+" + (inches % 12) :
                    (newUnit == "mm" ? System.Math.Round(normalized, System.MidpointRounding.AwayFromZero) : inches)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            property.SetValue(_vm.Configuration, converted);
        }

        #region Numeric Validation

        // Ceiling height is a direct text binding (not a VM setter), so drive its preview photo
        // (P15/P16, and P19/P20 with pre-filter) from the text change.
        private void CeilingHeight_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _vm?.UpdateCeilingPreview();
        }

        private void Numeric_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !IsTextNumeric(e.Text);
        }

        private void Numeric_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(DataFormats.Text))
            {
                string text = e.DataObject.GetData(DataFormats.Text) as string;

                if (!IsTextNumeric(text))
                {
                    e.CancelCommand();
                }
            }
            else
            {
                e.CancelCommand();
            }
        }

        private bool IsTextNumeric(string text)
        {
            return Regex.IsMatch(text ?? string.Empty, "^[0-9]*$");
        }

        #endregion

        #region Save

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // Save the current LAF specification using the versioned JSON format.
            // MainWindow handles configuration persistence.
            // Fall back to the view model command if MainWindow is unavailable.
            var main = Window.GetWindow(this) as LAFConfigurator.MainWindow;
            if (main != null)
                main.SaveProgress();
            else
                _vm?.SaveCommand?.Execute(null);
        }

        #endregion

    }
}
