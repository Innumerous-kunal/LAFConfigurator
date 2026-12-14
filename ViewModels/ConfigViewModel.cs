using LAFConfigurator.Models;
using LAFConfigurator.Services;
using LAFConfigurator.State;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LAFConfigurator.Services.Infrastructure;

namespace LAFConfigurator.ViewModels
{
    public class ConfigViewModel : BaseViewModel
    {

        public MachineConfiguration Configuration
        {
            get => ApplicationState.CurrentConfiguration;
        }

        // ---- Preview image: shows the photo for the LAST option the operator clicked ----
        // Null = nothing selected yet, and the Preview Window shows no image at all.
        private string _previewImage;

        /// <summary>Path of the preview photo bound to the Preview Window image.</summary>
        public string PreviewImage
        {
            get => _previewImage;
            private set
            {
                _previewImage = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Blocks preview updates while the form is being filled in programmatically. Loading a
        /// saved configuration writes Configuration.CeilingHeight, which the text box's
        /// TextChanged turns into UpdateCeilingPreview - so without this the "no image after a
        /// load" rule would be broken by the very bindings doing the loading.
        /// </summary>
        public bool SuppressPreview { get; set; }

        // ---- Preview caption: names the LAST option the operator clicked, and its value ----
        // e.g. "Machine control unit :" / "HMI". Empty = nothing clicked yet, caption hidden.
        private string _previewLabel;
        private string _previewValue;

        /// <summary>Caption of the option the Preview Window is currently showing.</summary>
        public string PreviewLabel
        {
            get => _previewLabel;
            private set
            {
                _previewLabel = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>Selected value of the option the Preview Window is currently showing.</summary>
        public string PreviewValue
        {
            get => _previewValue;
            private set
            {
                _previewValue = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>Blanks the Preview Window - nothing selected, nothing shown.</summary>
        public void ClearPreview()
        {
            PreviewImage = null;
            PreviewLabel = null;
            PreviewValue = null;
        }

        // Photo "P<n>" -> /Assets/P<n>.png; blank -> no image. The caption follows the same
        // click, so the Preview Window always names the option it is illustrating.
        private void SetPreview(string photo, string label = null, string value = null)
        {
            if (SuppressPreview)
                return;

            PreviewImage = string.IsNullOrWhiteSpace(photo)
                ? null
                : "/Assets/" + photo + ".png";

            PreviewLabel = label;
            PreviewValue = value;
        }

        public void ShowLafPreview(string photo, string label, string value)
        {
            if (SuppressPreview || State.ApplicationState.IsLoadingConfiguration) return;
            var uri = new System.Uri("pack://application:,,,/Assets/Preview/" + photo + ".png");
            PreviewImage = null;
            try
            {
                var resource = System.Windows.Application.GetResourceStream(uri);
                if (resource != null)
                {
                    resource.Stream.Dispose();
                    PreviewImage = uri.AbsoluteUri;
                }
            }
            catch (System.IO.IOException) { }
            PreviewLabel = label;
            PreviewValue = value;
        }

        private bool DirRH => IsRHToLH;                                         // else LH to RH
        private bool InfeedTT => Configuration.InfeedMechanism == "Turntable";
        private bool InfeedCon => Configuration.InfeedMechanism == "Conveyor";

        // Direction-only photo.
        private string DirectionPhoto() => DirRH ? "P2" : "P1";

        // Infeed-level photo (uses direction). Only the LH combos are drawn; RH falls back to
        // the direction photo.
        private string InfeedPhoto()
        {
            if (!DirRH && InfeedTT)
                return "P1";
            if (!DirRH && InfeedCon)
                return "P3";
            return DirectionPhoto();
        }

        // Tank photo (uses direction + infeed). Unlisted combos fall back to the infeed photo.
        private string TankPhoto(int tank)
        {
            if (tank == 1)
            {
                if (!DirRH && InfeedTT)
                    return "P4";
                if (!DirRH && InfeedCon)
                    return "P5";
                if (DirRH && InfeedTT)
                    return "P6";
            }
            if (tank == 2)
            {
                if (!DirRH && InfeedTT)
                    return "P7";
                if (!DirRH && InfeedCon)
                    return "P8";
                if (DirRH && InfeedTT)
                    return "P9";
            }
            if (tank == 3)
            {
                if (!DirRH && InfeedTT)
                    return "P10";
                if (!DirRH && InfeedCon)
                    return "P11";
                if (DirRH && InfeedTT)
                    return "P12";
            }
            return InfeedPhoto();
        }

        // Ceiling height <= 3000 mm - drives P15/P16 and the pre-filter's P19/P20.
        private bool CeilingAtMost3000()
        {
            double c;
            return double.TryParse(
                       Configuration.CeilingHeight,
                       System.Globalization.NumberStyles.Any,
                       System.Globalization.CultureInfo.InvariantCulture,
                       out c) && c <= 3000;
        }

        /// <summary>Called from the ceiling-height text box (code-behind) when its value changes.</summary>
        public void UpdateCeilingPreview()
        {
            if (SuppressPreview)
                return;

            // Box emptied: blank the preview. Without this the window keeps whatever the last
            // parsed keystroke produced - deleting "2000" digit by digit left "2 mm" on screen.
            if (string.IsNullOrWhiteSpace(Configuration.CeilingHeight))
            {
                ClearPreview();
                return;
            }

            double c;
            if (!double.TryParse(
                    Configuration.CeilingHeight,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out c))
                return;   // half-typed value - leave the preview as it is

            SetPreview(c <= 3000 ? "P15" : "P16",
                       "Ceiling height :",
                       Configuration.CeilingHeight + " mm");
        }

        public string UserName { get; } = Environment.UserName;
        public string CurrentDate => DateTime.Now.ToShortDateString();
        public string CurrentTime => DateTime.Now.ToLongTimeString();

        public ObservableCollection<string> ProcessLog
        {
            get => ApplicationState.ProcessLog;
        }

        public ICommand SaveCommand { get; }
        public ICommand GenerateCommand { get; }
        public ICommand TerminateCommand { get; }
        public ICommand BrowseFolderCommand { get; }

        private bool _isGenerating;
        private bool _isTerminating;
        public bool IsTerminating
        {
            get => _isTerminating;
            private set
            {
                if (_isTerminating == value) return;
                _isTerminating = value;
                RaisePropertyChanged();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool IsGenerating
        {
            get => _isGenerating;
            private set
            {
                if (_isGenerating == value)
                    return;

                _isGenerating = value;

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsNotGenerating));

                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool IsNotGenerating => !_isGenerating;

        public string SelectedOutputFolder
        {
            get => ApplicationState.SelectedFolder;
            private set
            {
                ApplicationState.SelectedFolder = value;
                RaisePropertyChanged();
            }
        }

        public ConfigViewModel()
        {
            SaveCommand = new RelayCommand(_ => Save(), _ => true);

            GenerateCommand = new RelayCommand(
            _ => Generate(),
            _ => !IsGenerating);

            TerminateCommand = new RelayCommand(
            _ => Terminate(),
            _ => IsGenerating && !IsTerminating);

            BrowseFolderCommand = new RelayCommand(
            BrowseFolder,
            _ => !IsGenerating);

            Configuration.PropertyChanged += Configuration_PropertyChanged;

            InitialiseOutputFolder();
        }  
        private void InitialiseOutputFolder()
        {
                if (!string.IsNullOrWhiteSpace(ApplicationState.SelectedFolder))
                return;

                try
                {
                     SelectedOutputFolder = new SettingsService().Load()?.OutputFolder;
                }
                catch (Exception ex)
                {
                    LAFConfigurator.Services.Infrastructure.LoggerService.Warning("ConfigPage",
                    "Could not read the output folder from Settings.json: " + ex.Message);
                }
        }
            private void BrowseFolder(object obj)
            {
            // Shell dialog first: owned by the main window, so it opens centred on the
            // application instead of in the top-left corner like the old tree browser.
                string picked;

                var owner = System.Windows.Application.Current != null &&
                        System.Windows.Application.Current.MainWindow != null
                ? new System.Windows.Interop.WindowInteropHelper(
                      System.Windows.Application.Current.MainWindow).Handle
                : IntPtr.Zero;

                bool shellDialogUsed = LAFConfigurator.Services.Infrastructure.ShellFileDialog.PickFolder(
                owner,
                "Select the output folder - a subfolder named after the Work Order is created inside it",
                "Select Folder",
                SelectedOutputFolder,
                out picked);

                if (!shellDialogUsed)
                    {
                        using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
                        {
                            dlg.Description =
                            "Select the output folder. A subfolder named after the Work Order is created inside it.";
                            dlg.ShowNewFolderButton = true;

                        if (!string.IsNullOrWhiteSpace(SelectedOutputFolder) &&
                            Directory.Exists(SelectedOutputFolder))
                            dlg.SelectedPath = SelectedOutputFolder;

                        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                            return;

                    picked = dlg.SelectedPath;
                        }
                }

                if (string.IsNullOrWhiteSpace(picked))
                return;

                SelectedOutputFolder = picked;

                LAFConfigurator.Services.Infrastructure.LoggerService.Log("ConfigPage",
                "Output folder selected: " + picked);

                // Remember it for next time, without disturbing the rest of Settings.json.
                new SettingsService().SaveOutputFolder(picked);
            }
            private void Terminate()
                {
                    if (!IsGenerating || IsTerminating) return;
                    IsTerminating = true;
                    LAFConfigurator.Services.Infrastructure.GenerationCancellation.Request();

                    LAFConfigurator.Services.Infrastructure.ProgressService.Report(
                    -1, "Terminating - waiting for the current step to finish...");
                }
        

        private readonly ConfigurationValidator _validator = new ConfigurationValidator();

        private void Save()
        {
            ProcessLog.Add($"Saved at {DateTime.Now}");
            MessageBox.Show("Progress saved (simulated)", "Save", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        public List<string> GetMachineValidationErrors()
        {
            return _validator.Validate(Configuration);
        }
    

        public bool Is120H
        {
            get => Configuration.Model == "120H";
            set
            {
                if (!value || Configuration.Model == "120H")
                    return;

                Configuration.Model = "120H";
                NotifyModelSelections();
            }
        }

        public bool Is250H
        {
            get => Configuration.Model == "250H";
            set
            {
                if (!value || Configuration.Model == "250H")
                    return;

                Configuration.Model = "250H";
                NotifyModelSelections();
            }
        }

        public bool Is400H
        {
            get => Configuration.Model == "400H";
            set
            {
                if (!value || Configuration.Model == "400H")
                    return;

                Configuration.Model = "400H";
                NotifyModelSelections();
            }
        }

        public bool IsVLAF
        {
            get => Configuration.Model == "VLAF";
            set
            {
                if (!value || Configuration.Model == "VLAF")
                    return;

                Configuration.Model = "VLAF";
                NotifyModelSelections();
            }
        }

        public bool IsHLAF
        {
            get => Configuration.Model == "HLAF";
            set
            {
                if (!value || Configuration.Model == "HLAF")
                    return;

                Configuration.Model = "HLAF";
                NotifyModelSelections();
            }
        }

        public bool IsCLAF
        {
            get => Configuration.Model == "CLAF";
            set
            {
                if (!value || Configuration.Model == "CLAF")
                    return;

                Configuration.Model = "CLAF";
                NotifyModelSelections();
            }
        }

        public bool IsMLAF
        {
            get => Configuration.Model == "MLAF";
            set
            {
                if (!value || Configuration.Model == "MLAF")
                    return;

                Configuration.Model = "MLAF";
                NotifyModelSelections();
            }
        }

        private void NotifyModelSelections()
        {
            RaisePropertyChanged(nameof(Is120H));
            RaisePropertyChanged(nameof(Is250H));
            RaisePropertyChanged(nameof(Is400H));
            RaisePropertyChanged(nameof(IsVLAF));
            RaisePropertyChanged(nameof(IsHLAF));
            RaisePropertyChanged(nameof(IsCLAF));
            RaisePropertyChanged(nameof(IsMLAF));
        }


        private async void Generate()
        {
            if (IsGenerating)
                return;

            // Validate machine specification
            var errors = GetMachineValidationErrors();

            if (errors.Any())
            {
                MessageBox.Show(
                    "Please correct the following configuration errors before generation:\n\n" +
                    string.Join("\n", errors),
                    "Configuration Validation",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            // Load application settings
            var settings = new SettingsService().Load();

            if (settings == null)
            {
                MessageBox.Show(
                    "Unable to load application settings.",
                    "Settings Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);

                return;
            }

            // Apply selected output folder
            if (!string.IsNullOrWhiteSpace(SelectedOutputFolder))
                settings.OutputFolder = SelectedOutputFolder;

            if (string.IsNullOrWhiteSpace(settings.OutputFolder))
            {
                MessageBox.Show(
                    "Please select an output folder.",
                    "Output Folder Missing",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            LoggerService.Log(
                "ConfigPage",
                "Output folder for this run: " + settings.OutputFolder);

            var config = ApplicationState.CurrentConfiguration;

            // No change parts required for LAF.
            // Keep an empty list for compatibility with GenerationService.
            var vials = new List<VialSelectionModel>();

            var selectedGenerationType = GenerationType.OnlyMachine;

            ProgressService.Report(0, "Generating...");

            var tcs = new TaskCompletionSource<GenerationResult>();

            var worker = new Thread(() =>
            {
                try
                {
                    GenerationResult result =
                        new GenerationService().Execute(
                            settings,
                            config,
                            vials,
                            selectedGenerationType);

                    tcs.SetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });

            worker.SetApartmentState(ApartmentState.STA);
            worker.IsBackground = true;

            IsGenerating = true;

            try
            {
                worker.Start();

                GenerationResult result = await tcs.Task;

                bool terminated = GenerationCancellation.IsRequested;

                ProgressService.Report(
                    100,
                    terminated ? "Terminated."
                    : result.Success ? "Completed."
                    : "Completed with errors.");

                MessageBox.Show(
                    result.Message +
                    "\n\nLog file:\n" +
                    LoggerService.CurrentLogFile,

                    terminated ? "Generation Terminated"
                    : result.Success ? "Process Completed"
                    : "Process Completed (with errors)",

                    MessageBoxButton.OK,

                    result.Success
                        ? MessageBoxImage.Information
                        : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                LoggerService.Error("GenerationService", ex);

                ProgressService.Report(
                    100,
                    "Stopped with an error.");

                MessageBox.Show(
                    "The process stopped with an error:\n\n" +
                    ex.Message +
                    "\n\nLog file:\n" +
                    LoggerService.CurrentLogFile,

                    "Generation Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                IsGenerating = false;
                IsTerminating = false;
            }
        }


        // Retained for compatibility with existing bindings; no selection restrictions.
        public bool IsRHToLHEnabled => true;

        public bool IsLHToRH
        {
            get => Configuration.ProductionDirection == "LH to RH";
            set
            {
                if (!value || Configuration.ProductionDirection == "LH to RH")
                    return;

                Configuration.ProductionDirection = "LH to RH";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsRHToLH));
                RaisePropertyChanged(nameof(IsConveyorEnabled));
                SetPreview(DirectionPhoto(), "Production direction :", "LH to RH");
            }
        }

        public bool IsRHToLH
        {
            get => Configuration.ProductionDirection == "RH to LH";
            set
            {
                if (!value || Configuration.ProductionDirection == "RH to LH")
                    return;

                Configuration.ProductionDirection = "RH to LH";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsLHToRH));
                RaisePropertyChanged(nameof(IsConveyorEnabled));
                SetPreview(DirectionPhoto(), "Production direction :", "RH to LH");
            }
        }

        // Retained for compatibility with existing bindings.
        public bool IsConveyorEnabled => true;

        /// <summary>Refreshes all bindings after a bulk configuration change.</summary>
        public void RefreshAllBindings()
        {
            RaisePropertyChanged(string.Empty);
        }
        public bool IsTurntable
        {
            get => Configuration.InfeedMechanism == "Turntable";
            set
            {
                if (!value || Configuration.InfeedMechanism == "Turntable")
                    return;

                Configuration.InfeedMechanism = "Turntable";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsConveyor));
                SetPreview(InfeedPhoto(), "Vial Infeed mechanism :", "Turntable");
            }
        }

        public bool IsConveyor
        {
            get => Configuration.InfeedMechanism == "Conveyor";
            set
            {
                if (!value || Configuration.InfeedMechanism == "Conveyor")
                    return;

                Configuration.InfeedMechanism = "Conveyor";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsTurntable));
                SetPreview(InfeedPhoto(), "Vial Infeed mechanism :", "Conveyor");
            }
        }

        public bool IsTank1
        {
            get => Configuration.TankCount == 1;
            set
            {
                if (!value || Configuration.TankCount == 1)
                    return;

                Configuration.TankCount = 1;

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsTank2));
                RaisePropertyChanged(nameof(IsTank3));
                SetPreview(TankPhoto(1), "Number of tanks :", "1");
            }
        }

        public bool IsTank2
        {
            get => Configuration.TankCount == 2;
            set
            {
                if (!value || Configuration.TankCount == 2)
                    return;

                Configuration.TankCount = 2;

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsTank1));
                RaisePropertyChanged(nameof(IsTank3));
                SetPreview(TankPhoto(2), "Number of tanks :", "2");
            }
        }

        public bool IsTank3
        {
            get => Configuration.TankCount == 3;
            set
            {
                if (!value || Configuration.TankCount == 3)
                    return;

                Configuration.TankCount = 3;

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsTank1));
                RaisePropertyChanged(nameof(IsTank2));
                SetPreview(TankPhoto(3), "Number of tanks :", "3");
            }
        }
        public bool IsHMI
        {
            get => Configuration.ControlUnit == "HMI";
            set
            {
                if (!value || Configuration.ControlUnit == "HMI")
                    return;

                Configuration.ControlUnit = "HMI";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsIPC));
                SetPreview("P13", "Machine control unit :", "HMI");
            }
        }

        public bool IsIPC
        {
            get => Configuration.ControlUnit == "IPC";
            set
            {
                if (!value || Configuration.ControlUnit == "IPC")
                    return;

                Configuration.ControlUnit = "IPC";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsHMI));
                SetPreview("P14", "Machine control unit :", "IPC");
            }
        }
        public bool IsPreFilterYes
        {
            get => Configuration.ExhaustBlowerFilter == true;
            set
            {
                if (!value)
                    return;

                Configuration.ExhaustBlowerFilter = true;

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsPreFilterNo));
                SetPreview(CeilingAtMost3000() ? "P19" : "P20", "Pre-filter at exhaust blower :", "Yes");
            }
        }

        public bool IsPreFilterNo
        {
            get => Configuration.ExhaustBlowerFilter == false;
            set
            {
                if (!value)
                    return;

                Configuration.ExhaustBlowerFilter = false;

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsPreFilterYes));

                // No pre-filter = the plain blower, which is the same photo pair the ceiling
                // height selects (P15 single / P16 double). With a pre-filter it is P19/P20.
                SetPreview(CeilingAtMost3000() ? "P15" : "P16", "Pre-filter at exhaust blower :", "No");
            }
        }

        public bool IsAutomaticValve
        {
            get => Configuration.ExhaustValveType == "Automatic";
            set
            {
                if (!value || Configuration.ExhaustValveType == "Automatic")
                    return;

                Configuration.ExhaustValveType = "Automatic";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsManualValve));
                SetPreview("P17", "Exhaust line valve type :", "Automatic");
            }
        }

        public bool IsManualValve
        {
            get => Configuration.ExhaustValveType == "Manual";
            set
            {
                if (!value || Configuration.ExhaustValveType == "Manual")
                    return;

                Configuration.ExhaustValveType = "Manual";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsAutomaticValve));
                SetPreview("P18", "Exhaust line valve type :", "Manual");
            }
        }

        public bool IsLeistung
        {
            get => Configuration.UtilityValveMake == "Leistung";
            set
            {
                if (!value || Configuration.UtilityValveMake == "Leistung")
                    return;

                Configuration.UtilityValveMake = "Leistung";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsGemu));
            }
        }

        public bool IsGemu
        {
            get => Configuration.UtilityValveMake == "Gemu";
            set
            {
                if (!value || Configuration.UtilityValveMake == "Gemu")
                    return;

                Configuration.UtilityValveMake = "Gemu";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsLeistung));
            }
        }

        public bool IsFilterLeistung
        {
            get => Configuration.FilterHousingMake == "Leistung";
            set
            {
                if (!value || Configuration.FilterHousingMake == "Leistung")
                    return;

                Configuration.FilterHousingMake = "Leistung";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsFilterPall));
            }
        }

        public bool IsFilterPall
        {
            get => Configuration.FilterHousingMake == "Pall";
            set
            {
                if (!value || Configuration.FilterHousingMake == "Pall")
                    return;

                Configuration.FilterHousingMake = "Pall";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsFilterLeistung));
            }
        }

        public bool IsStandardTransportHeight
        {
            get => Configuration.TransportHeight == "920";

            set
            {
                if (!value)
                    return;

                Configuration.TransportHeight = "920";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsCustomTransportHeight));
            }
        }

        public bool IsCustomTransportHeight
        {
            get => Configuration.TransportHeight != "920";

            set
            {
                if (!value)
                    return;

                if (Configuration.TransportHeight == "920")
                    Configuration.TransportHeight = "";

                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsStandardTransportHeight));
            }
        }

        private void Configuration_PropertyChanged( object sender,
            System.ComponentModel.PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MachineConfiguration.Model):

                    NotifyModelSelections();
                    break;

                case nameof(MachineConfiguration.ProductionDirection):

                    RaisePropertyChanged(nameof(IsLHToRH));
                    RaisePropertyChanged(nameof(IsRHToLH));
                    RaisePropertyChanged(nameof(IsConveyorEnabled));
                    break;

                case nameof(MachineConfiguration.InfeedMechanism):

                    RaisePropertyChanged(nameof(IsTurntable));
                    RaisePropertyChanged(nameof(IsConveyor));
                    break;

                case nameof(MachineConfiguration.TankCount):

                    RaisePropertyChanged(nameof(IsTank1));
                    RaisePropertyChanged(nameof(IsTank2));
                    RaisePropertyChanged(nameof(IsTank3));
                    break;

                case nameof(MachineConfiguration.ControlUnit):

                    RaisePropertyChanged(nameof(IsHMI));
                    RaisePropertyChanged(nameof(IsIPC));
                    break;

                case nameof(MachineConfiguration.ExhaustBlowerFilter):

                    RaisePropertyChanged(nameof(IsPreFilterYes));
                    RaisePropertyChanged(nameof(IsPreFilterNo));
                    break;

                case nameof(MachineConfiguration.ExhaustValveType):

                    RaisePropertyChanged(nameof(IsAutomaticValve));
                    RaisePropertyChanged(nameof(IsManualValve));
                    break;

                case nameof(MachineConfiguration.UtilityValveMake):

                    RaisePropertyChanged(nameof(IsLeistung));
                    RaisePropertyChanged(nameof(IsGemu));
                    break;

                case nameof(MachineConfiguration.FilterHousingMake):

                    RaisePropertyChanged(nameof(IsFilterLeistung));
                    RaisePropertyChanged(nameof(IsFilterPall));
                    break;

                case nameof(MachineConfiguration.TransportHeight):

                    RaisePropertyChanged(nameof(IsStandardTransportHeight));
                    RaisePropertyChanged(nameof(IsCustomTransportHeight));
                    break;
            }
        }
    }
}
