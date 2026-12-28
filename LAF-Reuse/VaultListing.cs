#if PDM
using System;
using System.Collections.Generic;
using EPDM.Interop.epdm;
namespace LAFConfigurator.Services.Reuse
{
    public static class VaultListing
    {
        public static string ReadNumber(IEdmFile5 file, string path, string configuration)
        {
            var card = (IEdmEnumeratorVariable8)file.GetEnumeratorVariable(path);
            if (card == null) throw new InvalidOperationException("Cannot open data card");
            try
            {
                object value;
                if (!card.GetVarFromDb("Part number", configuration, out value))
                    return "";
                return Convert.ToString(value).Trim();
            }
            finally { card.CloseFile(false); }
        }

        public static IEdmSearch5 CreatePartSearch(IEdmVault5 vault, IEdmFolder5 folder)
        {
            if (folder == null || folder.ID == vault.RootFolder.ID)
                throw new InvalidOperationException("Choose a component folder below the vault root.");
            IEdmSearch5 search=vault.CreateSearch();
            search.StartFolderID=folder.ID;
            search.Recursive=true;
            search.FindFiles=true;
            search.FindFolders=false;
            search.FileName="*.sldprt";
            return search;
        }

        public static int LocalVersion(IEdmFile5 file, IEdmFolder5 folder)
        {
            object id = folder.ID;
            return file.GetLocalVersionNo(ref id);
        }

        public static Decision Evaluate(IEdmVault5 vault, string folder, Part request,
            bool coverageConfirmed, Func<IEdmFile5,IEdmFolder5,Part> inspect,
            Func<Part,Part,Geometry> compare, string cardConfiguration = "@")
        {
            return ManufacturedReuse.Decide(request,
                Read(vault, folder, inspect, cardConfiguration), coverageConfirmed, compare);
        }

        // Use the existing PdmService.Vault. Absence of visible hits does not establish coverage.
        public static IEnumerable<Part> Read(IEdmVault5 vault, string generatedFolder,
            Func<IEdmFile5,IEdmFolder5,Part> inspectVerifiedVersion, string cardConfiguration = "@")
        {
            if(vault==null || !vault.IsLoggedIn || inspectVerifiedVersion==null ||
               String.IsNullOrWhiteSpace(generatedFolder)) throw new InvalidOperationException("Vault or inspector unavailable");
            var folder=vault.GetFolderFromPath(generatedFolder);
            if(folder==null || folder.ID==vault.RootFolder.ID) throw new InvalidOperationException("Select a dedicated generated folder");
            var search = CreatePartSearch(vault, folder);
            for(var row=search.GetFirstResult();row!=null;row=search.GetNextResult())
            {
                IEdmFolder5 parent;
                var file=vault.GetFileFromPath(row.Path,out parent);
                if(file==null || parent==null) throw new InvalidOperationException("Cannot resolve vault record");
                var version=file.CurrentVersion;
                if(file.IsLocked || version<1) throw new InvalidOperationException("Pending or locked record: "+file.Name);
                string number = ReadNumber(file, row.Path, cardConfiguration);
                if (String.IsNullOrWhiteSpace(number) ||
                    !String.Equals(number, System.IO.Path.GetFileNameWithoutExtension(file.Name),
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Check Part number: " + file.Name);
                var part=inspectVerifiedVersion(file,parent);
                file.Refresh();
                if(part==null || version!=file.CurrentVersion || file.IsLocked ||
                   LocalVersion(file,parent)!=version)
                    throw new InvalidOperationException("Unverified local version: "+file.Name);
                part.VaultIdentity=vault.Name+"/"+file.ID;
                part.PartNumber=number;
                part.FileName=file.Name;
                part.Version=version.ToString();
                yield return part;
            }
        }
    }
}
#endif
