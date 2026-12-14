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
        private enum BrandingMode { None, INN, NKP }
        private static BrandingMode DetectBranding()
        {
#if BRAND_INN
            return BrandingMode.INN;
#elif BRAND_NONE
            return BrandingMode.None;
#else
            return BrandingMode.NKP;
#endif
        }

        private readonly ConfigPage _configPage;
        
        private readonly ConfigurationFileService _fileService =
                     new ConfigurationFileService();
        private readonly ConfigurationMapper _configurationMapper =
                     new ConfigurationMapper();

        private bool _isLoadingConfiguration = false;

        
        public MainWindow()
        {
            InitializeComponent();
            var ActiveBranding = DetectBranding();

            if (ActiveBranding != BrandingMode.None)
            {
                string brand = ActiveBranding.ToString();
                var logoUri = new Uri("pack://application:,,,/Assets/" + brand + "_Logo.png", UriKind.Absolute);
                var iconUri = new Uri("pack://application:,,,/Assets/" + (ActiveBranding == BrandingMode.NKP ? "NKP_Logo.ico" : "INN_AppIcon.ico"), UriKind.Absolute);
                try
                {
                    var logoPath = System.IO.Path.Combine(
                        AppDomain.CurrentDomain.BaseDirectory, "Assets", brand + "_Logo.png");
                    var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bitmap.UriSource = System.IO.File.Exists(logoPath)
                        ? new Uri(logoPath, UriKind.Absolute) : logoUri;
                    bitmap.EndInit();
                    InnLogoImage.Source = bitmap;
                    InnLogoImage.Visibility = Visibility.Visible;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceError("Branding logo load failed: " + ex);
                    InnLogoImage.Visibility = Visibility.Collapsed;
                }
                try
                {
                    Icon = System.Windows.Media.Imaging.BitmapFrame.Create(iconUri);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceError("Branding icon load failed: " + ex);
                }
            }

            DataContext = new MainViewModel();

            _configPage = new ConfigPage();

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

        private static bool BrandingResourceExists(Uri uri)
        {
            try
            {
                var resource = Application.GetResourceStream(uri);
                if (resource == null) return false;
                resource.Stream.Dispose();
                return true;
            }
            catch (System.IO.IOException) { return false; }
        }

        private void MainTabControl_SelectionChanged(
    object sender,
    SelectionChangedEventArgs e)
        {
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

            }
        }

        /// <summary>
        /// Reset now lives in the tab strip rather than inside the page, so it has to act on
        /// whichever page is currently shown.
        /// </summary>
        private void TopReset_Click(object sender, RoutedEventArgs e)
        {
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
            string lastGeneratedAssembly = string.Empty;

            if (_fileService.HasFile)
            {
                var existingFile = _fileService.Read(
                    _fileService.GetCurrentFile());

                lastGeneratedAssembly =
                    existingFile.ProjectInfo.LastGeneratedAssembly
                    ?? string.Empty;
            }

            return _configurationMapper.Export(lastGeneratedAssembly);
        }


        private void ApplyConfiguration(ConfigurationFile file)
        {
            _configurationMapper.Import(file);
        }


        private void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "LAF Configuration (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = ApplicationState.CurrentConfiguration.WorkOrderNumber
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                var file = CreateConfigurationFile();

                _fileService.Save(file, dialog.FileName);

                MessageBox.Show(
                    "Configuration saved successfully.",
                    "Save",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    ex.Message,
                    "Save Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }


        /// <summary>
        /// Saves the current LAF configuration using the versioned
        /// JSON format. Updates the current file if one exists,
        /// otherwise prompts for a save location.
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

            try
            {
                var file = CreateConfigurationFile();

                _fileService.Save(file);

                MessageBox.Show(
                    "Configuration updated successfully.",
                    "Save",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    ex.Message,
                    "Save Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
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


            if (!ConfirmUnsavedChanges())
                return;

            bool previousLoadingState =
                ApplicationState.IsLoadingConfiguration;

            bool previousDirtyState =
                ApplicationState.IsDirty;

            LafConfigurationData previousData = null;

            try
            {
                // Read and validate without changing the active file.
                var file = _fileService.Read(fileName);

                // Keep a snapshot in case applying the configuration fails.
                previousData = ConfigurationMapper.ToData(
                    ApplicationState.CurrentConfiguration);

                _isLoadingConfiguration = true;
                ApplicationState.IsLoadingConfiguration = true;

                _configPage.BeginConfigurationLoad();

                ApplyConfiguration(file);

                _configPage.LoadConfigurationToUI();

                MainFrame.Navigate(_configPage);

                MainTabControl.SelectedIndex = 0;

                // Accept the file only after the configuration is applied.
                _fileService.AcceptLoadedFile(fileName);

                MessageBox.Show(
                    "Configuration loaded successfully.",
                    "Load",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                string errorMessage = ex.Message;

                if (previousData != null)
                {
                    try
                    {
                        _configPage.BeginConfigurationLoad();

                        ConfigurationMapper.ApplyData(
                            previousData,
                            ApplicationState.CurrentConfiguration);

                        _configPage.LoadConfigurationToUI();
                    }
                    catch (Exception restoreException)
                    {
                        errorMessage +=
                            "\n\nRestoring the previous configuration failed: " +
                            restoreException.Message;
                    }
                }

                ApplicationState.IsDirty = previousDirtyState;

                MessageBox.Show(
                    errorMessage,
                    "Load Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                ApplicationState.IsLoadingConfiguration =
                    previousLoadingState;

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