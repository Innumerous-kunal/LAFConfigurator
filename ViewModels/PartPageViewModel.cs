using LAFConfigurator.Models;
using LAFConfigurator.Services;
using LAFConfigurator.State;
using SolidWorks.Interop.sldworks;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Input;

namespace LAFConfigurator.ViewModels
{
    public class PartPageViewModel : BaseViewModel
    {


        // Standard vial data now lives in vials.json - see VialCatalogLoader.

        public ObservableCollection<VialSelectionModel> Vials
        {
            get;
        } = new ObservableCollection<VialSelectionModel>();

        public ObservableCollection<string> AvailableVialSizes
        {
            get;
        } = new ObservableCollection<string>();



        public string WorkOrder =>
            ApplicationState.CurrentConfiguration.WorkOrderNumber;

        public string SelectedModel =>
            ApplicationState.CurrentConfiguration.Model;

        public string ProductionDirection =>
            ApplicationState.CurrentConfiguration.ProductionDirection;

        public string InfeedMechanism =>
            ApplicationState.CurrentConfiguration.InfeedMechanism;

        public string FilterType =>
            ApplicationState.CurrentConfiguration.FilterType;

        public string ControlUnit =>
            ApplicationState.CurrentConfiguration.ControlUnit;

        public string TankCount =>
            ApplicationState.CurrentConfiguration.TankCount.ToString();

        public string Machine => "NKRVW";

        public ICommand ResetCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand GenerateCommand { get; }
        public ICommand TerminateCommand { get; }
        public ICommand BrowseFolderCommand { get; }
        public ICommand AddVialCommand { get; }
        public ICommand DeleteVialCommand { get; }

        private bool _isGenerating;

        /// <summary>
        /// True while a run is on the worker thread: Generate is disabled and Terminate enabled.
        /// </summary>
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

                // RelayCommand routes CanExecuteChanged through CommandManager.RequerySuggested,
                // which only fires on UI activity - so a run finishing on the worker thread would
                // otherwise leave Generate greyed out until the user clicked something.
                // Fully qualified: SolidWorks.Interop.sldworks also defines a CommandManager.
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// The inverse of <see cref="IsGenerating"/>. Generate and Terminate share one slot in
        /// the button row - whichever applies right now fills it - so each needs the opposite
        /// visibility. A plain property is enough; no inverse-boolean converter needed.
        /// </summary>
        public bool IsNotGenerating => !_isGenerating;

        public PartPageViewModel()
        {

            LoadAvailableVialSizes();

            // Attach the auto-fill handler to EVERY row, however it arrives: added
            // by the user, restored from a saved configuration, or mapped in from a
            // config file. Doing it only in AddVial left loaded rows inert.
            Vials.CollectionChanged += (s, e) =>
            {
                if (e.NewItems == null)
                    return;

                foreach (VialSelectionModel added in e.NewItems)
                    AttachRowEvents(added);
            };

            ApplicationState.CurrentConfiguration.PropertyChanged +=
                (s, e) =>
                {
                    if (e.PropertyName == "Model")
                    {
                        LoadAvailableVialSizes();

                        RaisePropertyChanged(nameof(SelectedModel));
                    }

                    RaisePropertyChanged(nameof(WorkOrder));
                    RaisePropertyChanged(nameof(ProductionDirection));
                    RaisePropertyChanged(nameof(InfeedMechanism));
                    RaisePropertyChanged(nameof(FilterType));
                    RaisePropertyChanged(nameof(ControlUnit));
                    RaisePropertyChanged(nameof(TankCount));
                };
            SaveCommand = new RelayCommand(_ => Save());
            GenerateCommand = new RelayCommand(_ => Generate(), _ => !IsGenerating);
            TerminateCommand = new RelayCommand(_ => Terminate(), _ => IsGenerating);
            ResetCommand = new RelayCommand(_ => Reset());
            BrowseFolderCommand = new RelayCommand(BrowseFolder);
            AddVialCommand = new RelayCommand(_ => AddVial());
            DeleteVialCommand = new RelayCommand(DeleteVial);

            InitialiseOutputFolder();
        }

        

        /// <summary>
        /// Fills the size drop-down from vials.json for the selected machine model.
        /// The list (and which model offers which size, e.g. no 250 ml on 400H) is
        /// data now - edit vials.json to add or remove a vial, no code change.
        /// </summary>
        public void LoadAvailableVialSizes()
        {
            string model =
                ApplicationState.CurrentConfiguration.Model;

            // The list of sizes this model offers (plus Custom).
            var desired = new List<string>();
            if (!string.IsNullOrWhiteSpace(model))
            {
                desired.AddRange(VialCatalogLoader.SizesFor(model));
                desired.Add("Custom");
            }

            // NEVER Clear()+repopulate. This runs on EVERY navigation to the vial page
            // (PartPage_Loaded), and the Size cell is a ComboBox bound to this list (ItemsSource)
            // with SelectedItem TwoWay to vial.Size. Clearing empties the ComboBox, WPF sets its
            // SelectedItem to null, and that null is written back onto vial.Size - which is why
            // loaded vial sizes vanished after visiting the vial table and coming back. Instead
            // ADD the missing sizes then REMOVE the unwanted ones, so a size that is still valid
            // is never absent from the list (never nulled). Only a size genuinely no longer
            // offered (e.g. after a real model change) is removed - and losing that one is correct.
            foreach (string size in desired)
                if (!AvailableVialSizes.Contains(size))
                    AvailableVialSizes.Add(size);

            for (int i = AvailableVialSizes.Count - 1; i >= 0; i--)
                if (!desired.Contains(AvailableVialSizes[i]))
                    AvailableVialSizes.RemoveAt(i);
        }

        public void RefreshForCurrentModel()
        {
            LoadAvailableVialSizes();
            ApplyModelVialRestrictions();
        }

        /// <summary>
        /// Drops rows whose size the selected model does not offer (per vials.json),
        /// e.g. a 250 ml row left over after switching to 400H.
        /// </summary>
        public void ApplyModelVialRestrictions()
        {
            string model =
                ApplicationState.CurrentConfiguration.Model;

            if (string.IsNullOrWhiteSpace(model))
                return;

            var allowed = new HashSet<string>(
                VialCatalogLoader.SizesFor(model),
                StringComparer.OrdinalIgnoreCase);

            var rowsToRemove =
                Vials.Where(x =>
                        !string.IsNullOrWhiteSpace(x.Size) &&
                        !string.Equals(x.Size, "Custom", StringComparison.OrdinalIgnoreCase) &&
                        !allowed.Contains(x.Size))
                     .ToList();

            foreach (var row in rowsToRemove)
            {
                Vials.Remove(row);
            }

            if (rowsToRemove.Count > 0)
            {
                MessageBox.Show(
                    "250 ml vials are not supported for model 400H and have been removed.",
                    "Model Restriction",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        public bool HasValidVials()
        {
            if (!Vials.Any())
                return false;

            return Vials.All(x =>
                !string.IsNullOrWhiteSpace(x.Category) &&
                !string.IsNullOrWhiteSpace(x.Size));
        }


        private void RenumberSCNumbers()
        {
            for (int i = 0; i < Vials.Count; i++)
            {
                Vials[i].SCNumber = $"SC-{i + 1:000}";
            }
        }

        private void RenumberRows()
        {
            for (int i = 0; i < Vials.Count; i++)
            {
                Vials[i].SrNo = i + 1;
            }
        }

        /// <summary>
        /// The output folder this run will write into, shown beside the Select Folder button.
        /// The button is the ONLY way to choose it - generation no longer asks. Backed by
        /// ApplicationState so it survives navigation between the two pages.
        /// </summary>
        public string SelectedOutputFolder
        {
            get => ApplicationState.SelectedFolder;
            private set
            {
                ApplicationState.SelectedFolder = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Seeds the displayed output folder from Settings.json on start-up, so the box shows
        /// where a run would go before the operator has picked anything.
        /// </summary>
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
                LAFConfigurator.Services.Infrastructure.LoggerService.Warning("PartPage",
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

            LAFConfigurator.Services.Infrastructure.LoggerService.Log("PartPage",
                "Output folder selected: " + picked);

            // Remember it for next time, without disturbing the rest of Settings.json.
            new SettingsService().SaveOutputFolder(picked);
        }

        private void AttachRowEvents(VialSelectionModel vial)
        {
            // ApplyStandardVialData writes Type (and the four dimensions) back onto
            // the row, which raises PropertyChanged again. The model's setters have
            // no equality guard, so without this flag the handler would re-enter
            // itself forever.
            bool filling = false;

            vial.PropertyChanged += (s, e) =>
            {
                if (filling)
                    return;

                // Type matters too: 10 / 20 / 30 ml have different dimensions for
                // Moulded and Tubular, so changing the type must re-fill the row.
                if (e.PropertyName != nameof(VialSelectionModel.Category) &&
                    e.PropertyName != nameof(VialSelectionModel.Size) &&
                    e.PropertyName != nameof(VialSelectionModel.Type))
                    return;

                if (string.IsNullOrWhiteSpace(vial.Category) ||
                    string.IsNullOrWhiteSpace(vial.Size))
                    return;

                filling = true;
                try
                {
                    ApplyStandardVialData(vial);
                }
                finally
                {
                    filling = false;
                }
            };
        }

        private void ApplyStandardVialData(VialSelectionModel vial)
        {
            //--------------------------------------------------
            // Non Standard
            //--------------------------------------------------

            if (vial.Category == "Non Standard")
            {
                vial.IsLocked = false;
                vial.IsEditable = true;

                return;
            }

            //--------------------------------------------------
            // Custom
            //--------------------------------------------------
            // Standard vial data comes from vials.json (see VialCatalogLoader).
            // Some sizes exist as BOTH Moulded and Tubular with different
            // dimensions (10, 20, 30 ml), so the row's Type selects which one.
            var standard = VialCatalogLoader.Find(vial.Size, vial.Type);

            if (vial.Size == "Custom")
            {
                vial.Type = "";

                vial.BodyDia = null;
                vial.NeckDia = null;
                vial.ShoulderHeight = null;
                vial.TotalHeight = null;

                vial.IsLocked = false;
                vial.IsEditable = true;

                return;
            }

            //--------------------------------------------------
            // Standard
            //--------------------------------------------------

            if (standard == null)
                return;

            vial.Type = standard.Type;
            vial.BodyDia = standard.BodyDia;
            vial.NeckDia = standard.NeckDia;
            vial.ShoulderHeight = standard.ShoulderHeight;
            vial.TotalHeight = standard.TotalHeight;

            vial.IsLocked = true;
            vial.IsEditable = false;
        }

        /// <summary>
        /// Asks the running generation to stop. Cancellation is cooperative - a SOLIDWORKS
        /// operation already in flight has to finish - so this returns immediately and the run
        /// unwinds at its next checkpoint.
        /// </summary>
        private void Terminate()
        {
            LAFConfigurator.Services.Infrastructure.GenerationCancellation.Request();

            LAFConfigurator.Services.Infrastructure.ProgressService.Report(
                -1, "Terminating - waiting for the current step to finish...");
        }

        private void Reset()
        {
            Vials.Clear();

            MessageBox.Show(
                "Part selection has been reset.",
                "Reset",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void Save()
        {
            MessageBox.Show(
                "Part selection saved successfully.",
                "Save",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }




        private async void Generate()
        {
            // Owned by the main window so CenterOwner actually centres it on the application.
            var popup = new Views.GeneratePopup
            {
                Owner = System.Windows.Application.Current != null
                    ? System.Windows.Application.Current.MainWindow
                    : null
            };

            bool? dialogResult = popup.ShowDialog();

            if (dialogResult != true)
                return;

            var selectedGenerationType =
                popup.SelectedType;

            var configVm = new ConfigViewModel();

            var machineErrors =
                new List<string>();

            var partErrors =
                new List<string>();

            switch (selectedGenerationType)
            {
                case GenerationType.OnlyMachine:

                    machineErrors.AddRange(
                        configVm.GetMachineValidationErrors());

                    break;

                case GenerationType.OnlyChangeParts:

                    machineErrors.AddRange(
                        configVm.GetMachineValidationPartPrerequisites());

                    partErrors.AddRange(
                        GetChangePartValidationErrors());

                    break;

                case GenerationType.MachineWithChangeParts:

                    machineErrors.AddRange(
                        configVm.GetMachineValidationErrors());

                    partErrors.AddRange(
                        GetChangePartValidationErrors());

                    break;
            }

            if (machineErrors.Any() || partErrors.Any())
            {
                var message =
                    "Please complete the following:\n\n";

                if (machineErrors.Any())
                {
                    message +=
                        "Machine Specification\n" +
                        "---------------------\n";

                    foreach (var error in machineErrors)
                    {
                        message += $"� {error}\n";
                    }

                    message += "\n";
                }

                if (partErrors.Any())
                {
                    message +=
                        "Change Parts\n" +
                        "------------\n";

                    foreach (var error in partErrors)
                    {
                        message += $"� {error}\n";
                    }
                }

                MessageBox.Show(
                    message,
                    "Validation",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            var settings = new SettingsService().Load();

            // The output folder comes from the Select Folder button and nowhere else - generation
            // never asks. What was picked becomes the ROOT; this run's data then goes into a
            // subfolder named after the Work Order. With nothing picked, settings.json stands.
            if (!string.IsNullOrWhiteSpace(SelectedOutputFolder))
                settings.OutputFolder = SelectedOutputFolder;

            if (string.IsNullOrWhiteSpace(settings?.OutputFolder))
            {
                MessageBox.Show(
                    "No output folder has been selected.\n\n" +
                    "Use the 'Select Folder' button to choose where this machine should be generated.",
                    "Output Folder Missing",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            LAFConfigurator.Services.Infrastructure.LoggerService.Log("PartPage",
                "Output folder for this run: " + settings.OutputFolder);

            var config = ApplicationState.CurrentConfiguration;
            var vials = Vials.ToList();

            // Kick the existing Process Log panel (MainViewModel listens): percent 0 clears the
            // previous phase list and sets the status; the phase steps then stream into that box
            // as the run proceeds. No new window - it uses the panel already on the main screen.
            LAFConfigurator.Services.Infrastructure.ProgressService.Report(0, "Generating...");

            // Run generation on its OWN STA thread so the UI thread stays responsive (the Process
            // Log + status update live) while SolidWorks COM keeps its required single-threaded
            // apartment.
            var tcs = new System.Threading.Tasks.TaskCompletionSource<GenerationResult>();

            var worker = new System.Threading.Thread(() =>
            {
                try
                {
                    GenerationResult r =
                        new GenerationService().Execute(
                            settings,
                            config,
                            vials,
                            selectedGenerationType);

                    tcs.SetResult(r);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });

            worker.SetApartmentState(System.Threading.ApartmentState.STA);
            worker.IsBackground = true;

            // Enables Terminate and disables Generate for the duration of the run.
            IsGenerating = true;

            worker.Start();

            try
            {
                GenerationResult result = await tcs.Task;   // UI stays live; resumes on the UI thread

                bool terminated =
                    LAFConfigurator.Services.Infrastructure.GenerationCancellation.IsRequested;

                LAFConfigurator.Services.Infrastructure.ProgressService.Report(
                    100,
                    terminated ? "Terminated."
                    : result.Success ? "Completed."
                    : "Completed with errors.");

                MessageBox.Show(
                    result.Message +
                    "\n\nLog file:\n" +
                    LAFConfigurator.Services.Infrastructure.LoggerService.CurrentLogFile,
                    terminated ? "Generation Terminated"
                    : result.Success ? "Process Completed"
                    : "Process Completed (with errors)",
                    MessageBoxButton.OK,
                    result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                LAFConfigurator.Services.Infrastructure.LoggerService.Error("GenerationService", ex);

                LAFConfigurator.Services.Infrastructure.ProgressService.Report(100, "Stopped with an error.");

                MessageBox.Show(
                    "The process stopped with an error:\n\n" + ex.Message +
                    "\n\nLog file:\n" +
                    LAFConfigurator.Services.Infrastructure.LoggerService.CurrentLogFile,
                    "Process Completed (with error)",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                IsGenerating = false;
            }
        }

        public List<string> GetChangePartValidationErrors()
        {
            var errors = new List<string>();

            if (!Vials.Any())
            {
                errors.Add("At least one vial is required.");
                return errors;
            }

            foreach (var vial in Vials)
            {

                if (string.IsNullOrWhiteSpace(vial.SCNumber))
                {
                    errors.Add($"{vial.SrNo} : ScNumber");
                }

                if (string.IsNullOrWhiteSpace(vial.Category))
                    errors.Add($"{vial.SrNo} : Category");

                if (string.IsNullOrWhiteSpace(vial.Type))
                {
                    errors.Add($"{vial.SrNo} : Type");
                }

                if (string.IsNullOrWhiteSpace(vial.Size))
                    errors.Add($"{vial.SrNo} : Size");

                if (vial.Category == "Non Standard" || vial.Size == "Custom")
                {
                    if (!vial.BodyDia.HasValue)
                        errors.Add($"{vial.SrNo} : Body Dia");

                    if (!vial.NeckDia.HasValue)
                        errors.Add($"{vial.SrNo} : Neck Dia");

                    if (!vial.ShoulderHeight.HasValue)
                        errors.Add($"{vial.SrNo} : Shoulder Height");

                    if (!vial.TotalHeight.HasValue)
                        errors.Add($"{vial.SrNo} : Total Height");
                }
            }

            return errors;
        }

        public bool ValidateChangeParts()
        {
            if (!Vials.Any())
                return false;

            foreach (var vial in Vials)
            {
                if (string.IsNullOrWhiteSpace(vial.Category))
                    return false;

                if (string.IsNullOrWhiteSpace(vial.Size))
                    return false;

                if (vial.Category == "Non Standard" || vial.Size == "Custom")
                {
                    if (!vial.BodyDia.HasValue || !vial.NeckDia.HasValue ||
                        !vial.ShoulderHeight.HasValue || !vial.TotalHeight.HasValue)
                        return false;
                }
            }

            return true;
        }

        private void AddVial()
        {
            var vial = new VialSelectionModel
            {
                SrNo = Vials.Count + 1,
                SCNumber = "",
                Category = "",
                Size = "",
                Type = "",
                PresentInWO = "No",
                SampleTrial = "",
                Remarks = ""
            };

            // Vials.CollectionChanged attaches the row events - do not attach here
            // as well, or the handler would run twice per change.
            Vials.Add(vial);

            RenumberRows();
        }

        private void DeleteVial(object obj)
        {
            if (obj is VialSelectionModel vial)
            {
                Vials.Remove(vial);

                RenumberRows();
            }
        }

        public void RefreshSummary()
        {
            RaisePropertyChanged(nameof(WorkOrder));
            RaisePropertyChanged(nameof(Machine));
            RaisePropertyChanged(nameof(SelectedModel));
            RaisePropertyChanged(nameof(ProductionDirection));
            RaisePropertyChanged(nameof(InfeedMechanism));

            LoadAvailableVialSizes();
        }


    }
}
