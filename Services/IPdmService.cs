using LAFConfigurator.Models;

namespace LAFConfigurator.Services
{
    /// <summary>
    /// PDM operations used by the generation flow, expressed with NO EPDM types so
    /// this file (and everything that depends on it) compiles on a machine that has
    /// no SOLIDWORKS PDM installed. The real EPDM-backed implementation lives in
    /// PdmService.cs, which is compiled in only when the PDM interop DLL is present.
    /// </summary>
    public interface IPdmService
    {
        bool Login(AppSettings settings);

        string VaultName { get; }

        /// <summary>Local path of the vault view ROOT (e.g. "C:\NKP"). Everything under it is IN
        /// the vault; a reference outside it (e.g. a D: library) is out-of-vault. Null offline.</summary>
        string VaultRootPath { get; }

        string GetNextAssemblyNumber();

        /// <summary>The next bare serial from a named PDM serial-number scheme (e.g. "PART NUMBER").
        /// The caller prepends the category/group/sub-group to form the full number.</summary>
        string GetNextSerial(string schemeName);

        /// <summary>Logs every serial-number scheme name the vault offers, so a wrong scheme name
        /// in Settings.json is easy to correct. No-op offline.</summary>
        void LogAvailableSerialSchemes();

        string CreateCustomerFolder(AppSettings settings, string assemblyNumber);

        void AssertAddedToVault(string filePath);

        void CheckIn(string filePath, string comment);

        /// <summary>Adds a file already sitting in a vault-view folder to the vault and checks it in,
        /// entirely via the EPDM API (no SolidWorks add-in, no data-card dialog). If it is already in
        /// the vault, just checks it in. This is the dialog-free replacement for add-in-based add.</summary>
        void AddFileToVault(string filePath, string comment);

        /// <summary>Adds MANY files to the vault and checks them in with just TWO EPDM calls - one
        /// batch add (CommitAdd) for everything not yet in the vault, then one batch unlock
        /// (CreateTree + UnlockFiles) over the whole selection. Far faster than adding/checking in
        /// one file at a time. Files already in the vault are only checked in.</summary>
        void AddFilesToVaultBatch(System.Collections.Generic.IList<string> filePaths, string comment);

        bool EnsureCheckedOut(string filePath);
    }
}
