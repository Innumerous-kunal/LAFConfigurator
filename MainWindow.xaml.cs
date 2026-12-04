using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Linq;
using LAFConfigurator.State;
using LAFConfigurator.ViewModels;
using LAFConfigurator.Views;
using LAFConfigurator.Models;
using LAFConfigurator.Services;
using Microsoft.Win32;
using System;

namespace LAFConfigurator
{
    public partial class MainWindow : Window
    {
        private readonly ConfigPage _configPage;
        private readonly PartPage _partPage;

        private readonly ConfigurationFileService _fileService =
                     new ConfigurationFileService();

        private bool _isLoadingConfiguration = false;

        private bool _ignoreSelectionChanged;

        public MainWindow()
        {
            InitializeComponent();

            DataContext = new MainViewModel();

            _configPage = new ConfigPage();
            _partPage = new PartPage();

            MainFrame.Navigate(_configPage);

            // Auto-scroll the Process Log to the newest (current) phase, so the operator never
            // has to scroll to see what phase is running.
            ((System.Collections.Specialized.INotifyCollectionChanged)ProcessLogList.Items)
                .CollectionChanged += (s, e) =>
                {
                    if (ProcessLogList.Items.Count > 0)
                        ProcessLogList.ScrollIntoView(ProcessLogList.Items[ProcessLogList.Items.Count - 1]);
                };
        }

        private void MainTabControl_SelectionChanged(
    object sender,
    SelectionChangedEventArgs e)
        {
            if (_ignoreSelectionChanged)
                return;

            if (_isLoadingConfiguration)
                return;

            // Ignore bubbled events from child controls
            if (e.Source != MainTabControl)
                return;

            if (!(MainTabControl.SelectedItem is TabItem tab))
                return;

            switch (tab.Header?.ToString())
            {
                case "Specification":

                    MainFrame.Navigate(_configPage);
                    break;

                case "Change Part Selection":

                    List<string> errors;

                    if (!_configPage.CanOpenChangePartPage(out errors))
                    {
                        MessageBox.Show(
                            "Please complete the following before opening Change Part Selection:\n\n• "
                            + string.Join("\n• ", errors),
                            "Required Information",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);

                        _ignoreSelectionChanged = true;

                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            MainTabControl.SelectedIndex = 0;
                            _ignoreSelectionChanged = false;
                        }));

                        return;
                    }

                    MainFrame.Navigate(_partPage);
                    break;
            }
        }

        /// <summary>
        /// Back lives in the tab strip next to Reset; it returns to the Specification tab.
        /// </summary>
        private void TopBack_Click(object sender, RoutedEventArgs e)
        {
            if (MainTabControl.SelectedIndex > 0)
                MainTabControl.SelectedIndex = 0;
        }

        /// <summary>
        /// Reset now lives in the tab strip rather than inside the page, so it has to act on
        /// whichever page is currently shown.
        /// </summary>
        private void TopReset_Click(object sender, RoutedEventArgs e)
        {
            if (MainFrame.Content is PartPage)
            {
                PartPage.ViewModel.ResetCommand.Execute(null);
                return;
            }

            _configPage.ResetFormWithPrompt();
        }

        private void NewConfiguration_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmUnsavedChanges())
                return;

            //----------------------------------------------------
            // Clear current file
            //----------------------------------------------------

            _fileService.ClearCurrentFile();

            //----------------------------------------------------
            // Reset application data
            //----------------------------------------------------

            ApplicationState.CurrentConfiguration.Reset();

            ApplicationState.ProcessLog.Clear();

            // The output folder is an application preference, not part of the configuration
            // document, so a new configuration keeps whatever folder is selected.

            PartPage.ViewModel.Vials.Clear();

            //----------------------------------------------------
            // Reset UI
            //----------------------------------------------------

            _configPage.ResetForm();

            MainTabControl.SelectedIndex = 0;

            MainFrame.Navigate(_configPage);

            ApplicationState.IsDirty = false;
            ApplicationState.CurrentConfigurationFile = null;
        }

        private ConfigurationFile CreateConfigurationFile()
        {
            return new ConfigurationFile
            {
                ProjectInfo = new ProjectInfo
                {
                    ProjectName = "LAF Configurator",
                    Version = "1.0",
                    SavedBy = Environment.UserName,
                    SavedDate = DateTime.Now.ToString("yyyy-MM-dd"),
                    SavedTime = DateTime.Now.ToString("HH:mm:ss"),
                    WorkOrder = ApplicationState.CurrentConfiguration.WorkOrderNumber,
                    Machine = ApplicationState.CurrentConfiguration.Machine,
                    LastGeneratedAssembly = ""
                },

                MachineConfiguration = ApplicationState.CurrentConfiguration,

                Vials = PartPage.ViewModel.Vials.ToList()
            };
        }

        private void ApplyConfiguration(ConfigurationFile file)
        {
            ApplicationState.CurrentConfiguration.CopyFrom(file.MachineConfiguration);

            PartPage.ViewModel.Vials.Clear();

            foreach (var vial in file.Vials)
            {
                PartPage.ViewModel.Vials.Add(vial);
            }

            //_configPage.LoadConfigurationToUI();

            PartPage.ViewModel.RefreshSummary();
        }

        private void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "NKP Configuration (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = ApplicationState.CurrentConfiguration.WorkOrderNumber
            };

            if (dialog.ShowDialog() != true)
                return;

            var file = CreateConfigurationFile();

            _fileService.Save(file, dialog.FileName);

            MessageBox.Show(
                "Configuration saved successfully.",
                "Save",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        /// <summary>
        /// Public entry point for the "Save Progress" button on the config page. Saves the WHOLE
        /// configuration - the specification (machine) fields AND the vial table - to JSON, to the
        /// current file if one is open, otherwise prompting for a location.
        /// </summary>
        public void SaveProgress()
        {
            Save_Click(this, new RoutedEventArgs());
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (!_fileService.HasFile)
            {
                SaveAs_Click(sender, e);
                return;
            }

            var file = CreateConfigurationFile();

            _fileService.Save(file);

            MessageBox.Show(
                "Configuration updated successfully.",
                "Save",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void LoadConfiguration_Click(object sender, RoutedEventArgs e)
        {
            // Shell dialog so the window is titled "Load configuration" and its accept button
            // says "Load" - neither is possible with Microsoft.Win32.OpenFileDialog.
            string fileName;

            var owner = new System.Windows.Interop.WindowInteropHelper(this).Handle;

            if (!Services.Infrastructure.ShellFileDialog.OpenFile(
                    owner,
                    "Load configuration",
                    "Load",
                    "LAF Configuration (*.json)",
                    "*.json",
                    null,
                    out fileName))
            {
                var dialog = new OpenFileDialog
                {
                    Title = "Load configuration",
                    Filter = "LAF Configuration (*.json)|*.json"
                };

                if (dialog.ShowDialog() != true)
                    return;

                fileName = dialog.FileName;
            }

            if (string.IsNullOrWhiteSpace(fileName))
                return;

            try
            {
                _isLoadingConfiguration = true;

                var file = _fileService.Load(fileName);

                // Block the preview before the configuration is applied - writing the fields
                // would otherwise pick a photo, and a load must leave the Preview Window blank.
                _configPage.BeginConfigurationLoad();

                ApplyConfiguration(file);

                _configPage.LoadConfigurationToUI();

                MainFrame.Navigate(_configPage);

                MainTabControl.SelectedIndex = 0;

                _isLoadingConfiguration = false;

                MessageBox.Show(
                    "Configuration loaded successfully.",
                    "Load",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {

                MessageBox.Show(
                    ex.Message,
                    "Load Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _isLoadingConfiguration = false;
            }
        }

        private bool ConfirmUnsavedChanges()
        {
            if (!ApplicationState.IsDirty)
                return true;

            var result = MessageBox.Show(
                "The current configuration has unsaved changes.\n\nDo you want to continue without saving?",
                "Unsaved Changes",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            return result == MessageBoxResult.Yes;
        }
    }
}