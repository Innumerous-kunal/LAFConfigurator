using System;
using System.Runtime.InteropServices;

namespace LAFConfigurator.Services.Infrastructure
{
    /// <summary>
    /// Thin wrapper over the Windows shell IFileDialog.
    ///
    /// Two things the framework dialogs cannot do:
    ///   * Microsoft.Win32.OpenFileDialog cannot rename the accept button - the Load
    ///     Configuration dialog has to say "Load", not "Open".
    ///   * System.Windows.Forms.FolderBrowserDialog is the old tree dialog, which opens in the
    ///     top-left corner instead of centred on the application window.
    /// The shell dialog does both, and being owned by the main window it always opens centred
    /// on it. Every entry point falls back to the framework dialog if the shell call fails.
    /// </summary>
    internal static class ShellFileDialog
    {
        // ---- Public API ----------------------------------------------------------------

        /// <summary>
        /// Folder picker, centred on <paramref name="owner"/>. Returns false only when the shell
        /// dialog could not be used at all (the caller then falls back); a cancelled dialog
        /// returns true with a null path.
        /// </summary>
        public static bool PickFolder(IntPtr owner, string title, string okButtonLabel,
                                      string initialFolder, out string selectedPath)
        {
            return Show(owner, title, okButtonLabel, initialFolder,
                        FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST,
                        null, null, out selectedPath);
        }

        /// <summary>
        /// Open-file dialog, centred on <paramref name="owner"/>. Same false/true contract as
        /// <see cref="PickFolder"/>.
        /// </summary>
        public static bool OpenFile(IntPtr owner, string title, string okButtonLabel,
                                    string filterName, string filterPattern, string initialFolder,
                                    out string selectedPath)
        {
            return Show(owner, title, okButtonLabel, initialFolder,
                        FOS_FORCEFILESYSTEM | FOS_FILEMUSTEXIST | FOS_PATHMUSTEXIST,
                        filterName, filterPattern, out selectedPath);
        }

        // ---- Implementation ------------------------------------------------------------

        private static bool Show(IntPtr owner, string title, string okButtonLabel, string initialFolder,
                                 uint options, string filterName, string filterPattern,
                                 out string selectedPath)
        {
            selectedPath = null;

            IFileDialog dialog = null;

            try
            {
                dialog = (IFileDialog)new FileOpenDialogRcw();

                uint existing;
                dialog.GetOptions(out existing);
                dialog.SetOptions(existing | options);

                if (!string.IsNullOrWhiteSpace(title))
                    dialog.SetTitle(title);

                if (!string.IsNullOrWhiteSpace(okButtonLabel))
                    dialog.SetOkButtonLabel(okButtonLabel);

                if (!string.IsNullOrWhiteSpace(filterName) && !string.IsNullOrWhiteSpace(filterPattern))
                {
                    var filter = new[]
                    {
                        new COMDLG_FILTERSPEC { pszName = filterName, pszSpec = filterPattern }
                    };

                    dialog.SetFileTypes(1, filter);
                    dialog.SetFileTypeIndex(1);
                }

                if (!string.IsNullOrWhiteSpace(initialFolder) &&
                    System.IO.Directory.Exists(initialFolder))
                {
                    object folderItem;
                    var itemGuid = new Guid(IID_IShellItem);

                    if (SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, ref itemGuid, out folderItem) == 0)
                        dialog.SetFolder((IShellItem)folderItem);
                }

                int hr = dialog.Show(owner);

                if (hr != 0)            // non-zero includes ERROR_CANCELLED (0x800704C7)
                    return true;        // shown and cancelled - not a fallback case

                IShellItem result;
                dialog.GetResult(out result);

                if (result == null)
                    return true;

                string path;
                result.GetDisplayName(SIGDN_FILESYSPATH, out path);

                selectedPath = path;

                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Warning("ShellFileDialog",
                    "Shell dialog unavailable, falling back to the standard dialog: " + ex.Message);

                return false;
            }
            finally
            {
                if (dialog != null)
                    Marshal.ReleaseComObject(dialog);
            }
        }

        // ---- Interop -------------------------------------------------------------------

        private const uint FOS_FORCEFILESYSTEM = 0x00000040;
        private const uint FOS_PATHMUSTEXIST   = 0x00000800;
        private const uint FOS_FILEMUSTEXIST   = 0x00001000;
        private const uint FOS_PICKFOLDERS     = 0x00000020;

        private const uint SIGDN_FILESYSPATH = 0x80058000;

        private const string IID_IShellItem = "43826D1E-E718-42EE-BC55-A1E261C37BFE";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogRcw { }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct COMDLG_FILTERSPEC
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string pszName;
            [MarshalAs(UnmanagedType.LPWStr)] public string pszSpec;
        }

        // IFileDialog. Every method must be declared, in vtable order, even the ones we never
        // call - the slots have to line up. Unused ones take IntPtr placeholders.
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig]
            int Show(IntPtr parent);

            void SetFileTypes(uint cFileTypes,
                              [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);

            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int alignment);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr pFilter);
        }

        [ComImport, Guid(IID_IShellItem),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }
    }
}
