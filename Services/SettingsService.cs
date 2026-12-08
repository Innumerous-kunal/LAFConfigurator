using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using LAFConfigurator.Models;
using System;
using System.IO;
using System.Windows;
using LAFConfigurator.Services.Infrastructure;

namespace LAFConfigurator.Services
{
    public class SettingsService
    {
        // Read from the exe's OWN folder (the build copies Settings.json there), so a deployed
        // folder is self-contained: exe + Settings.json side by side. (Previously this walked up
        // to the project root via GetParent().Parent.Parent, which only works from bin\Debug in a
        // dev tree and breaks - wrong path / NullReferenceException - in a deployed flat folder.)
        public static string SettingsFilePath =>
            Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "Settings.json");

        public AppSettings Load()
        {
            if (!File.Exists(SettingsFilePath))
            {
                LoggerService.Error("SettingsService", new FileNotFoundException(
                    "Settings.json not found.",
                    SettingsFilePath));
                throw new FileNotFoundException(
                    "Settings.json not found.",
                    SettingsFilePath);
            }

            string json = File.ReadAllText(SettingsFilePath);

            var settings =
                JsonConvert.DeserializeObject<AppSettings>(json);

            if (settings == null)
            {
                LoggerService.Error("SettingsService", new Exception(
                    "Unable to read Settings.json."));
                throw new Exception(
                    "Unable to read Settings.json.");
            }

#if PDM
            if (settings.PDM == null)
            {
                LoggerService.Error("SettingsService", new Exception(
                    "PDM section missing in Settings.json."));
                throw new Exception(
                    "PDM section missing in Settings.json.");
            }
#else

            if (settings.PDM == null)
            {
                settings.PDM = new PdmSettings();
            }

            settings.PDM.UsePdm = false;
            settings.PDM.LoadAddIn = false;
            settings.PDM.RepointToVault = false;
            settings.PDM.RepointMasterToVault = false;

#endif
            // Apply the log verbosity from settings so the per-item Debug lines are
            // written only when the operator asks for them (VerboseLog=true).
            LoggerService.Verbose = settings.VerboseLog;

            LoggerService.Log("SettingsService", "Loaded settings from " + SettingsFilePath);

            return settings;
        }

        /// <summary>
        /// Persists the operator's chosen output folder so it survives a restart.
        ///
        /// Edits the file as raw JSON rather than re-serialising <see cref="AppSettings"/>:
        /// Settings.json carries keys the model does not describe - the "//" documentation
        /// lines - and a round-trip through the model would silently delete every one of them.
        ///
        /// Best-effort: a read-only or locked settings file logs a warning and leaves the
        /// chosen folder in effect for this session.
        /// </summary>
        public void SaveOutputFolder(string outputFolder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(outputFolder) || !File.Exists(SettingsFilePath))
                    return;

                JObject root = JObject.Parse(File.ReadAllText(SettingsFilePath));

                root["OutputFolder"] = outputFolder;

                File.WriteAllText(SettingsFilePath, root.ToString(Formatting.Indented));

                LoggerService.Log("SettingsService",
                    "Output folder saved to Settings.json: " + outputFolder);
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SettingsService",
                    "Could not save the output folder to Settings.json (it stays selected for this " +
                    "session only): " + ex.Message);
            }
        }
    }
}