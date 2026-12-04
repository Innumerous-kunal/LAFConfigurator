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
            _vm.RefreshAllBindings();
            _vm.SuppressPreview = false;
            _vm.ClearPreview();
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
