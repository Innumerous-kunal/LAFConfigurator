using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.IO;

namespace LAFConfigurator.Services
{
    /// <summary>
    /// Offline stub used when the app is built without SOLIDWORKS PDM. Lets the
    /// SolidWorks + module-engine work run and be debugged with no vault. Contains
    /// no EPDM references, so it always compiles.
    /// </summary>
    public class NullPdmService : IPdmService
    {
        public string VaultName => "OFFLINE";

        public string VaultRootPath => null;

        public bool Login(AppSettings settings)
        {
            LoggerService.Warning("NullPdmService", "PDM not available in this build; login skipped.");
            return true;
        }

        public string GetNextAssemblyNumber()
        {
            string number = "DBG" + DateTime.Now.ToString("yyyyMMddHHmmss");
            LoggerService.Warning("NullPdmService", "Offline assembly number: " + number);
            return number;
        }

        public string GetNextSerial(string schemeName)
        {
            // No vault offline; hand back a unique pseudo-serial so callers still get a number.
            string serial = DateTime.Now.ToString("yyyyMMddHHmmssfff");
            LoggerService.Warning("NullPdmService",
                $"PDM disabled; offline pseudo-serial for scheme '{schemeName}': {serial}");
            return serial;
        }

        public void LogAvailableSerialSchemes()
        {
            LoggerService.Warning("NullPdmService", "PDM disabled; no serial-number schemes to list.");
        }

        public string CreateCustomerFolder(AppSettings settings, string assemblyNumber)
        {
            string folder = Path.Combine(settings.OutputFolder, assemblyNumber);

            if (!Directory.Exists(folder))
                Directory.CreateDirectory(folder);

            LoggerService.Log("NullPdmService", "Created customer folder (offline): " + folder);
            return folder;
        }

        public void AssertAddedToVault(string filePath)
        {
            LoggerService.Warning("NullPdmService", "PDM disabled; not verifying vault for: " + filePath);
        }

        public void CheckIn(string filePath, string comment)
        {
            LoggerService.Warning("NullPdmService", "PDM disabled; check-in skipped for: " + filePath);
        }

        public void AddFileToVault(string filePath, string comment)
        {
            LoggerService.Warning("NullPdmService", "PDM disabled; add-to-vault skipped for: " + filePath);
        }

        public void AddFilesToVaultBatch(System.Collections.Generic.IList<string> filePaths, string comment)
        {
            LoggerService.Warning("NullPdmService",
                "PDM disabled; batch add-to-vault skipped for " + (filePaths?.Count ?? 0) + " file(s).");
        }

        public bool EnsureCheckedOut(string filePath)
        {
            LoggerService.Warning("NullPdmService", "PDM disabled; check-out skipped for: " + filePath);
            return false;
        }
    }
}
