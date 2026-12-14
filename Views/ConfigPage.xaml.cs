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
            Loaded += (sender, args) => {
                if (string.IsNullOrEmpty(_vm.PreviewImage)) ShowDefaultLafPreview();
            };
            Loaded += (sender, args) => RefreshEngineering();
            _vm.Configuration.PropertyChanged += EngineeringInput_Changed;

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


        private void ShowDefaultLafPreview()
        {
            if (_vm != null && _vm.Configuration.Model == "VLAF")
                _vm.ShowLafPreview("Model_VLAF", "Model :", "VLAF");
        }

        private void LafModelPreview_Click(object sender, RoutedEventArgs e)
        {
            ShowDefaultLafPreview();
        }

        private void LafDimensionPreview(object sender, RoutedEventArgs e)
        {
            var box = sender as TextBox;
            if (_vm == null || box == null || !box.IsKeyboardFocusWithin) return;
            string key = box.ToolTip as string;
            string label;
            string unit;
            switch (key)
            {
                case "WorkingWidth": label = "Working width :"; unit = _vm.Configuration.WorkingWidthUnit; break;
                case "WorkingDepth": label = "Working depth :"; unit = _vm.Configuration.WorkingDepthUnit; break;
                case "WorkingHeight": label = "Working height :"; unit = _vm.Configuration.WorkingHeightUnit; break;
                case "WorkingSurfaceHeight": label = "Working surface height :"; unit = _vm.Configuration.WorkingSurfaceHeightUnit; break;
                default: return;
            }
            _vm.ShowLafPreview(key, label, (box.Text + " " + unit).Trim());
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
                ShowDefaultLafPreview();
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
                RefreshEngineering();
            }
            finally
            {
                _vm.SuppressPreview = false;
                _vm.ClearPreview();
            }
        }

        private bool _calculatingEngineering;
        private void EngineeringInput_Changed(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_calculatingEngineering || State.ApplicationState.IsLoadingConfiguration || !IsLoaded) return;
            switch (e.PropertyName)
            {
                case "WorkingWidth": case "WorkingDepth": case "WorkingHeight":
                case "WorkingWidthUnit": case "WorkingDepthUnit": case "WorkingHeightUnit":
                case "AirflowVelocity": case "AirflowVolumeUnit":
                    RefreshEngineering(); break;
            }
        }

        private void RefreshEngineering()
        {
            if (_calculatingEngineering || _vm == null) return;
            _calculatingEngineering = true;
            try
            {
                var c = _vm.Configuration;
                double w, d, h, velocity;
                if (!ConfigurationValidator.TryDimensionMm(c.WorkingWidth, c.WorkingWidthUnit, out w) ||
                    !ConfigurationValidator.TryDimensionMm(c.WorkingDepth, c.WorkingDepthUnit, out d) ||
                    !ConfigurationValidator.TryDimensionMm(c.WorkingHeight, c.WorkingHeightUnit, out h) ||
                    !double.TryParse(c.AirflowVelocity, out velocity) || velocity <= 0)
                {
                    c.AirflowVolume = "";
                    EngineeringStatus.Text = "";
                    return;
                }
                var result = LafEngineeringService.Calculate(c);
                double cfm = result.AirflowCfm;
                double available = result.AvailableFilterArea;
                double required = result.RequiredFilterArea;
                double factor = c.AirflowVolumeUnit == "L/s" ? 0.4719474432 :
                    c.AirflowVolumeUnit == "m3/h" ? 1.69901079552 :
                    c.AirflowVolumeUnit == "m3/min" ? 0.028316846592 : 1;
                if (double.IsNaN(cfm) || double.IsInfinity(cfm) || cfm <= 0 ||
                    double.IsNaN(available) || double.IsInfinity(available) ||
                    double.IsNaN(required) || double.IsInfinity(required))
                    throw new System.InvalidOperationException("Invalid engineering workbook results.");
                c.AirflowVolume = (cfm * factor).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
                EngineeringStatus.Text = "Filter area: " + available.ToString("0.00") + " / " +
                    required.ToString("0.00") + " ft² (available / required)" +
                    (available < required ? " — WARNING: Insufficient filter area; generation allowed. Increase width or depth." : " — Sufficient");
                if (available < required && w / 304.8 > 2.0 / 12.0)
                {
                    double minimumDepthIn = (w / 25.4) * (h / 25.4) /
                        (0.9 * (w / 25.4 - 2)) + 2;
                    EngineeringStatus.Text += ". Recommended minimum depth: " +
                        (c.WorkingDepthUnit == "mm"
                            ? System.Math.Ceiling(minimumDepthIn * 25.4) + " mm"
                            : c.WorkingDepthUnit == "ft+in"
                                ? ((int)System.Math.Ceiling(minimumDepthIn) / 12) + "+" +
                                  ((int)System.Math.Ceiling(minimumDepthIn) % 12) + " ft+in"
                                : System.Math.Ceiling(minimumDepthIn) + " in") +
                        (minimumDepthIn > 60 ? " (exceeds allowed depth)" : "");
                }
                if (ConfigurationValidator.EnforceCfmLimits && ConfigurationValidator.IsCfmOutsideLimits(cfm))
                    EngineeringStatus.Text += " — Airflow outside 200–2000 CFM; generation blocked.";

            }
            catch (System.Exception ex)
            {
                _vm.Configuration.AirflowVolume = "";
                EngineeringStatus.Text = "Engineering calculation failed: " + ex.Message;
            }
            finally { _calculatingEngineering = false; }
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
                RefreshEngineering();
                return;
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
            RefreshEngineering();
            string key = combo.Tag as string;
            string label = key == "WorkingWidth" ? "Working width :" : key == "WorkingDepth" ? "Working depth :" : key == "WorkingHeight" ? "Working height :" : key == "WorkingSurfaceHeight" ? "Working surface height :" : null;
            if (label != null) _vm.ShowLafPreview(key, label, converted + " " + newUnit);
        }

        #region Numeric Validation

        // Ceiling height is a direct text binding (not a VM setter), so drive its preview photo
        // (P15/P16, and P19/P20 with pre-filter) from the text change.
        private void CeilingHeight_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _vm?.UpdateCeilingPreview();
        }

        private bool IsDimensionEditValid(TextBox box, string inserted)
        {
            if (box == null || _vm == null || inserted == null) return false;
            string field = box.ToolTip as string;
            if (string.IsNullOrEmpty(field)) return false;
            var unitProperty = _vm.Configuration.GetType().GetProperty(field + "Unit");
            string unit = unitProperty == null ? null : unitProperty.GetValue(_vm.Configuration) as string;
            string candidate = box.Text.Remove(box.SelectionStart, box.SelectionLength)
                .Insert(box.SelectionStart, inserted);
            return Regex.IsMatch(candidate, unit == "ft+in"
                ? @"\A[0-9]*(\+[0-9]*)?\z" : @"\A[0-9]*\z");
        }

        private void Dimension_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !IsDimensionEditValid(sender as TextBox, e.Text);
        }

        private void Dimension_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            string text = e.DataObject.GetDataPresent(DataFormats.Text)
                ? e.DataObject.GetData(DataFormats.Text) as string : null;
            if (!IsDimensionEditValid(sender as TextBox, text)) e.CancelCommand();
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
