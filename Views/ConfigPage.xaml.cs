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

        private readonly ConfigurationValidator _validator = new ConfigurationValidator();

        public ConfigPage()
        {
            InitializeComponent();

            if (_sharedVm == null)
                _sharedVm = new ConfigViewModel();

            _vm = _sharedVm;
            DataContext = _vm;

            Loaded += ConfigPage_Loaded;

            Rb120.Checked += Model_Checked;
            Rb250.Checked += Model_Checked;
            Rb400.Checked += Model_Checked;

            RbHeightStandard.Checked += Height_Checked;
            RbHeightCustom.Checked += Height_Checked;

            // Direction drives infeed availability (Conveyor is not offered for RH to LH),
            // so re-evaluate the infeed radios whenever the direction changes.
            RbLH.Checked += Direction_Checked;
            RbRH.Checked += Direction_Checked;
        }

        private void Direction_Checked(object sender, RoutedEventArgs e)
        {
            UpdateModelDependentControls();
        }

        private void ConfigPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_vm.Configuration.WorkOrderNumber))
            {
                ResetForm();
            }
        }

        #region Reset

        public void ResetForm()
        {
            // Nothing is selected after a reset, so the Preview Window must show no image. The
            // field writes below would otherwise drive it (ceiling height in particular).
            if (_vm != null)
                _vm.SuppressPreview = true;

            try
            {
                // Work Order
                _vm.Configuration.WorkOrderNumber = string.Empty;
                _vm.Configuration.CustomerName = string.Empty;
                _vm.Configuration.MachineRemarks = string.Empty;
                _vm.Configuration.CeilingHeight = string.Empty;
                _vm.Configuration.Model = "";

                // Production Direction
                _vm.Configuration.ProductionDirection = "";

                // Infeed
                _vm.Configuration.InfeedMechanism = "";

                // Tanks
                _vm.Configuration.TankCount = 0;

                // Transport Height - default to Standard
                RbHeightStandard.IsChecked = false;
                RbHeightCustom.IsChecked = false;

                _vm.Configuration.TransportHeight = "";

                TbTransportHeight.Clear();
                TbTransportHeight.IsEnabled = false;

                // Machine Control Unit
                _vm.Configuration.ControlUnit = "";

                _vm.Configuration.ExhaustBlowerFilter = null;

                RbTank3.IsChecked = false;

                _vm.Configuration.ExhaustValveType = "";

                _vm.Configuration.ThirdWashCycle = null;
                _vm.Configuration.RWFilter = null;
                _vm.Configuration.PWFilter = null;
                _vm.Configuration.WFIFilter = null;
                _vm.Configuration.CompressedAirFilter = null;

                _vm.Configuration.UtilityValveMake = "";
                _vm.Configuration.FilterHousingMake = "";

                _vm?.ProcessLog?.Clear();

                // Reset wrote Configuration fields directly (bypassing the VM setters), so tell the
                // VM to re-raise every binding. Without this, computed 'enabled' bindings do not
                // re-evaluate and controls disabled by a prior selection - e.g. the Conveyor radio
                // greyed out while RH to LH was selected - stay disabled after reset.
                _vm?.RefreshAllBindings();

                UpdateModelDependentControls();
                UpdateHeightDependentControls();
            }
            finally
            {
                if (_vm != null)
                {
                    _vm.SuppressPreview = false;
                    _vm.ClearPreview();
                }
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

        #region Model Logic

        private void Model_Checked(object sender, RoutedEventArgs e)
        {
            UpdateModelDependentControls();
        }

        private void UpdateModelDependentControls()
        {
            // 400H can only use Conveyor (400H is LH to RH only, so Conveyor is valid here).
            if (Rb400.IsChecked == true)
            {
                RbTurntable.IsChecked = false;
                RbTurntable.IsEnabled = false;

                RbConveyor.IsEnabled = true;
                RbConveyor.IsChecked = true;
                return;
            }

            RbTurntable.IsEnabled = true;

            // Conveyor is NOT available in the RH to LH direction: grey it out there. If it was
            // selected, snap to Turntable so an unsupported combination is never left set.
            // (Set directly here rather than via the IsConveyorEnabled binding, because this
            // method assigns RbConveyor.IsEnabled a local value that would override that binding.)
            bool rhToLh = RbRH.IsChecked == true;
            RbConveyor.IsEnabled = !rhToLh;

            if (rhToLh && RbConveyor.IsChecked == true)
                RbTurntable.IsChecked = true;
        }

        #endregion


        #region Height Logic

        private void Height_Checked(object sender, RoutedEventArgs e)
        {
            if (RbHeightStandard.IsChecked == true)
            {
                _vm.Configuration.TransportHeight = "920";

                TbTransportHeight.IsEnabled = false;
                return;
            }

            if (RbHeightCustom.IsChecked == true)
            {
                if (_vm.Configuration.TransportHeight == "920")
                    _vm.Configuration.TransportHeight = "";

                TbTransportHeight.IsEnabled = true;
                TbTransportHeight.Focus();
                return;
            }

            TbTransportHeight.IsEnabled = false;
        }

        private void UpdateHeightDependentControls()
        {
            if (RbHeightStandard.IsChecked == true)
            {
                TbTransportHeight.IsEnabled = false;
                TbTransportHeight.Text = string.Empty;
            }
            else if (RbHeightCustom.IsChecked == true)
            {
                TbTransportHeight.IsEnabled = true;
                TbTransportHeight.Focus();
            }
            else
            {
                TbTransportHeight.IsEnabled = false;
            }
        }

        #endregion

        private bool ValidateConfiguration()
        {
            _vm.ProcessLog.Clear();

            var errors = _validator.Validate(_vm.Configuration);

            foreach (var error in errors)
            {
                _vm.ProcessLog.Add(error);
            }

            if (_vm.ProcessLog.Any())
            {
                MessageBox.Show(
                    string.Join("\n", _vm.ProcessLog),
                    "Validation Errors",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return false;
            }

            return true;
        }

        public bool CanOpenChangePartPage(out List<string> errors)
        {
            //LoadConfigurationToUI();
            errors = _validator.ValidateChangePartPrerequisites(
                _vm.Configuration);

            return !errors.Any();
        }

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
            // A load is not a selection: the Preview Window stays blank until the operator
            // clicks an option themselves.
            if (_vm != null)
                _vm.SuppressPreview = true;

            try
            {
                string height = _vm.Configuration.TransportHeight;

                if (height == "920")
                {
                    RbHeightStandard.IsChecked = true;
                    RbHeightCustom.IsChecked = false;

                    TbTransportHeight.IsEnabled = false;
                }
                else if (!string.IsNullOrWhiteSpace(height))
                {
                    RbHeightStandard.IsChecked = false;
                    RbHeightCustom.IsChecked = true;

                    TbTransportHeight.IsEnabled = true;
                }
                else
                {
                    RbHeightStandard.IsChecked = false;
                    RbHeightCustom.IsChecked = false;

                    TbTransportHeight.IsEnabled = false;
                }

                UpdateModelDependentControls();
            }
            finally
            {
                if (_vm != null)
                {
                    _vm.SuppressPreview = false;
                    _vm.ClearPreview();
                }
            }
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
            // Save the WHOLE configuration - specification fields AND the vial table - to JSON
            // (MainWindow builds the ConfigurationFile from both). Falls back to the stub if the
            // page is somehow not hosted in MainWindow.
            var main = Window.GetWindow(this) as LAFConfigurator.MainWindow;
            if (main != null)
                main.SaveProgress();
            else
                _vm?.SaveCommand?.Execute(null);
        }

        #endregion

        #region Next

        private void Next_Click(object sender, RoutedEventArgs e)
        {
            if (!ValidateConfiguration())
                return;

            NavigateToPartPage();
        }

        private void NavigateToPartPage()
        {
            var window = Window.GetWindow(this);

            if (window == null)
                return;

            var tab =
                window.FindName("MainTabControl") as TabControl;

            if (tab == null)
                return;

            PartPage.ViewModel?.RefreshForCurrentModel();

            tab.SelectedIndex = 1;
        }

        #endregion

      
    }
}